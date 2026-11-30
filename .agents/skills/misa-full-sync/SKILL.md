---
name: misa-full-sync
description: >-
  Chuẩn quy trình vận hành và bộ công cụ tự động hóa cào quét, làm sạch, đóng gói và kiểm thử đối chiếu 100% dữ liệu MISA AMIS cho dự án Trợ lý Kế toán. Kích hoạt skill này mỗi khi người dùng yêu cầu quét dữ liệu, đồng bộ MISA, hoặc kiểm tra tính đúng đủ giữa ứng dụng và MISA AMIS thật để đảm bảo không bao giờ bị thiếu sót bất kỳ báo cáo hay danh mục đối tượng nào.
---

# MISA AMIS FULL SYNC & VERIFICATION SKILL

Skill này quy định quy trình chuẩn (SOP) và cung cấp bộ công cụ tự động hóa để đảm bảo hệ thống **luôn cào quét, làm sạch, đóng gói và đối chiếu đúng - đủ 100% dữ liệu từ MISA AMIS**, đồng thời **bảo đảm khi click sâu vào bất kỳ mục nào (chi tiết bản ghi, tờ in số liệu, drawer tham số) giao diện và dữ liệu live đều khớp 1:1 với MISA gốc**, tránh việc người dùng phải nhắc nhở hoặc kiểm tra lại nhiều lần.

---

## 1. Nguyên tắc cốt lõi: Kiến trúc 2 khối dữ liệu MISA

MISA AMIS có 2 khối dữ liệu hoàn toàn tách biệt, **bắt buộc luôn xử lý và kiểm thử đầy đủ cả 2 khối song song**:

### Khối 1: Danh mục Báo cáo (278 Báo cáo / 15 Phân hệ)
- **Nguồn URL**: `https://actapp.misa.vn/app/report`
- **15 Phân hệ chuẩn**:
  1. *Yêu thích*: Đúng 19 báo cáo sao vàng theo thứ tự ưu tiên.
  2. *Báo cáo tài chính*: Đúng 10 báo cáo chia 2 cột đối xứng (5 trái - 5 phải).
  3. *Báo cáo phân tích*: 18 báo cáo (2 nhóm con).
  4. *Tiền mặt*: 5 báo cáo.
  5. *Tiền gửi*: 12 báo cáo (3 nhóm con).
  6. *Mua hàng*: 30 báo cáo (7 nhóm con).
  7. *Bán hàng*: 67 báo cáo (8 nhóm con).
  8. *Kho*: 15 báo cáo (4 nhóm con).
  9. *Công cụ dụng cụ*: 9 báo cáo (3 nhóm con).
  10. *Tài sản cố định*: 5 báo cáo (2 nhóm con).
  11. *Tiền lương*: 3 báo cáo.
  12. *Thuế*: 6 báo cáo.
  13. *Giá thành*: 40 báo cáo (5 nhóm con).
  14. *Tổng hợp*: 26 báo cáo (4 nhóm con).
  15. *Báo cáo đối chiếu*: 13 báo cáo.
- **Tiêu chuẩn tờ in & Click sâu**:
  - Các ô không phát sinh số liệu phải để **chuỗi rỗng `""` (trắng tinh)**, tuyệt đối không để dấu gạch ngang rác `–` hoặc `-`.
  - Tiêu đề trên tờ in A4 là tiêu đề sạch, không gắn tiền tố mã (VD: `BẢNG CÂN ĐỐI KẾ TOÁN`, không phải `B01-DN: BẢNG CÂN ĐỐI KẾ TOÁN`).
  - Drawer tham số nút hành động là **`Đồng ý`** (không phải `Xem báo cáo`).

---

### Khối 2: Danh mục Đối tượng / Master Data (27 Danh mục / 1.034+ bản ghi)
- **Nguồn URL**: `https://actapp.misa.vn/app/DI/*`
- **Các danh mục trọng yếu**:
  - `DICustomer` (Khách hàng): Đầy đủ 33 khách hàng, lọc bỏ dòng nháp rỗng phát sinh khi test nút Thêm.
  - `DIVendor` (Nhà cung cấp): 141 bản ghi.
  - `DIEmployee` (Nhân viên): 24 bản ghi.
  - `DIAccount` (Hệ thống tài khoản): 76 tài khoản.
  - `DIAccountDefaultNew` (Tài khoản ngầm định): 171 bản ghi.
  - `DIInventoryItems` (Vật tư hàng hóa): 22 bản ghi.
  - Cùng các danh mục Thuế, Loại tiền, Đơn vị tính, Ngân hàng, v.v. (tổng 1.034 bản ghi).
