"""Train a CTC OCR model from captcha images named ANSWER--id.png."""

import argparse
import json
import random
import re
import sys
from collections import Counter
from pathlib import Path

for stream in (sys.stdout, sys.stderr):
    if hasattr(stream, "reconfigure"):
        stream.reconfigure(encoding="utf-8", errors="backslashreplace")

import numpy as np
from PIL import Image
import tensorflow as tf

from predict import IMAGE_HEIGHT, IMAGE_WIDTH, decode_logits


MIN_DEPLOY_ACCURACY = 0.80


def load_samples(dataset: Path, min_samples: int) -> list[tuple[Path, str]]:
    if not dataset.is_dir():
        raise ValueError(f"Không tìm thấy thư mục ảnh: {dataset}")

    samples = []
    skipped = 0
    invalid = []
    for path in sorted(dataset.glob("*.png")):
        label = path.stem.split("--", 1)[0]
        if not re.fullmatch(r"[A-Za-z0-9]{4,12}", label):
            skipped += 1
            continue
        try:
            with Image.open(path) as image:
                pixels = np.asarray(image.convert("L").resize((IMAGE_WIDTH, IMAGE_HEIGHT)))
            if np.count_nonzero(pixels < 220) < 10:
                invalid.append(path.name)
            else:
                samples.append((path, label))
        except (OSError, ValueError):
            invalid.append(path.name)

    if invalid:
        raise ValueError("Ảnh trống hoặc lỗi, hãy sửa/xóa trước khi train: " + ", ".join(invalid[:10]))
    if skipped:
        print(f"Bỏ qua {skipped} ảnh chưa có nhãn hợp lệ (ví dụ --001.png).", flush=True)
    if len(samples) < min_samples:
        raise ValueError(
            f"Chỉ có {len(samples)} ảnh có nhãn; cần ít nhất {min_samples} ảnh để train. "
            "Nên thu thập khoảng 450 ảnh đúng nhãn của Cổng TCT."
        )
    return samples


def split_samples(samples: list[tuple[Path, str]], seed: int):
    shuffled = samples.copy()
    random.Random(seed).shuffle(shuffled)
    remaining = Counter(character for _, label in shuffled for character in label)
    target = max(1, int(len(shuffled) * 0.2))
    training = []
    validation = []
    for sample in shuffled:
        label_counts = Counter(sample[1])
        if len(validation) < target and all(remaining[char] > count for char, count in label_counts.items()):
            validation.append(sample)
            remaining.subtract(label_counts)
        else:
            training.append(sample)
    if not validation:
        raise ValueError("Không thể tách tập kiểm tra mà vẫn giữ đủ ký tự để học; hãy thu thập thêm ảnh.")
    if len(validation) < target:
        print(f"Chỉ tách được {len(validation)}/{target} ảnh kiểm tra vì ký tự còn quá hiếm.", flush=True)
    return training, validation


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
    samples = load_samples(args.dataset, args.min_samples)
    training, validation = split_samples(samples, args.seed)
    charset = "".join(sorted({character for _, label in samples for character in label}))
    counts = Counter(character for _, label in training for character in label)
    rare = [character for character in charset if counts[character] < 3]
    if rare:
        print("Cảnh báo: ký tự có dưới 3 mẫu trong tập train: " + ", ".join(rare), flush=True)
    print(f"Train: {len(training)} ảnh; kiểm tra: {len(validation)} ảnh; {len(charset)} ký tự.", flush=True)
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
    candidate_model = args.output / "model.candidate.keras"
    candidate_charset = args.output / "charset.candidate.json"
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
            model.save(candidate_model)
            candidate_charset.write_text(
                json.dumps({"characters": charset, "validation_exact": accuracy, "samples": len(samples),
                            "validation_samples": len(validation)}),
                encoding="utf-8",
            )

    if best_accuracy < MIN_DEPLOY_ACCURACY:
        raise ValueError(
            f"Model chỉ đạt {best_accuracy:.1%} trên tập kiểm tra (cần ít nhất {MIN_DEPLOY_ACCURACY:.0%}). "
            f"Bản thử nghiệm ở {candidate_model}; model đang dùng không bị thay thế. "
            "Hãy kiểm tra nhãn và thu thập thêm ảnh."
        )

    candidate_model.replace(args.output / "model.keras")
    candidate_charset.replace(args.output / "charset.json")
    print(f"Đã lưu model đạt {best_accuracy:.1%} vào {args.output}")


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--dataset", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--epochs", type=int, default=60)
    parser.add_argument("--batch-size", type=int, default=16)
    parser.add_argument("--learning-rate", type=float, default=0.001)
    parser.add_argument("--seed", type=int, default=42)
    parser.add_argument("--min-samples", type=int, default=100)
    try:
        train(parser.parse_args())
    except ValueError as error:
        print(f"Không thể dùng model: {error}", file=sys.stderr)
        raise SystemExit(2) from None


if __name__ == "__main__":
    main()
