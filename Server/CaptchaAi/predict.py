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
MIN_TAX_CONFIDENCE = 0.97
MIN_ENTERPRISE_CONSENSUS_CONFIDENCE = 0.96
PROFILES = ("tct", "dvc", "thuedientu", "canhan")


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

    def accepted_text(result, confidence_floor: float | None = None) -> str:
        text = re.sub(r"\s+", "", (result.txts or ("",))[0])
        confidence = float((result.scores or (0,))[0])
        if profile == "dvc":
            text = text.lower()
            return text if re.fullmatch(r"[a-z0-9]{5}", text) and confidence >= MIN_DVC_CONFIDENCE else ""
        if profile in ("thuedientu", "canhan"):
            text = text.upper()
            floor = MIN_TAX_CONFIDENCE if confidence_floor is None else confidence_floor
            return text if re.fullmatch(r"[A-Z0-9]{5}", text) and confidence >= floor else ""
        text = text.upper()
        return text if re.fullmatch(r"[A-Z0-9]{6}", text) and confidence >= MIN_BOOTSTRAP_CONFIDENCE else ""

    if profile == "thuedientu":
        # The yellow background can make a confident raw prediction incorrect.
        # Accept only a result repeated by two nearby grayscale thresholds.
        with Image.open(path) as image:
            gray = image.convert("L")
            votes = []
            for threshold in (130, 140, 150):
                binary = gray.point(lambda value, limit=threshold: 255 if value > limit else 0)
                result = engine(np.asarray(binary.convert("RGB")), use_det=False, use_cls=False)
                votes.append((accepted_text(result, 0), float((result.scores or (0,))[0])))
        return next((answer for answer, _ in votes if answer
                     and sum(text == answer for text, _ in votes) >= 2
                     and max(score for text, score in votes if text == answer)
                     >= MIN_ENTERPRISE_CONSENSUS_CONFIDENCE), "")

    answer = accepted_text(engine(str(path), use_det=False, use_cls=False))
    if answer or profile in ("dvc", "canhan"):
        return answer

    # A second pass can reveal strokes obscured by the thin SVG strike lines.
    with Image.open(path) as image:
        binary = image.convert("L").point(lambda value: 255 if value > 220 else 0).convert("RGB")
        answer = accepted_text(engine(np.asarray(binary), use_det=False, use_cls=False))
    return answer


def recognize(path: Path, profile: str, model_dir: Path, engine=None, model_cache=None) -> str:
    ocr_error = None
    try:
        answer = pretrained_ocr(path, engine=engine, profile=profile)
        if answer:
            return answer
    except (ImportError, OSError, RuntimeError) as error:
        ocr_error = error

    if profile != "tct":
        if ocr_error is not None:
            raise RuntimeError(f"Không chạy được RapidOCR: {ocr_error}. Cài bằng: pip install rapidocr onnxruntime")
        return ""

    metadata = custom_model_metadata(model_dir)
    if metadata is not None:
        try:
            import tensorflow as tf
        except ImportError:
            metadata = None

    if metadata is not None:
        if model_cache is None:
            model_cache = {}
        model = model_cache.get("tct")
        if model is None:
            model = tf.keras.models.load_model(model_dir / "model.keras", compile=False)
            model_cache["tct"] = model
        logits = model.predict(prepare_image(path), verbose=0)
        return decode_logits(logits, metadata["characters"])

    if ocr_error is not None:
        raise RuntimeError(f"Không chạy được OCR Python: {ocr_error}. Cài bằng: pip install rapidocr onnxruntime")
    return ""


def serve(model_dir: Path) -> None:
    engine = None
    model_cache = {}
    for line in sys.stdin:
        try:
            request = json.loads(line)
            if request.get("command") == "warmup":
                if engine is None:
                    from rapidocr import RapidOCR
                    engine = RapidOCR(params={"Global.log_level": "error"})
                response = {"ready": True}
            else:
                profile = request["profile"]
                if profile not in PROFILES:
                    raise ValueError("Unknown captcha profile")
                if engine is None:
                    from rapidocr import RapidOCR
                    engine = RapidOCR(params={"Global.log_level": "error"})
                response = {"answer": recognize(Path(request["image"]), profile, model_dir, engine, model_cache)}
        except Exception as error:
            response = {"error": str(error)}
        print(json.dumps(response, ensure_ascii=False), flush=True)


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
    parser.add_argument("--image", type=Path)
    parser.add_argument("--profile", choices=PROFILES, default="tct")
    parser.add_argument("--serve", action="store_true")
    args = parser.parse_args()
    if args.serve:
        serve(args.model_dir)
        return
    if args.image is None:
        parser.error("--image is required unless --serve is used")
    print(recognize(args.image, args.profile, args.model_dir))


if __name__ == "__main__":
    main()
