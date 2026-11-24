# BỘ SLIDE THUYẾT TRÌNH: TRỢ LÝ KẾ TOÁN AMIS
**Tự Động Hóa Nhập Liệu & Đối Soát Kế Toán Chuẩn MISA**
* **Thời lượng:** 30 Phút | **Người trình bày:** Trần Hùng (@Hungtndev) | **Ngày:** 24/11/2026

---

## SLIDE 1: TRANG TIÊU ĐỀ
* **Tiêu đề lớn:** HỆ THỐNG TRỢ LÝ KẾ TOÁN TỰ ĐỘNG HÓA MISA AMIS
* **Tiêu đề phụ:** Giải pháp rút ngắn 90% thời gian nhập liệu & Triệt tiêu sai sót số học sổ sách
* **Thông tin:**
  - Báo cáo viên: Trần Hùng (@Hungtndev)
  - Đơn vị: Ban Kỹ Thuật & Nghiệp Vụ Kế Toán
  - Thành phần tham dự: Anh Thuận (Owner), Chị Ly Lưu, Chị Phương (KTT)
* **Gợi ý lời nói:** *"Kính thưa Ban Giám đốc và các anh chị, hôm nay em xin báo cáo tổng quan về giải pháp Trợ lý Kế toán AMIS – công cụ giúp giải phóng phòng kế toán khỏi khối lượng công việc gõ tay thủ công khổng lồ mỗi tháng."*

---

## SLIDE 2: NỖI ĐAU THỰC TẾ (VÌ SAO CẦN DỰ ÁN?)
* **1. Tốn nhân lực & thời gian:** Mỗi tháng mất **3 – 5 ngày làm việc** chỉ để gõ tay hàng trăm dòng sao kê ngân hàng và hóa đơn dịch vụ.
* **2. Rủi ro sai sót danh mục:** Dễ tạo mã khách hàng, nhà cung cấp trùng lặp hoặc hạch toán nhầm tài khoản chi phí.
* **3. Lệch số dư ngân hàng (TK 112):** Thường xuyên bị lệch số dư cuối kỳ do bỏ sót các khoản phí ngân hàng nhỏ lẻ.
* **4. Phụ thuộc vào con người:** Quy trình kế toán phụ thuộc nặng nề vào trí nhớ và thao tác thủ công của từng nhân sự.
* **Gợi ý lời nói:** *"Trước đây, mỗi kỳ khóa sổ là một cuộc chạy đua áp lực. Nhập tay hàng trăm giao dịch không chỉ tốn 3-5 ngày công mà còn thường xuyên đối mặt với rủi ro lệch số dư ngân hàng và sai mã trên AMIS."*

---

## SLIDE 3: BỨC TRANH TỔNG QUAN (GIẢI PHÁP ĐÃ LÀM ĐƯỢC)
* **Định vị:** Cầu nối tự động hóa toàn diện từ Dữ liệu thô $\rightarrow$ MISA AMIS.
* **Đầu vào (Input):**
  - Sao kê ngân hàng điện tử (MB Bank, VPBank).
  - Bảng kê chi tiết hóa đơn mua vào / bán ra từ cơ quan thuế.
  - Sổ nhật ký chung cũ (để máy tự học quy tắc quen thuộc).
* **Đầu ra (Output):**
  - Gói **9+ tệp Excel chuẩn 100% định dạng MISA AMIS**.
  - File 0: Sổ tay kiểm soát & đối chiếu số dư toàn diện.
* **Gợi ý lời nói:** *"Hệ thống đóng vai trò như một bộ não xử lý trung gian: tiếp nhận sao kê và hóa đơn thô, tự động phân loại, kiểm toán và đóng gói thành các file chuẩn để nạp 1-click vào MISA."*

---

