"""Read a verified TCT captcha model and print one predicted character sequence."""

import argparse
import json
import re
import sys
from pathlib import Path

for stream in (sys.stdout, sys.stderr):
    if hasattr(stream, "reconfigure"):
        stream.reconfigure(encoding="utf-8", errors="backslashreplace")

import numpy as np
from PIL import Image


IMAGE_WIDTH = 200
IMAGE_HEIGHT = 40
MIN_DEPLOY_ACCURACY = 0.80
MIN_BOOTSTRAP_CONFIDENCE = 0.97
MIN_DVC_CONFIDENCE = 0.97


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


def pretrained_ocr(path: Path, engine=None, profile: str = "tct") -> str:
    if engine is None:
        from rapidocr import RapidOCR

        engine = RapidOCR(params={"Global.log_level": "error"})

    def accepted_text(result) -> str:
        text = re.sub(r"\s+", "", (result.txts or ("",))[0])
        confidence = float((result.scores or (0,))[0])
        if profile == "dvc":
            text = text.lower()
            return text if re.fullmatch(r"[a-z0-9]{5}", text) and confidence >= MIN_DVC_CONFIDENCE else ""
        text = text.upper()
        return text if re.fullmatch(r"[A-Z0-9]{6}", text) and confidence >= MIN_BOOTSTRAP_CONFIDENCE else ""

    answer = accepted_text(engine(str(path), use_det=False, use_cls=False))
    if answer or profile == "dvc":
        return answer

    # A second pass can reveal strokes obscured by the thin SVG strike lines.
    with Image.open(path) as image:
        binary = image.convert("L").point(lambda value: 255 if value > 220 else 0).convert("RGB")
        answer = accepted_text(engine(np.asarray(binary), use_det=False, use_cls=False))
    return answer


def custom_model_metadata(model_dir: Path) -> dict | None:
    try:
        metadata = json.loads((model_dir / "charset.json").read_text(encoding="utf-8"))
        if float(metadata.get("validation_exact", 0)) >= MIN_DEPLOY_ACCURACY and (model_dir / "model.keras").is_file():
            return metadata
    except (OSError, ValueError, TypeError):
        pass
    return None


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--model-dir", type=Path, required=True)
    parser.add_argument("--image", type=Path, required=True)
    parser.add_argument("--profile", choices=("tct", "dvc"), default="tct")
    args = parser.parse_args()

    ocr_error = None
    try:
        answer = pretrained_ocr(args.image, profile=args.profile)
        if answer:
            print(answer)
            return
    except (ImportError, OSError, RuntimeError) as error:
        ocr_error = error

    if args.profile == "dvc":
        if ocr_error is not None:
            raise SystemExit(f"Không chạy được RapidOCR: {ocr_error}. Cài bằng: pip install rapidocr onnxruntime")
        print("")
        return

    metadata = custom_model_metadata(args.model_dir)
    if metadata is not None:
        try:
            import tensorflow as tf
        except ImportError:
            # The portable OCR bundle uses RapidOCR; a custom Keras model
            # remains available when FDI_CAPTCHA_PYTHON points to TensorFlow.
            metadata = None

    if metadata is not None:
        model = tf.keras.models.load_model(args.model_dir / "model.keras", compile=False)
        logits = model.predict(prepare_image(args.image), verbose=0)
        print(decode_logits(logits, metadata["characters"]))
        return

    if ocr_error is not None:
        raise SystemExit(f"Không chạy được OCR Python: {ocr_error}. Cài bằng: pip install rapidocr onnxruntime")
    print("")


if __name__ == "__main__":
    main()