- **Tiêu chuẩn giao diện Danh mục Đối tượng**:
  - Không có cột `STT` thừa (MISA gốc chỉ có Checkbox, Mã, Tên, Địa chỉ, Công nợ, Chức năng).
  - 3 thẻ KPI trên cùng:
    - *Khách hàng*: Nợ quá hạn = `0` | Tổng nợ phải thu = `3.442.737.402` | Đã thanh toán (30 ngày gần đây) = `0` (đồng hồ `15:10`).
    - *Nhà cung cấp*: Nợ quá hạn = `0` | Tổng nợ phải trả = `727.696.843` | Đã thanh toán = `0` (đồng hồ `15:10`).
  - Thanh thao tác hàng loạt xuất hiện khi có dòng được chọn:
    `Đã chọn 1 | Bỏ chọn | > Gộp | Phân nhóm khách hàng hàng loạt | Xóa`.
  - Dòng được chọn có nền viền hồng nhạt `#fdf2f8`.
  - Nút chức năng tự động:
    - Công nợ > 0: Hiển thị **`Thu tiền v`**.
    - Công nợ = 0: Hiển thị **`Lập CT bán hàng v`**.
    - Các danh mục khác: Hiển thị **`Sửa`**.
  - Phân trang chuẩn: `Tổng số: 33 | Đã chọn: 1`, `Số dòng/trang: 20`, `< 1 2 >`.

---

## 2. QUY CHUẨN "CLICK SÂU" (DEEP-DRILLDOWN STANDARD) KHI CÀO BẤT KỲ MỤC NÀO

Bất cứ khi nào người dùng yêu cầu cào một mục cụ thể (Khách hàng, NCC, Báo cáo, Chứng từ, Hóa đơn...):

1. **Không chỉ lấy bảng danh sách bên ngoài**:
   - Phải truy cập MISA live qua Chrome session, thực hiện click sâu vào dòng dữ liệu (click chi tiết, form sửa/xem, popup tham số, phiếu chứng từ gốc).
   - Thu thập đầy đủ cấu trúc form bên trong: các tab, các nhóm trường (Thông tin chung, Liên hệ, Tài khoản ngân hàng, Địa chỉ giao hàng, Lịch sử công nợ, Chứng từ liên quan).
2. **Đối chiếu giao diện Click sâu trên Web mình**:
   - Khi người dùng click vào dòng trên web mình, giao diện modal/drawer/tờ in bật lên phải có layout và số liệu live chuẩn xác 1:1 với MISA thật.
   - Nút hành động phải khớp chuẩn: "Đồng ý", "Cất", "Cất và thêm", "Hủy", "Thu tiền", "Lập CT bán hàng".
   - Tuyệt đối không để ô trống hiển thị ký tự rác `-` hay `NaN` hay `undefined`.
3. **Bằng chứng kiểm thử tự động (Visual Proof)**:
   - Dùng Selenium chụp ảnh đối chiếu cả 2 trạng thái: (1) Danh sách bên ngoài, (2) Chi tiết bên trong khi click sâu.
   - Nhúng ảnh vào artifact carousel để kiểm chứng trực quan trước khi báo cáo hoàn thành.

---

## 3. QUY CHUẨN ĐỐI CHIẾU LOGIC NGHIỆP VỤ & TƯƠNG TÁC (LOGIC PARITY STANDARD)

Khi cào dữ liệu và đưa vào web, không chỉ dừng lại ở text thuần hay danh sách thô, hệ thống **bắt buộc kiểm thử và đảm bảo 10 quy tắc logic nghiệp vụ tương tác 1:1 với MISA AMIS**:

1. **RULE_01 - Cấu trúc bảng & 3 Thẻ KPI chuẩn MISA**:
   - Master Data không có cột `STT` thừa. Cấu trúc chuẩn: Checkbox, Mã đối tượng, Tên đối tượng, Địa chỉ, Công nợ, Chức năng.
   - 3 thẻ KPI trên đầu: Nợ quá hạn, Tổng nợ phải thu, Đã thanh toán (30 ngày gần đây) kèm đồng hồ thời gian chuẩn xác.