## SLIDE 4: BẢNG SO SÁNH TRƯỚC VÀ SAU (ROI & HIỆU QUẢ)
| Hạng mục | Làm thủ công trước đây | Trợ lý Kế toán tự động |
| :--- | :--- | :--- |
| **Thời gian xử lý** | **3 – 5 ngày** làm việc | **5 – 10 giây** xử lý toàn bộ tháng |
| **Số dư ngân hàng (112)** | Thường xuyên lệch cuối kỳ | **Khớp chính xác 100%** (Kiểm toán đầu kỳ + thu - chi) |
| **Phân loại Bán ra** | Gõ tay lẫn lộn các loại HĐ | Tự tách: File 6 (Bán tư vấn TK 5118) & NVK Lãi vay (1388/5153) |
| **Quản lý danh mục mới** | Tạo mã tự do, rác danh mục | **Cảnh báo đỏ chủ động**, gom riêng vào File 7 để KTT duyệt |
| **Nạp dữ liệu lên MISA** | Gõ tay từng màn hình | **Nhập từ Excel trọn gói 9 file** |
* **Gợi ý lời nói:** *"Điểm đột phá nhất là hiệu suất: từ 3-5 ngày xuống còn 10 giây, và tính toán số học chính xác tuyệt đối, không bao giờ có chuyện lệch 1 đồng số dư ngân hàng."*

---

## SLIDE 5: BẢN CHẤT LOGIC HỆ THỐNG (4 KHỐI NGHIỆP VỤ)
* **1. Khối Ngân hàng (File 1, 2, 3):**
  - Phân loại Thu (1121) / Chi (1121) / Khớp cặp chuyển tiền nội bộ 2 chiều giữa MB và VPBank.
  - Tự động tách dòng thanh toán nhiều nhà cung cấp (`SplitBySupp`).
* **2. Khối Mua vào & CCDC (File 4, 5):**
  - Nhận diện chi phí thông thường (`64227...`).
  - Tự động quét từ khóa thiết bị (máy tính, màn hình...) đưa vào CCDC (`TK 242`, phân bổ 12 tháng).
* **3. Khối Bán ra & Lãi vay (File 6, 6 NVK):**
  - Bán dịch vụ tư vấn: Xuất File 6 (44 cột MISA, mã `TV`, TK `5118`).
  - Hóa đơn lãi vay: Chuyển sang Chứng từ NVK (`Nợ 1388 / Có 5153`).
* **4. Khối Kiểm soát Danh mục (File 0, 7):**
  - So khớp live AMIS. Mã mới được cảnh báo đỏ và gom vào File 7, **tuyệt đối không báo OK ngầm**.
* **Gợi ý lời nói:** *"Logic hệ thống được chia thành 4 khối rạch ròi, trong đó đặc biệt lưu ý khâu phân tách hóa đơn bán ra và kiểm soát đối tượng mới theo đúng chuẩn của chị Phương KTT."*

---

## SLIDE 6: KẾT QUẢ THỰC TẾ (CASE STUDY THÁNG 10.2026)
* **Dữ liệu thực tế:** 
  - Toàn bộ giao dịch ngân hàng MB, VPBank tháng 10/2026.
  - Toàn bộ hóa đơn mua dịch vụ và hóa đơn bán ra (bao gồm HĐ lãi vay cho vay).
* **Kết quả đạt được:**
  - `0. Ghi_chu_doi_chieu`: Số dư 2 ngân hàng khớp 100%, ghi chú rõ ràng các khách hàng vay cá nhân mới.
  - `1 & 2. Thu - Chi tiền gửi`: Đầy đủ ủy nhiệm chi và phiếu thu.
  - `6. Ban_hang & Chung_tu_NVK_lai_vay`: Phân tách hoàn hảo 4 hóa đơn tháng 10.
  - `7. Danh_muc_doi_tuong_can_them`: Sẵn sàng danh sách khách hàng mới để import trước.
* **Gợi ý lời nói:** *"Toàn bộ gói dữ liệu tháng 10 đã được đóng gói hoàn tất tại thư mục UP PHẦN MỀM và sẵn sàng nạp trực tiếp lên hệ thống MISA AMIS."*

---

