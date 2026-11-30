"""Train a CTC OCR model from captcha images named ANSWER--id.png."""

import argparse
import json
import random
import re
from pathlib import Path

import numpy as np
from PIL import Image
import tensorflow as tf

from predict import IMAGE_HEIGHT, IMAGE_WIDTH, decode_logits


def load_samples(dataset: Path) -> list[tuple[Path, str]]:
    samples = []
    for path in sorted(dataset.glob("*.png")):
        label = path.stem.split("--", 1)[0]
        if re.fullmatch(r"[A-Za-z0-9]{4,12}", label):
            samples.append((path, label))
    if len(samples) < 20:
        raise ValueError("Cần ít nhất 20 ảnh captcha có tên ANSWER--id.png để huấn luyện.")
    return samples


def image_array(path: Path) -> np.ndarray:
    with Image.open(path) as image:
        image = image.convert("L").resize((IMAGE_WIDTH, IMAGE_HEIGHT))
        return np.asarray(image, dtype=np.float32)[..., np.newaxis] / 255.0


def make_model(number_of_characters: int) -> tf.keras.Model:
    image = tf.keras.Input(shape=(IMAGE_HEIGHT, IMAGE_WIDTH, 1), name="image")
    x = tf.keras.layers.Conv2D(32, 3, padding="same", activation="relu")(image)
    x = tf.keras.layers.MaxPooling2D((2, 2))(x)
    x = tf.keras.layers.Conv2D(64, 3, padding="same", activation="relu")(x)
    x = tf.keras.layers.MaxPooling2D((2, 2))(x)
    x = tf.keras.layers.Permute((2, 1, 3))(x)
    x = tf.keras.layers.Reshape((IMAGE_WIDTH // 4, (IMAGE_HEIGHT // 4) * 64))(x)
    x = tf.keras.layers.Dense(64, activation="relu")(x)
    x = tf.keras.layers.Bidirectional(tf.keras.layers.LSTM(128, return_sequences=True))(x)
    x = tf.keras.layers.Bidirectional(tf.keras.layers.LSTM(64, return_sequences=True))(x)
    logits = tf.keras.layers.Dense(number_of_characters + 1, name="logits")(x)
    return tf.keras.Model(image, logits)


def train(args: argparse.Namespace) -> None:
    tf.keras.utils.set_random_seed(args.seed)
    samples = load_samples(args.dataset)
    random.Random(args.seed).shuffle(samples)
    split = max(1, int(len(samples) * 0.2))
    validation = samples[:split]
    training = samples[split:]
    charset = "".join(sorted({character for _, label in samples for character in label}))
    char_to_index = {character: index + 1 for index, character in enumerate(charset)}
    max_length = max(len(label) for _, label in samples)

    def batches(items: list[tuple[Path, str]]):
        for start in range(0, len(items), args.batch_size):
            part = items[start : start + args.batch_size]
            images = np.stack([image_array(path) for path, _ in part])
            labels = np.zeros((len(part), max_length), dtype=np.int32)
            lengths = np.array([len(label) for _, label in part], dtype=np.int32)
            for row, (_, label) in enumerate(part):
                labels[row, : len(label)] = [char_to_index[character] for character in label]
            yield tf.convert_to_tensor(images), tf.convert_to_tensor(labels), tf.convert_to_tensor(lengths)

    model = make_model(len(charset))
    optimizer = tf.keras.optimizers.Adam(learning_rate=args.learning_rate)
    args.output.mkdir(parents=True, exist_ok=True)
    best_accuracy = -1.0
    best_loss = float("inf")

    def ctc_loss(images, labels, lengths, training_mode):
        logits = model(images, training=training_mode)
        time_lengths = tf.fill([tf.shape(images)[0]], tf.shape(logits)[1])
        loss = tf.reduce_mean(
            tf.nn.ctc_loss(
                labels=labels,
                logits=logits,
                label_length=lengths,
                logit_length=time_lengths,
                logits_time_major=False,
                blank_index=0,
            )
        )
        return loss, logits

    for epoch in range(1, args.epochs + 1):
        random.shuffle(training)
        train_losses = []
        for images, labels, lengths in batches(training):
            with tf.GradientTape() as tape:
                loss, _ = ctc_loss(images, labels, lengths, True)
            gradients = tape.gradient(loss, model.trainable_variables)
            optimizer.apply_gradients(zip(gradients, model.trainable_variables))
            train_losses.append(float(loss))

        val_losses = []
        offset = 0
        correct = 0
        for images, labels, lengths in batches(validation):
            loss, logits = ctc_loss(images, labels, lengths, False)
            val_losses.append(float(loss))
            for prediction in logits.numpy():
                expected = validation[offset][1]
                if decode_logits(prediction[np.newaxis, ...], charset) == expected:
                    correct += 1
                offset += 1

        mean_loss = float(np.mean(val_losses))
        accuracy = correct / len(validation)
        print(
            f"epoch={epoch} train_loss={np.mean(train_losses):.4f} "
            f"val_loss={mean_loss:.4f} val_exact={correct}/{len(validation)} ({accuracy:.1%})",
            flush=True,
        )
        if accuracy > best_accuracy or (accuracy == best_accuracy and mean_loss < best_loss):
            best_accuracy, best_loss = accuracy, mean_loss
            model.save(args.output / "model.keras")
            (args.output / "charset.json").write_text(
                json.dumps({"characters": charset, "validation_exact": accuracy, "samples": len(samples)}),
                encoding="utf-8",
            )

    print(f"Saved {args.output} (best validation exact: {best_accuracy:.1%})")


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--dataset", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--epochs", type=int, default=60)
    parser.add_argument("--batch-size", type=int, default=16)
    parser.add_argument("--learning-rate", type=float, default=0.001)
    parser.add_argument("--seed", type=int, default=42)
    train(parser.parse_args())


if __name__ == "__main__":
    main()
