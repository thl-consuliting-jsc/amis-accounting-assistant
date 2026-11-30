"""Read a verified TCT captcha model and print one predicted character sequence."""

import argparse
import json
from pathlib import Path

import numpy as np
from PIL import Image
import tensorflow as tf


IMAGE_WIDTH = 200
IMAGE_HEIGHT = 40


def prepare_image(path: Path) -> np.ndarray:
    with Image.open(path) as image:
        image = image.convert("L").resize((IMAGE_WIDTH, IMAGE_HEIGHT))
        pixels = np.asarray(image, dtype=np.float32) / 255.0
    return np.expand_dims(pixels[..., np.newaxis], axis=0)


def decode_logits(logits: np.ndarray, charset: str) -> str:
    answer = []
    previous = -1
    for index in np.argmax(logits[0], axis=-1):
        index = int(index)
        if index != 0 and index != previous:
            answer.append(charset[index - 1])
        previous = index
    return "".join(answer)


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--model-dir", type=Path, required=True)
    parser.add_argument("--image", type=Path, required=True)
    args = parser.parse_args()

    charset = json.loads((args.model_dir / "charset.json").read_text(encoding="utf-8"))["characters"]
    model = tf.keras.models.load_model(args.model_dir / "model.keras", compile=False)
    logits = model.predict(prepare_image(args.image), verbose=0)
    print(decode_logits(logits, charset))


if __name__ == "__main__":
    main()