2. **RULE_02 - Phân định nút hành động động theo Công nợ**:
   - Dòng có Công nợ = 0: Nút chính là **`Lập CT bán hàng v`**.
   - Dòng có Công nợ > 0: Nút chính tự động chuyển thành **`Thu tiền v`**.
3. **RULE_03 - Logic Chứng từ bán hàng (Sales Voucher Modal)**:
   - Khi bấm "Lập CT bán hàng": Mở modal chuẩn MISA, hỗ trợ nhập mã hàng, tính thuế GTGT (8% / 10%), tự động cộng công nợ vào khách hàng khi bấm "Cất" và chuyển đổi nút thành "Thu tiền".
4. **RULE_04 - Logic Thu tiền khách hàng (Receipt Voucher Modal)**:
   - Khi bấm "Thu tiền": Mở dialog thu tiền, tự động điền sẵn số dư nợ hiện tại, cho phép chọn tài khoản thanh toán (Tiền mặt 1111 / Techcombank 1121). Khi bấm "Thu tiền", công nợ trừ về 0 và nút đổi lại thành "Lập CT bán hàng".
5. **RULE_05 - Logic Form Thêm mới Đối tượng**:
   - Hỗ trợ nút "+ Thêm", tự động sinh mã liên tục (VD: `KH00034`), radio chọn Tổ chức / Cá nhân, tra cứu mã số thuế tự động từ Tổng cục Thuế.
6. **RULE_06 - Logic Chỉnh sửa khi Double-Click dòng**:
   - Double-click vào bất kỳ dòng nào trên lưới mở form Chỉnh sửa đối tượng với đầy đủ 5 tab: Thông tin chung, Liên hệ, Điều khoản thanh toán, Tài khoản ngân hàng, Địa chỉ giao hàng.
7. **RULE_07 - Active Cell Selection viền xanh MISA**:
   - Trên bảng báo cáo (B01-DN, B02-DN...), ô được focus phải có viền nét đôi màu xanh dương `#0073e6`, nền `#eef6ff` chuẩn MISA (khớp ô 132 trong ảnh chụp MISA thật).
8. **RULE_08 - Khoan sâu 3 tầng Mã số 132 (Trả trước người bán)**:
   - Click vào mã số 132 trên B01-DN phải mở Sổ chi tiết TK 331 (Nhà cung cấp SAVOR VIỆT NAM - MST `0108299106`, số dư nợ `57.576.493 đ`).
9. **RULE_09 - Khoan sâu 2 cấp Mã số 131 (Phải thu khách hàng)**:
   - Click vào mã số 131 trên B01-DN mở Bảng tổng hợp công nợ 131 (16 khách hàng). Click tiếp vào từng khách hàng mở Sổ chi tiết phát sinh chứng từ cấp 2 (hóa đơn BH, phiếu thu PT).
10. **RULE_10 - Khoan sâu Mã số 111 (Tiền & tương đương tiền)**:
    - Click vào mã số 111 mở Sổ cái chi tiết TK 111 & TK 112, đối chiếu khớp chính xác `350.534.691 đ`.

---

## 4. QUY CHUẨN ĐỐI CHIẾU DỮ LIỆU KHI LỌC (FILTER PARITY STANDARD)

Khi thực hiện thao tác lọc trên Web Trợ lý Kế toán, hệ thống **bắt buộc kiểm thử và đảm bảo số liệu, số dòng, trạng thái nút và giao diện khớp 100% với MISA AMIS**:

1. **FILTER_01 - Lọc tìm kiếm theo từ khóa (Mã, Tên, MST, Địa chỉ)**:
   - Tìm kiếm `"GOOGLE"`: Phải trả về đúng 2 khách hàng (`KH00002`: GOOGLE ASIA PACIFIC PTE LTD. và `KH00004`: Google Payments Corporation).
   - Tìm kiếm Mã số thuế `"0110481994"`: Phải trả về đúng 1 bản ghi duy nhất là `CÔNG TY CỔ PHẦN BALD EAGLE`.
   - Tìm kiếm chuỗi không tồn tại: Bảng hiển thị thông báo rỗng chuẩn MISA: *"Không có dữ liệu phù hợp"*, không làm sập layout.
   - Khi xóa từ khóa tìm kiếm: Lưới dữ liệu lập tức khôi phục đầy đủ 33 khách hàng.