## SLIDE 7: THẲNG THẮN NHÌN NHẬN: KHÓ KHĂN & TỒN ĐỌNG
* **1. Phụ thuộc quy trình bán tự động:** MISA AMIS chưa mở Open API trực tiếp 2 chiều nên vẫn cần kế toán tải file Excel và bấm nạp trên phần mềm.
* **2. Dữ liệu sao kê ngân hàng phi cấu trúc:** Người chuyển tiền viết tắt, sai tên hoặc không ghi số HĐ $\rightarrow$ Máy phải đưa vào diện *"Cần xem xét"* ở File 0 để KTT duyệt tay.
* **3. Thứ tự nạp danh mục bắt buộc:** Kế toán phải nạp File 7 (Danh mục) trước rồi mới nạp file chứng từ để tránh lỗi thiếu mã trên MISA.
* **4. Cảnh báo bảo mật trình duyệt:** Máy chủ web nội bộ chưa có HTTPS/SSL nên Chrome hiện cảnh báo tệp không an toàn khi tải file zip.
* **Gợi ý lời nói:** *"Chúng em nhìn nhận khách quan 4 điểm nghẽn hiện tại để cùng các anh chị tìm ra phương án tối ưu nhất trong các giai đoạn tiếp theo."*

---

## SLIDE 8: LỘ TRÌNH PHÁT TRIỂN 3 GIAI ĐOẠN
* **Giai đoạn 1 (Tháng 12/2026) – Ổn định & Trải nghiệm:**
  - Cài đặt chứng chỉ HTTPS/SSL cho máy chủ web.
  - Bổ sung giao diện xem trước và sửa nhanh chứng từ trực tiếp trên web.
  - Hợp nhất lõi Engine giữa Desktop và Web API.
* **Giai đoạn 2 (Q1/2027) – Trí tuệ nhân tạo & RPA:**
  - Ứng dụng AI (LLM) để giải mã các nội dung sao kê viết tắt phức tạp.
  - Xây dựng **Bot RPA** tự động đăng nhập AMIS và tự nạp file, không cần click tay.
  - Tích hợp OCR quét hóa đơn giấy/PDF.
* **Giai đoạn 3 (Q2/2027) – Nền tảng Đa doanh nghiệp:**
  - Hỗ trợ xử lý song song hàng chục công ty cho dịch vụ kế toán chuyên nghiệp.
  - Cảnh báo sớm rủi ro thuế và dự báo dòng tiền thông minh.
* **Gợi ý lời nói:** *"Mục tiêu cuối cùng của dự án là tiến tới Giai đoạn 2: Bot RPA tự nạp dữ liệu vào MISA, kế toán chỉ việc bấm 1 nút và kiểm tra kết quả."*

---

## SLIDE 9: CÁC NỘI DUNG XIN Ý KIẾN CHỈ ĐẠO
* **1. Thống nhất quy trình nạp 2 bước chuẩn:**
  - *Bước 1: Nạp File 7 (Danh mục mới) $\rightarrow$ Bước 2: Nạp các file chứng từ.*
* **2. Cơ chế chốt nhanh sao kê viết tắt:**
  - Thống nhất nguyên tắc để KTT duyệt nhanh các dòng nội dung mơ hồ trên File 0.
* **3. Nguồn lực cho Giai đoạn 2 (AI & Bot RPA):**
  - Xin ý kiến Anh Thuận và Chị Ly về định hướng phát triển Bot RPA tự động đẩy dữ liệu trực tiếp vào MISA.
* **Gợi ý lời nói:** *"Đây là 3 nội dung trọng tâm em rất mong nhận được ý kiến chỉ đạo từ anh Thuận, chị Ly và chị Phương trong buổi họp hôm nay."*

---

## SLIDE 10: TỔNG KẾT & HỎI ĐÁP (Q&A)
* **Thông điệp cốt lõi:**
  - Tiết kiệm 90% thời gian – Triệt tiêu sai sót – Chuẩn 100% MISA AMIS.
* **Trân trọng cảm ơn Ban Giám Đốc và các Anh/Chị!**
* **Mời các Anh/Chị đặt câu hỏi & Thảo luận.**
