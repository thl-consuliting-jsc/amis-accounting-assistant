# TÀI LIỆU TÓM TẮT TRƯỚC CUỘC HỌP (PRE-READ MEMO)
**DỰ ÁN: HỆ THỐNG TRỢ LÝ KẾ TOÁN TỰ ĐỘNG HÓA MISA AMIS**

* **Thời gian họp dự kiến:** 30 Phút
* **Người trình bày:** Trần Hùng (@Hungtndev)
* **Kính gửi:** Anh Thuận (Owner), Chị Ly Lưu, Chị Phương KTT và Ban Dự án

---

## I. MỤC TIÊU CUỘC HỌP
1. Báo cáo tiến độ và kết quả thực tế của công cụ tự động hóa nhập liệu kế toán MISA AMIS.
2. Làm rõ bản chất logic vận hành (đối soát ngân hàng, phân loại hóa đơn mua/bán/lãi vay, kiểm soát danh mục).
3. Đánh giá thẳng thắn các ưu nhược điểm, nút thắt kỹ thuật và các điểm cần Kế toán trưởng duyệt.
4. Thống nhất lộ trình phát triển giai đoạn tiếp theo (Tối ưu trải nghiệm $\rightarrow$ Ứng dụng AI/RPA tự động nạp MISA).

---

## II. TỔNG QUAN HIỆU QUẢ: TRƯỚC & SAU KHI CÓ CÔNG CỤ

| Tiêu chí | Trước khi có công cụ (Làm thủ công) | Hiện tại (Trợ lý Kế toán tự động) |
| :--- | :--- | :--- |
| **Thời gian xử lý dữ liệu** | **3 – 5 ngày làm việc** gõ tay từng chứng từ mỗi tháng | **5 – 10 giây** xử lý tự động toàn bộ dữ liệu cả tháng |
| **Đối soát số dư ngân hàng (TK 112)** | Hay bị lệch số dư cuối kỳ do bỏ sót phí bank, nhầm số tiền | **Khớp chính xác 100%**: Tự động cộng trừ `Đầu kỳ + Thu - Chi = Cuối kỳ` |
| **Xử lý Hóa đơn Bán ra & Lãi vay** | Dễ nhầm lẫn tài khoản, mất thời gian gõ từng dòng | Tự động tách biệt: <br>• Dịch vụ tư vấn: Xuất **File 6 chuẩn 44 cột MISA**, mã `TV`, TK `5118`<br>• Lãi vay: Đưa sang **Chứng từ NVK**, Nợ `1388` / Có `5153` |
| **Kiểm soát Khách hàng/NCC mới** | Tạo mã tự do trên AMIS gây trùng lặp, rác danh mục | **Cảnh báo đỏ chủ động**: Tự sinh mã gợi ý chuẩn, gom vào **File 7** riêng để KTT duyệt |
| **Khâu nạp dữ liệu lên MISA** | Kế toán mở từng giao diện gõ tay thủ công | Xuất trọn gói **9+ file Excel chuẩn mẫu 100%**, chỉ cần bấm *Nhập từ Excel* |

---

## III. GỢI Ý NỘI DUNG XEM TRƯỚC CHO TỪNG ANH/CHỊ

### 1. Dành cho Anh Thuận (Ban Giám Đốc):
> **Trọng tâm xem:** Mục II (Hiệu quả thực tế) và Mục V (Lộ trình phát triển tương lai).
* Đánh giá mức độ giải phóng sức lao động cho phòng kế toán.
* Định hướng đưa công nghệ AI và tự động hóa RPA vào vận hành để doanh nghiệp không còn phụ thuộc vào thao tác thủ công.

### 2. Dành cho Chị Ly Lưu:
> **Trọng tâm xem:** Mục IV (Bản chất 4 khối logic chính) và Mục VI (Các vấn đề cần thảo luận).
* Nắm nhanh luồng đi của dữ liệu: từ Sao kê + Bảng kê thuế $\rightarrow$ Bộ 9 file chuẩn MISA.
* Góp ý về tính tiện dụng trong quy trình phối hợp làm việc giữa phòng kế toán và ban dự án.

