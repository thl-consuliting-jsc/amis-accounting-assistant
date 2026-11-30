#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""
================================================================================
MISA AMIS ALL-IN-ONE AUTOMATED SYNC & VERIFICATION PIPELINE
Quy trình tự động hóa toàn diện 1 lệnh:
1. Cào quét đầy đủ 27 Danh mục Đối tượng (Master Data) từ MISA live
2. Cập nhật và chuẩn hóa 278 Báo cáo thuộc 15 phân hệ kế toán
3. Lọc sạch dữ liệu rác (loại bỏ dòng nháp, làm trắng ô không số liệu)
4. Đóng gói đồng bộ vào misa_reports_full.json (Client & Server_Publish)
5. Chạy kiểm thử tự động so sánh danh mục 1:1 (yêu cầu 100% khớp)
6. Kiểm thử Live Browser xác nhận giao diện chuẩn MISA và chụp ảnh lưu artifact
================================================================================
"""

import os
import sys
import subprocess
import time
import json

BASE_DIR = r"d:\2026\1.Work\9.PHUONG"

def run_step(step_name, command, cwd=BASE_DIR):
    print(f"\n{'='*70}")
    print(f"  BƯỚC: {step_name}")
    print(f"  LỆNH: {command}")
    print(f"{'='*70}")
    start_time = time.time()
    try:
        proc = subprocess.run(command, cwd=cwd, shell=True, text=True, capture_output=True, encoding="utf-8")
        elapsed = time.time() - start_time
        if proc.returncode == 0:
            print(f"✓ THÀNH CÔNG ({elapsed:.1f}s)")
            if proc.stdout:
                lines = [l for l in proc.stdout.splitlines() if l.strip()]
                print("  " + "\n  ".join(lines[-10:]))
            return True
        else:
            print(f"✗ THẤT BẠI ({elapsed:.1f}s)")
            if proc.stderr:
                print("  Lỗi stderr:\n" + proc.stderr[:500])
            if proc.stdout:
                print("  Log stdout:\n" + proc.stdout[-500:])
            return False
    except Exception as e:
        print(f"✗ Ngoại lệ khi thực thi: {e}")
        return False

def main():
    print("=" * 80)
    print("   KHỞI ĐỘNG PIPELINE QUÉT ĐÚNG & ĐỦ TOÀN DIỆN MISA AMIS")
    print("=" * 80)

    # 1. Quét 27 danh mục Master Data từ Live Chrome
    print("\n[1/5] Quét dữ liệu 27 Danh mục Đối tượng (Master Data)...")
    ok1 = run_step("Cào quét 27 Danh mục Master Data", "python misa_dictionary_crawler.py")

    # 2. Quét và đồng bộ 278 Báo cáo kế toán
    print("\n[2/5] Cập nhật 278 Báo cáo & Template số liệu...")
    ok2 = run_step("Tái tạo Catalog 278 Báo cáo", "python build_and_update_full_misa_catalog.py")

    # 3. Làm sạch dữ liệu và đóng gói vào misa_reports_full.json
    print("\n[3/5] Làm sạch và đóng gói 2 khối dữ liệu...")
    ok3 = run_step("Đóng gói JSON 2 tầng (Báo cáo + Master Data)", "python export_all_misa_master_data.py")

    # 4. Kiểm thử so sánh danh mục 1:1
    print("\n[4/5] Chạy Tool đối chiếu danh mục 1:1...")
    ok4 = run_step("Kiểm thử đối chiếu danh mục", "python test_and_compare_all_misa_items.py")

    # 5. Kiểm thử Live Browser xác thực giao diện
    print("\n[5/6] Kiểm thử Live Browser & Chụp ảnh đối chiếu...")
    ok5 = run_step("Kiểm thử Live Browser Danh mục & Khách hàng", "python verify_danh_muc_live.py")

    # 6. Kiểm thử đối chiếu Logic Nghiệp vụ & Tương tác 1:1
    print("\n[6/7] Kiểm thử đối chiếu Logic Nghiệp vụ & Tương tác 1:1...")
    ok6 = run_step("Kiểm thử 10 Quy tắc Logic Nghiệp vụ MISA", "python .agents/skills/misa-full-sync/scripts/verify_misa_logic_parity.py")

    # 7. Kiểm thử đối chiếu Lọc dữ liệu & Tìm kiếm chuẩn MISA
    print("\n[7/7] Kiểm thử đối chiếu Lọc dữ liệu & Tìm kiếm chuẩn MISA...")
    ok7 = run_step("Kiểm thử Bộ lọc & Tìm kiếm MISA 1:1", "python .agents/skills/misa-full-sync/scripts/verify_misa_filter_parity.py")

    print("\n" + "=" * 80)
    print("   TỔNG KẾT PIPELINE QUÉT & ĐỒNG BỘ DỮ LIỆU:")
    print(f"   - Bước 1 (Master Data 27 danh mục): {'✓ PASS' if ok1 else '✗ FAIL'}")
    print(f"   - Bước 2 (Catalog 278 báo cáo):     {'✓ PASS' if ok2 else '✗ FAIL'}")
    print(f"   - Bước 3 (Đóng gói JSON 2 tầng):    {'✓ PASS' if ok3 else '✗ FAIL'}")
    print(f"   - Bước 4 (So sánh 1:1 đạt 100%):    {'✓ PASS' if ok4 else '✗ FAIL'}")
    print(f"   - Bước 5 (Kiểm thử Live Browser):   {'✓ PASS' if ok5 else '✗ FAIL'}")
    print(f"   - Bước 6 (Đối chiếu Logic Nghiệp vụ):{'✓ PASS' if ok6 else '✗ FAIL'}")
    print(f"   - Bước 7 (Đối chiếu Bộ lọc & Tìm kiếm):{'✓ PASS' if ok7 else '✗ FAIL'}")
    print("=" * 80)

    if all([ok1, ok2, ok3, ok4, ok5, ok6, ok7]):
        print("\n>>> TẤT CẢ CÁC BƯỚC ĐỀU ĐẠT CHUẨN 100%! HỆ THỐNG ĐÃ ĐỒNG BỘ ĐÚNG VÀ ĐỦ!")
        return 0
    else:
        print("\n>>> CẢNH BÁO: CÓ BƯỚC CHƯA ĐẠT. VUI LÒNG KIỂM TRA LẠI CHI TIẾT TRÊN.")
        return 1

if __name__ == "__main__":
    sys.exit(main())