2. **FILTER_02 - Lọc công nợ qua Click Thẻ KPI 'Tổng nợ phải thu'**:
   - Khi click vào thẻ KPI "Tổng nợ phải thu": Thẻ được active (viền xanh `#0073e6`, nền `#eef6ff`), xuất hiện pill lọc `Còn nợ (10)`.
   - Lưới dữ liệu lọc chính xác đúng 10 khách hàng có công nợ > 0 (`KH00002`, `KH00007`, `KH00009`, `KH00013`, `KH00014`, `KH00015`, `KH00016`, `KH00019`, `NCC00008`, `NCC00018`).
   - Tổng công nợ của 10 khách hàng này phải bằng đúng **`3.442.737.402 đ`** (khớp chính xác số tiền trên thẻ KPI).
   - Toàn bộ 10/10 dòng này đều có nút chức năng chính là **`Thu tiền`**.

3. **FILTER_03 - Lọc qua Click Thẻ KPI 'Đã thanh toán / Hết nợ'**:
   - Khi click vào thẻ KPI "Đã thanh toán (30 ngày gần đây)": Lưới dữ liệu lọc chính xác đúng 23 khách hàng có công nợ = 0.
   - Toàn bộ các dòng hết nợ đều có nút chức năng chính là **`Lập CT bán hàng`**.

4. **FILTER_04 - Lọc nâng cao qua Popover phễu lọc**:
   - Click nút phễu lọc (`fa-filter`) trên thanh công cụ mở popover lọc:
     - Chọn "Nợ quá hạn": Hiển thị đúng 0 bản ghi (với Empty State chuẩn MISA).
     - Chọn "Còn nợ": Hiển thị 10 bản ghi.
     - Chọn "Hết nợ": Hiển thị 23 bản ghi.
     - Chọn Phân loại: "Tổ chức" vs "Cá nhân".
     - Bấm "Đặt lại": Khôi phục về "Tất cả" (33 bản ghi).

5. **FILTER_05 - Lọc tìm kiếm số liệu trên Báo cáo tài chính (B01-DN)**:
   - Khi nhập mã số `"132"` vào ô tìm kiếm báo cáo: Bảng báo cáo lọc đúng chỉ tiêu "Trả trước cho người bán" (Mã số 132).
   - Khi nhập mã số `"111"`: Bảng báo cáo lọc đúng chỉ tiêu "Tiền và các khoản tương đương tiền" (Mã số 111).
   - Khi xóa tìm kiếm: Khôi phục toàn bộ 115 dòng báo cáo mà không cần tải lại trang.

6. **FILTER_06 - Bộ công cụ kiểm thử Lọc dữ liệu tự động**:
   - Chạy lệnh kiểm thử độc lập:
     ```bash
     python .agents/skills/misa-full-sync/scripts/verify_misa_filter_parity.py
     ```
   - Yêu cầu đạt điểm tuyệt đối: **8/8 (100.0% PASS)** và xuất file báo cáo `misa_filter_parity_report.json`.

---

## 5. MA TRẬN 50+ TRƯỜNG HỢP KIỂM THỬ ĐỐI CHIẾU 8 TRỤ CỘT (PARITY MATRIX)

Toàn bộ các trường hợp kiểm thử chi tiết được quản lý tập trung và kiểm thử tự động qua 8 trụ cột:
1. **Trụ cột 1 - Master Data (12 cases)**: 27 Danh mục, 33 KH, 141 NCC, 24 NV, 76 TK, định dạng tiền, 3 thẻ KPI.
2. **Trụ cột 2 - Báo cáo & Sổ sách (10 cases)**: 278 Báo cáo, 15 Phân hệ, 19 Yêu thích, B01-DN 115 dòng, ô trống `""`.
3. **Trụ cột 3 - Tương tác Sâu (6 cases)**: Active Cell `#0073e6`, Khoan sâu Mã 132 (TK 331), Mã 131, Mã 111 (Sổ cái).
4. **Trụ cột 4 - Bộ lọc & Tìm kiếm (11 cases)**: Search từ khóa, Search MST, Lọc KPI nợ, Lọc hết nợ, Popover, Reset.
5. **Trụ cột 5 - Nút Hành động & Nghiệp vụ (9 cases)**: Nút động "Thu tiền" vs "Lập CT bán hàng", Form bán hàng, Form thu tiền, Form thêm mới, Form sửa 6 tab.
6. **Trụ cột 6 - Thao tác hàng loạt & Phân trang (9 cases)**: Dòng hồng `#fdf2f8`, Gộp, Phân nhóm, Xóa hàng loạt, 20 dòng/trang, bỏ cột STT thừa.
7. **Trụ cột 7 - Xuất khẩu & In ấn (6 cases)**: Excel `.xlsx`, In A4 sạch không dính menu, XML Tổng cục Thuế, mTax, AVA AI.
8. **Trụ cột 8 - Đối soát chéo Kế toán (4 cases)**: Cân đối Tài sản = Nguồn vốn (`5.729.492.397 đ`), Khớp công nợ Master Data với BCTC.

