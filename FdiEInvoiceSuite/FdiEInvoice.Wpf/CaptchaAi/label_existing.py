"""Suggest or apply high-confidence OCR names for existing --NNN.png images."""

import argparse
import csv
import os
import re
from datetime import datetime
from pathlib import Path

from predict import pretrained_ocr


def main() -> None:
    default_dataset = Path(os.environ.get("LOCALAPPDATA", Path.home())) / "FdiEInvoice" / "CaptchaDataset"
    parser = argparse.ArgumentParser()
    parser.add_argument("--dataset", type=Path, default=default_dataset)
    parser.add_argument("--apply", action="store_true", help="Đổi tên ảnh; mặc định chỉ xem trước.")
    args = parser.parse_args()

    if not args.dataset.is_dir():
        parser.error(f"Không tìm thấy thư mục ảnh: {args.dataset}")

    from rapidocr import RapidOCR

    engine = RapidOCR(params={"Global.log_level": "error"})
    unlabeled = sorted(path for path in args.dataset.glob("--*.png") if re.fullmatch(r"--\d+\.png", path.name))
    renamed = 0
    uncertain = 0
    conflicts = 0
    changes = []
    for path in unlabeled:
        answer = pretrained_ocr(path, engine)
        if not answer:
            uncertain += 1
            continue
        target = path.with_name(answer + path.name)
        if target.exists():
            conflicts += 1
            continue
        if args.apply:
            try:
                path.rename(target)
            except OSError:
                conflicts += 1
                continue
            changes.append((path.name, target.name))
        if renamed < 10:
            print(f"{path.name} -> {target.name}")
        renamed += 1

    action = "Đã đổi tên" if args.apply else "Có thể đổi tên"
    print(f"{action} {renamed}/{len(unlabeled)} ảnh; chưa chắc chắn: {uncertain}; trùng tên: {conflicts}.")
    if changes:
        log_path = args.dataset / f"ocr-renames-{datetime.now():%Y%m%d-%H%M%S}.csv"
        with log_path.open("w", newline="", encoding="utf-8-sig") as log:
            writer = csv.writer(log)
            writer.writerow(("old_name", "new_name"))
            writer.writerows(changes)
        print(f"Danh sách đổi tên: {log_path}")
    if not args.apply and renamed:
        print("Kiểm tra vài mã đề xuất, sau đó chạy lại với --apply để đổi tên thật.")


if __name__ == "__main__":
    main()