### 3. Dành cho Chị Phương (Kế toán trưởng):
> **Trọng tâm xem:** Bộ kết quả mẫu Tháng 10 (`4. UP PHAN MEM/THANG 10.2026`).
* Kiểm tra **File 0 (Ghi chú đối chiếu)**: Toàn bộ chênh lệch, lưu ý kiểm toán và cảnh báo đối tượng mới.
* Kiểm tra **File 6 (Bán hàng 44 cột)**: Đã cấu hình đúng doanh thu `5118` và mã hàng `TV`.
* Kiểm tra **File 7 (Danh mục đối tượng cần thêm)**: Danh sách khách hàng mới cần import danh mục trước.

---

## IV. TÓM TẮT BẢN CHẤT LOGIC CỦA HỆ THỐNG (CORE LOGIC)

Hệ thống vận hành theo **4 khối nghiệp vụ tự động**:
1. **Khối Ngân hàng (File 1, 2, 3):**
   * Tự động đọc sao kê MB Bank, VPBank; phân loại Thu tiền (`Nợ 1121`), Chi tiền (`Có 1121`).
   * Tự động khớp cặp 2 chiều cho các giao dịch chuyển tiền nội bộ giữa các tài khoản ngân hàng.
   * Tính năng bóc tách thanh toán nhiều đối tác (`SplitBySupp`) khi 1 ủy nhiệm chi thanh toán cho nhiều nhà cung cấp.
2. **Khối Mua vào & CCDC (File 4, 5):**
   * Nhận diện các chi phí vận hành thông thường đưa vào tài khoản chi phí (`64227...`).
   * Quét từ khóa thiết bị (máy tính, màn hình...) để đưa vào Công cụ dụng cụ (`TK 242`), sinh mã CCDC và tạm tính phân bổ 12 tháng sang `64223`.
3. **Khối Bán ra & Doanh thu tài chính (File 6, 6 NVK):**
   * *Bán dịch vụ tư vấn:* Xuất chứng từ bán hàng chuẩn 44 cột, mã hàng `TV`, Nợ `131` / Có `5118`, thuế Có `33311`.
   * *Hóa đơn lãi vay:* Chuyển sang Chứng từ Nghiệp vụ khác, Nợ `1388` / Có `5153`.
4. **Khối Kiểm soát Danh mục & Đối soát (File 0, File 7):**
   * So khớp trực tiếp với Master Data của MISA.
   * Nếu có khách hàng mới (chưa có trên AMIS): Bật cảnh báo đỏ rõ ràng trên File 0 và kết xuất sẵn File 7 để nạp danh mục trước, tuyệt đối không báo OK ngầm.

---

## V. CÁC NỘI DUNG TRỌNG TÂM CẦN XIN Ý KIẾN TRONG BUỔI HỌP
1. **Quy trình nạp dữ liệu chuẩn 2 bước:**
   * Thống nhất quy trình thao tác: *Bước 1: Nạp File 7 (Danh mục mới) $\rightarrow$ Bước 2: Nạp các file chứng từ*.
2. **Xử lý nội dung sao kê ngân hàng phi cấu trúc:**
   * Cơ chế để kế toán trưởng chốt nhanh các giao dịch khách chuyển tiền viết tắt, không ghi số hóa đơn.
3. **Định hướng giai đoạn tiếp theo:**
   * Kế hoạch xây dựng Bot tự động hóa (RPA) để tự đăng nhập AMIS và nạp file vào hệ thống mà kế toán không cần click tay.

---

## VI. LỘ TRÌNH PHÁT TRIỂN TIẾP THEO
* **Giai đoạn 1 (Tháng 12/2026):** Cài đặt HTTPS/SSL cho máy chủ web, tối ưu giao diện xem trước chứng từ, hợp nhất lõi engine.
* **Giai đoạn 2 (Quý 1/2027):** Ứng dụng AI mô hình ngôn ngữ lớn (LLM) để tự động đọc hiểu sao kê viết tắt phức tạp; xây dựng Bot RPA tự động đẩy file vào MISA.
* **Giai đoạn 3 (Quý 2/2027):** Nâng cấp thành nền tảng kế toán đa doanh nghiệp, cảnh báo rủi ro thuế và dự báo dòng tiền tự động.