*Xem tài liệu chi tiết*: `Tat_Ca_Cac_Truong_Hop_Kiem_Thu_Doi_Chieu_MISA.md`.

---

## 6. Bộ công cụ kiểm thử tự động & File .bat chạy nhanh

Để kiểm thử nhanh toàn bộ hệ thống (Báo cáo + Danh mục + Logic tương tác + Bộ lọc):
- **Cách 1 (File .bat tiện lợi 1-Click trên Windows)**:
  Nhấp đúp chuột vào file `TEST_BAO_CAO_VA_DANH_MUC.bat` tại thư mục gốc dự án.
- **Cách 2 (Dòng lệnh Python tổng hợp cả 4 phần)**:
  ```bash
  python test_all_misa_full.py
  ```
- **Cách 3 (Kiểm thử chuyên sâu từng phần)**:
  - Kiểm thử 278 báo cáo: `python test_and_compare_all_misa_items.py`
  - Kiểm thử 27 danh mục: `python verify_danh_muc_live.py`
  - Kiểm thử 10 quy tắc logic: `python .agents/skills/misa-full-sync/scripts/verify_misa_logic_parity.py`
  - Kiểm thử 9 kịch bản lọc: `python .agents/skills/misa-full-sync/scripts/verify_misa_filter_parity.py`

---

## 7. Quy trình thực thi Pipeline tự động (1 Lệnh duy nhất)

Để cào quét, làm sạch, đóng gói và kiểm thử đầy đủ cả 2 khối mà không cần thao tác thủ công, chạy lệnh:

```bash
python .agents/skills/misa-full-sync/scripts/run_full_sync.py
```

---

## 8. Checklist nghiệm thu bắt buộc (Pre-Flight Checklist)

Trước khi báo cáo hoàn thành cho người dùng, **Agent bắt buộc kiểm tra các tiêu chí sau**:

- [ ] **Tiêu chí 1 (Báo cáo)**: `test_and_compare_all_misa_items.py` trả về `278/278 (100.0%)`.
- [ ] **Tiêu chí 2 (Tờ in)**: B01-DN mở lên có đúng 115 dòng, không có bất kỳ dấu gạch nối `-` hay `–` nào ở ô trống (`dashes_found == 0`).
- [ ] **Tiêu chí 3 (Master Data)**: `masterData` trong `misa_reports_full.json` có đủ 27 danh mục và `DICustomer` có đúng 33 khách hàng.
- [ ] **Tiêu chí 4 (Khách hàng Grid)**: Giao diện Khách hàng hiển thị đủ 3 thẻ KPI (Nợ quá hạn 0, Tổng nợ phải thu 3.442.737.402, Đã thanh toán 0, đồng hồ 15:10), dòng 1 được chọn màu hồng `#fdf2f8`, thanh `Đã chọn 1` xuất hiện, nút `Thu tiền` và `Lập CT bán hàng` hiển thị đúng.
- [ ] **Tiêu chí 5 (Logic Tương tác)**: `verify_misa_logic_parity.py` trả về `10/10 PASS (100.0%)`.
- [ ] **Tiêu chí 6 (Lọc Dữ liệu)**: `verify_misa_filter_parity.py` trả về `9/9 PASS (100.0%)`.
- [ ] **Tiêu chí 7 (Build & Deploy)**: Bản build mới nhất đã được build bằng `npm --prefix Client run build` và sao chép vào `Server_Publish/Client/`.
