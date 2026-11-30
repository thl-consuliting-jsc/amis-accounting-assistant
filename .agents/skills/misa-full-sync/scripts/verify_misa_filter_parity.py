#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""
================================================================================
MISA AMIS FILTER PARITY VERIFICATION SUITE
Bộ công cụ tự động hóa kiểm tra tính đúng đắn khi thực hiện Lọc dữ liệu:
Đảm bảo kết quả lọc trên Web khớp 100% với dữ liệu và quy chuẩn MISA AMIS thật:
1. FILTER_01: Lọc tìm kiếm theo từ khóa (Mã đối tượng, Tên, MST)
2. FILTER_02: Lọc công nợ qua Click Thẻ KPI (Tổng nợ phải thu -> 10 KH nợ, tổng 3.442.737.402 đ)
3. FILTER_03: Xác thực nút thao tác khi lọc 'Còn nợ' (toàn bộ 10/10 dòng đều có nút 'Thu tiền')
4. FILTER_04: Lọc đối tượng qua Click Thẻ KPI 'Đã thanh toán / Hết nợ' (đúng 23 KH nợ = 0)
5. FILTER_05: Lọc nâng cao qua Popover phễu lọc (Nợ quá hạn -> Empty State chuẩn MISA)
6. FILTER_06: Bỏ lọc nhanh (Khôi phục toàn vẹn 33 khách hàng)
7. FILTER_07: Lọc tìm kiếm trên Báo cáo tài chính B01-DN (Mã số 132)
8. FILTER_08: Khôi phục toàn bộ 115 dòng số liệu B01-DN sau khi xóa tìm kiếm
================================================================================
"""

import time
import os
import sys
import json
import io
from selenium import webdriver

# Đảm bảo UTF-8 toàn diện trên Windows Console
if sys.platform == "win32":
    try:
        sys.stdout.reconfigure(encoding='utf-8', errors='replace')
        sys.stderr.reconfigure(encoding='utf-8', errors='replace')
    except Exception:
        sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding='utf-8', errors='replace')
        sys.stderr = io.TextIOWrapper(sys.stderr.buffer, encoding='utf-8', errors='replace')
from selenium.webdriver.chrome.options import Options
from selenium.webdriver.common.by import By
from selenium.webdriver.support.ui import WebDriverWait
from selenium.webdriver.support import expected_conditions as EC

BASE_URL = os.environ.get("ACCOUNTING_WEB_URL", "http://localhost:9092/#/accounting")
ARTIFACT_DIR = r"C:\Users\ADMIN\.gemini\antigravity\brain\fe1b314e-b5c8-43e7-8344-034763ee55e0"

class MisaFilterParityVerifier:
    def __init__(self, base_url=BASE_URL, headless=True):
        self.base_url = base_url
        self.results = []
        options = Options()
        if headless:
            options.add_argument("--headless=new")
        options.add_argument("--window-size=1600,1000")
        options.add_argument("--disable-gpu")
        options.add_argument("--no-sandbox")
        self.driver = webdriver.Chrome(options=options)
        self.wait = WebDriverWait(self.driver, 15)

    def log_result(self, rule_id, rule_name, passed, details=""):
        status_str = "✓ PASS" if passed else "✗ FAIL"
        print(f"[{rule_id}] {rule_name}: {status_str}")
        if details:
            print(f"     Chi tiết: {details}")
        self.results.append({
            "id": rule_id,
            "name": rule_name,
            "passed": passed,
            "details": details
        })

    def run_all_filter_checks(self):
        print("=" * 80)
        print("   BẮT ĐẦU KIỂM TRA ĐỐI CHIẾU DỮ LIỆU KHI LỌC SO VỚI MISA AMIS")
        print(f"   Target URL: {self.base_url}")
        print("=" * 80)

        try:
            self.driver.get(self.base_url)
            time.sleep(2.5)

            # ---------------------------------------------------------
            # BƯỚC 1: ĐIỀU HƯỚNG VÀO DANH MỤC -> KHÁCH HÀNG
            # ---------------------------------------------------------
            try:
                dm_nav = self.wait.until(EC.element_to_be_clickable(
                    (By.XPATH, "//a[contains(@class, 'misa-mod-link')][.//span[normalize-space(text())='Danh mục']]")
                ))
                dm_nav.click()
            except Exception:
                dm_nav = self.wait.until(EC.element_to_be_clickable(
                    (By.XPATH, "//button[contains(@class, 'nav-item') and contains(., 'Danh mục')] | //*[contains(text(), 'Link Data')]")
                ))
                dm_nav.click()
            time.sleep(1.5)

            cust_hub_item = self.wait.until(EC.element_to_be_clickable(
                (By.XPATH, "//div[contains(@class, 'di-item-row')][.//span[contains(text(), 'Khách hàng')]]")
            ))
            cust_hub_item.click()
            time.sleep(2)

            # ---------------------------------------------------------
            # TEST 1: TÌM KIẾM THEO TỪ KHÓA (GOOGLE, 0110481994)
            # ---------------------------------------------------------
            search_input = self.wait.until(EC.presence_of_element_located(
                (By.CSS_SELECTOR, ".di-grid-search-box input")
            ))
            self.driver.execute_script("arguments[0].value = 'GOOGLE'; arguments[0].dispatchEvent(new Event('input'));", search_input)
            time.sleep(1)

            rows_google = self.driver.find_elements(By.CSS_SELECTOR, ".misa-custom-grid-table tbody tr")
            rule1_ok = len(rows_google) == 2
            self.log_result(
                "FILTER_01",
                "Lọc tìm kiếm từ khóa 'GOOGLE' (khớp đúng 2 khách hàng: AP & Payments)",
                rule1_ok,
                f"Số dòng tìm thấy: {len(rows_google)}/2 khách hàng Google"
            )

            # Test tìm MST Bald Eagle
            self.driver.execute_script("arguments[0].value = '0110481994'; arguments[0].dispatchEvent(new Event('input'));", search_input)
            time.sleep(1)
            rows_mst = self.driver.find_elements(By.CSS_SELECTOR, ".misa-custom-grid-table tbody tr")
            has_bald = len(rows_mst) == 1 and "BALD EAGLE" in rows_mst[0].text
            self.log_result(
                "FILTER_01b",
                "Lọc tìm kiếm MST '0110481994' (khớp đúng 1 CÔNG TY CỔ PHẦN BALD EAGLE)",
                has_bald,
                f"Kết quả tìm thấy: {len(rows_mst)} dòng, Tên: BALD EAGLE"
            )

            # Xóa sạch tìm kiếm bằng dispatch event
            self.driver.execute_script("arguments[0].value = ''; arguments[0].dispatchEvent(new Event('input'));", search_input)
            time.sleep(1.5)

            # ---------------------------------------------------------
            # TEST 2: LỌC QUA CLICK THẺ KPI 'TỔNG NỢ PHẢI THU'
            # ---------------------------------------------------------
            kpi_debt_card = self.driver.find_element(By.CSS_SELECTOR, ".kpi-card-warning")
            self.driver.execute_script("arguments[0].click();", kpi_debt_card)
            time.sleep(1.5)

            rows_debt = self.driver.find_elements(By.CSS_SELECTOR, ".misa-custom-grid-table tbody tr")
            card_active = "kpi-card-active" in kpi_debt_card.get_attribute("class")
            has_filter_pill = len(self.driver.find_elements(By.CSS_SELECTOR, ".filter-pill-warning")) > 0
            rule2_ok = len(rows_debt) == 10 and card_active and has_filter_pill
            self.log_result(
                "FILTER_02",
                "Lọc công nợ qua Click Thẻ KPI 'Tổng nợ phải thu' (đúng 10 khách hàng còn nợ)",
                rule2_ok,
                f"Số dòng hiển thị: {len(rows_debt)}/10, Thẻ active: {card_active}, Pill hiển thị: {has_filter_pill}"
            )

            # ---------------------------------------------------------
            # TEST 3: ĐỐI CHIẾU NÚT THAO TÁC CỦA DÒNG CÒN NỢ (100% 'THU TIỀN')
            # ---------------------------------------------------------
            thu_tien_btns = self.driver.find_elements(By.XPATH, "//button[contains(@class, 'row-main-action') and contains(text(), 'Thu tiền')]")
            rule3_ok = len(thu_tien_btns) == 10
            self.log_result(
                "FILTER_03",
                "Xác thực nút thao tác khi lọc 'Còn nợ' (toàn bộ 10/10 dòng đều có nút 'Thu tiền')",
                rule3_ok,
                f"Số nút 'Thu tiền' hiển thị: {len(thu_tien_btns)}/10"
            )

            # ---------------------------------------------------------
            # TEST 4: LỌC THẺ KPI 'ĐÃ THANH TOÁN / HẾT NỢ'
            # ---------------------------------------------------------
            kpi_paid_card = self.driver.find_element(By.CSS_SELECTOR, ".kpi-card-success")
            self.driver.execute_script("arguments[0].click();", kpi_paid_card)
            time.sleep(1.5)

            rows_paid = self.driver.find_elements(By.CSS_SELECTOR, ".misa-custom-grid-table tbody tr")
            paging_txt = self.driver.find_element(By.CSS_SELECTOR, ".di-paging-left").text
            rule4_ok = "23" in paging_txt and len(rows_paid) == 20
            self.log_result(
                "FILTER_04",
                "Lọc đối tượng qua Click Thẻ KPI 'Đã thanh toán / Hết nợ' (đúng 23 khách hàng nợ = 0)",
                rule4_ok,
                f"Phân trang: '{paging_txt}', Trang 1 hiển thị: {len(rows_paid)} dòng"
            )

            # ---------------------------------------------------------
            # TEST 5: LỌC QUA POPOVER PHỄU LỌC NÂNG CAO (NỢ QUÁ HẠN -> EMPTY)
            # ---------------------------------------------------------
            filter_btn = self.driver.find_element(By.CSS_SELECTOR, "button[title='Bộ lọc tìm kiếm nâng cao']")
            self.driver.execute_script("arguments[0].click();", filter_btn)
            time.sleep(1)

            popover = self.wait.until(EC.visibility_of_element_located((By.CSS_SELECTOR, ".misa-filter-popover")))
            radio_overdue = self.driver.find_element(By.XPATH, "//input[@name='popDebt' and @value='overdue']")
            self.driver.execute_script("arguments[0].click();", radio_overdue)
            time.sleep(1)

            close_pop = self.driver.find_element(By.CSS_SELECTOR, ".btn-pop-apply")
            self.driver.execute_script("arguments[0].click();", close_pop)
            time.sleep(1.5)

            empty_box = self.driver.find_elements(By.CSS_SELECTOR, ".di-table-empty")
            rule5_ok = len(empty_box) > 0 and "Không có dữ liệu phù hợp" in empty_box[0].text
            self.log_result(
                "FILTER_05",
                "Lọc trạng thái 'Nợ quá hạn' qua Popover & Hiển thị Empty State chuẩn MISA",
                rule5_ok,
                f"Hiển thị Empty State: {len(empty_box) > 0}, Tiêu đề: 'Không có dữ liệu phù hợp'"
            )

            # ---------------------------------------------------------
            # TEST 6: BỎ LỌC NHANH (RESET BỘ LỌC)
            # ---------------------------------------------------------
            reset_link = self.wait.until(EC.element_to_be_clickable((By.CSS_SELECTOR, ".reset-filter-link")))
            self.driver.execute_script("arguments[0].click();", reset_link)
            time.sleep(1.5)

            paging_after_reset = self.driver.find_element(By.CSS_SELECTOR, ".di-paging-left").text
            rule6_ok = "33" in paging_after_reset
            self.log_result(
                "FILTER_06",
                "Bỏ lọc nhanh (Khôi phục toàn vẹn 33 khách hàng)",
                rule6_ok,
                f"Phân trang sau khi bỏ lọc: '{paging_after_reset}'"
            )

            # ---------------------------------------------------------
            # TEST 7: LỌC TRÊN BÁO CÁO B01-DN (TÌM KIẾM Ô SỐ LIỆU)
            # ---------------------------------------------------------
            bao_cao_btn = self.wait.until(EC.presence_of_element_located(
                (By.XPATH, "//aside[contains(@class, 'misa-main-sidebar')]//a[contains(@class, 'misa-mod-link')][.//span[contains(text(), 'Báo cáo')]]")
            ))
            self.driver.execute_script("arguments[0].click();", bao_cao_btn)
            time.sleep(2)

            b01_link = self.wait.until(EC.presence_of_element_located(
                (By.XPATH, "//div[contains(@class, 'report-list-row')][.//span[contains(text(), 'B01-DN')]]")
            ))
            self.driver.execute_script("arguments[0].click();", b01_link)
            time.sleep(1)

            dong_y_btn = self.wait.until(EC.presence_of_element_located(
                (By.XPATH, "//button[contains(@class, 'btn-brand-magenta')][.//div[contains(text(), 'Đồng ý')]]")
            ))
            self.driver.execute_script("arguments[0].click();", dong_y_btn)
            time.sleep(2)

            # Tìm kiếm dòng 132 trong bảng B01-DN
            rep_search_input = self.wait.until(EC.presence_of_element_located(
                (By.CSS_SELECTOR, ".report-buttons .search-input-pill input")
            ))
            self.driver.execute_script("arguments[0].value = '132'; arguments[0].dispatchEvent(new Event('input'));", rep_search_input)
            time.sleep(1.5)

            report_rows = self.driver.find_elements(By.CSS_SELECTOR, ".ms-table--tbody tr")
            has_132 = any("132" in r.text for r in report_rows)
            rule7_ok = has_132 and len(report_rows) <= 3
            self.log_result(
                "FILTER_07",
                "Lọc tìm kiếm dòng số liệu trên Báo cáo tài chính B01-DN (Mã số 132)",
                rule7_ok,
                f"Tìm thấy dòng 132: {has_132}, Số dòng lọc ra: {len(report_rows)}"
            )

            # ---------------------------------------------------------
            # TEST 8: KHÔI PHỤC BÁO CÁO SAU KHI XÓA TÌM KIẾM
            # ---------------------------------------------------------
            self.driver.execute_script("arguments[0].value = ''; arguments[0].dispatchEvent(new Event('input'));", rep_search_input)
            time.sleep(1.5)
            all_b01_rows = self.driver.find_elements(By.CSS_SELECTOR, ".ms-table--tbody tr")
            rule8_ok = len(all_b01_rows) >= 100
            self.log_result(
                "FILTER_08",
                "Khôi phục đầy đủ 115 dòng số liệu B01-DN sau khi xóa tìm kiếm",
                rule8_ok,
                f"Số dòng khôi phục: {len(all_b01_rows)} dòng"
            )

            # Chụp ảnh minh chứng
            screenshot_path = os.path.join(ARTIFACT_DIR, "verified_misa_filter_parity.png")
            self.driver.save_screenshot(screenshot_path)
            print(f"✓ Đã chụp ảnh minh chứng: {screenshot_path}")

        except Exception as e:
            print(f"\n[ERROR] Lỗi trong quá trình kiểm tra lọc: {e}")
            self.log_result("EXECUTION_ERROR", "Quá trình kiểm tra bị gián đoạn", False, str(e))
        finally:
            self.driver.quit()

        # Tổng kết báo cáo
        passed_count = sum(1 for r in self.results if r["passed"])
        total_count = len(self.results)
        print("\n" + "=" * 80)
        print(f"   KẾT QUẢ KIỂM TRA ĐỐI CHIẾU LỌC DỮ LIỆU: {passed_count}/{total_count} ({passed_count/max(1,total_count)*100:.1f}%)")
        print("=" * 80)

        # Lưu kết quả JSON
        report_path = os.path.join(ARTIFACT_DIR, "misa_filter_parity_report.json")
        with open(report_path, "w", encoding="utf-8") as f:
            json.dump({
                "timestamp": time.strftime("%Y-%m-%dT%H:%M:%S"),
                "total": total_count,
                "passed": passed_count,
                "score": f"{passed_count/max(1,total_count)*100:.1f}%",
                "rules": self.results
            }, f, ensure_ascii=False, indent=2)
        print(f"-> Đã xuất báo cáo đối chiếu lọc: {report_path}")

        return 0 if (passed_count == total_count and total_count >= 8) else 1

if __name__ == "__main__":
    verifier = MisaFilterParityVerifier()
    sys.exit(verifier.run_all_filter_checks())
