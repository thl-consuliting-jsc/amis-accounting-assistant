# TÀI LIỆU TỔNG QUAN DỰ ÁN TRỢ LÝ KẾ TOÁN MISA AMIS

Kính gửi:
- Anh Thuận (Ban Giám Đốc)
- Chị Phương (Kế toán trưởng)
- Chị Ly Lưu và Ban Dự án

Người lập: Trần Hùng (Phụ trách phát triển giải pháp)

---

## 1. MỤC ĐÍCH DỰ ÁN

Dự án được xây dựng nhằm tự động hóa toàn diện quy trình xử lý dữ liệu kế toán đầu vào (sao kê ngân hàng, bảng kê hóa đơn mua vào - bán ra) và chuẩn hóa dữ liệu thành các tệp nhập liệu đạt chuẩn 100% theo quy định của phần mềm MISA AMIS.

Mục tiêu chính:
- Triệt tiêu thao tác gõ tay thủ công từng chứng từ hàng tháng.
- Khớp chính xác 100% số dư ngân hàng và đối soát dòng tiền đa tài khoản.
- Chuẩn hóa danh mục khách hàng, nhà cung cấp, ngăn ngừa phát sinh mã rác.

---

## 2. KẾT QUẢ VẬN HÀNH THỰC TẾ

| Tiêu chí | Quy trình thủ công trước đây | Hệ thống tự động hiện tại |
| :--- | :--- | :--- |
| Thời gian xử lý dữ liệu | 3 đến 5 ngày làm việc mỗi tháng | 5 đến 10 giây cho toàn bộ dữ liệu tháng |
| Đối soát số dư ngân hàng (TK 112) | Dễ phát sinh sai lệch cuối kỳ do sót phí hoặc nhầm số tiền | Khớp chính xác 100% theo công thức: Đầu kỳ + Thu - Chi = Cuối kỳ |
| Xử lý hóa đơn bán ra và lãi vay | Dễ hạch toán nhầm tài khoản, mất công tạo mẫu nhập liệu | Tự động phân luồng: Dịch vụ tư vấn vào TK 5118 (mã TV); Hóa đơn lãi vay vào TK 5153 (chứng từ NVK) |
| Kiểm soát đối tượng mới (Khách hàng/NCC) | Tạo mã tự do trên phần mềm gây trùng lặp và rác danh mục | Tự động đối chiếu Master Data; phát hiện mã mới sẽ cảnh báo và tách riêng tệp nạp trước |
| Nạp dữ liệu lên phần mềm MISA | Mở từng phân hệ và nhập liệu thủ công từng chứng từ | Kết xuất trọn bộ 9 tệp Excel chuẩn mẫu; kế toán chỉ thực hiện thao tác nhập tệp |

---

## 3. CẤU TRÚC 4 KHỐI NGHIỆP VỤ CỐT LÕI

Hệ thống vận hành dựa trên 4 khối xử lý dữ liệu khép kín:

### 3.1. Khối Ngân hàng (Tệp 1, Tệp 2, Tệp 3 - TK 1121)
- Xử lý tự động sao kê tài khoản MB Bank và VPBank.
- Phân loại giao dịch Thu tiền (Nợ 1121) và Chi tiền (Có 1121).
- Tự động khớp cặp hai chiều đối với các giao dịch chuyển tiền nội bộ giữa các tài khoản của doanh nghiệp.
- Tự động bóc tách dòng chi tiết (tính năng SplitBySupp) khi một ủy nhiệm chi thanh toán cho nhiều nhà cung cấp.

### 3.2. Khối Mua vào và Công cụ dụng cụ (Tệp 4, Tệp 5 - TK 242, TK 642)
- Tự động phân loại chi phí vận hành thông thường vào tài khoản quản lý (TK 64227...).
- Quét từ khóa thiết bị (máy tính, màn hình, thiết bị văn phòng) để chuyển vào Công cụ dụng cụ (TK 242), tự sinh mã quản lý và thiết lập bảng tạm tính phân bổ 12 tháng sang TK 64223.

### 3.3. Khối Bán ra và Doanh thu tài chính (Tệp 6, Tệp 6 NVK)
- Hóa đơn dịch vụ tư vấn: Kết xuất chứng từ bán hàng theo đúng định dạng chuẩn 44 cột của MISA, mã hàng TV, hạch toán Nợ 131 / Có 5118, thuế Có 33311.
- Hóa đơn lãi vay: Tách riêng và chuyển sang Chứng từ Nghiệp vụ khác, hạch toán Nợ 1388 / Có 5153, không làm ảnh hưởng đến doanh thu bán hàng.

### 3.4. Khối Kiểm soát Danh mục và Đối soát (Tệp 0, Tệp 7)
- So khớp trực tiếp toàn bộ mã số thuế và tên đối tác với danh mục Master Data hiện hành trên MISA.
- Khi phát hiện khách hàng hoặc nhà cung cấp mới, hệ thống kích hoạt cảnh báo trên Tệp 0 và tự động tổng hợp vào Tệp 7 để nạp danh mục trước, tuyệt đối không cho phép ghi nhận ngầm khi chưa có mã.

---

## 4. QUY TRÌNH THAO TÁC CHUẨN 2 BƯỚC

Để đảm bảo tính toàn vẹn của cơ sở dữ liệu trên MISA AMIS, quy trình thao tác bắt buộc thực hiện theo 2 bước:

- Bước 1: Nạp Tệp 7 (Danh mục đối tượng mới). Kế toán kiểm tra cảnh báo tại Tệp 0, sau đó nhập Tệp 7 vào phân hệ Danh mục Đối tượng trên AMIS để hệ thống nhận diện đầy đủ các mã mới phát sinh.
- Bước 2: Nạp các tệp chứng từ nghiệp vụ (Tệp 1 đến Tệp 6). Sau khi danh mục đã hoàn tất, tiến hành nhập lần lượt các tệp Thu tiền, Chi tiền, Mua dịch vụ/CCDC và Bán hàng 44 cột. Tỷ lệ nhập liệu thành công đạt 100%.

Trọn bộ kết quả đầu ra bao gồm 9 tệp:
1. Tệp 0: Biên bản kiểm toán, đối soát số dư ngân hàng và ghi chú chênh lệch.
2. Tệp 1: Chứng từ Thu tiền gửi ngân hàng.
3. Tệp 2: Chứng từ Chi tiền gửi ngân hàng.
4. Tệp 3: Chứng từ Chuyển tiền nội bộ giữa các tài khoản ngân hàng.
5. Tệp 4: Chứng từ Mua hàng dịch vụ (chi phí quản lý).
6. Tệp 5: Chứng từ Công cụ dụng cụ và bảng tạm tính phân bổ.
7. Tệp 6: Chứng từ Bán hàng chuẩn 44 cột MISA (mã TV, TK 5118).
8. Tệp 6 NVK: Chứng từ Nghiệp vụ khác cho hóa đơn lãi vay (TK 5153).
9. Tệp 7: Danh mục khách hàng, nhà cung cấp mới đề xuất nhập trước.

---

## 5. NỘI DUNG CHUẨN BỊ CHO CUỘC HỌP 30 PHÚT

Nhằm đảm bảo cuộc họp diễn ra hiệu quả, xin kính gửi gợi ý nội dung xem trước cho từng bên:

- Ban Giám Đốc (Anh Thuận): Xem xét bảng đối chiếu hiệu quả thực tế và định hướng phát triển công nghệ AI, RPA trong giai đoạn tiếp theo.
- Ban Dự án (Chị Ly Lưu): Nắm bắt chu trình xử lý dữ liệu và đánh giá quy chế phối hợp giữa kế toán và ban dự án.
- Kế toán trưởng (Chị Phương): Kiểm tra trực tiếp bộ dữ liệu mẫu Tháng 10.2026 tại thư mục "4. UP PHAN MEM/THANG 10.2026", tập trung vào Tệp 0 (đối soát số dư), Tệp 6 (chuẩn 44 cột) và Tệp 7 (danh mục mới).

3 vấn đề trọng tâm cần xin ý kiến thống nhất trong cuộc họp:
1. Thống nhất áp dụng quy trình nạp dữ liệu chuẩn 2 bước cho bộ phận kế toán.
2. Quy định cơ chế phối hợp để Kế toán trưởng duyệt nhanh các giao dịch ngân hàng có nội dung viết tắt hoặc thiếu số hóa đơn.
3. Phê duyệt chủ trương nghiên cứu phát triển Bot RPA tự động đăng nhập và nạp dữ liệu lên phần mềm MISA.

---

## 6. LỘ TRÌNH TRIỂN KHAI TIẾP THEO

- Giai đoạn 1 (Tháng 12/2026): Cài đặt chứng chỉ bảo mật HTTPS/SSL, hoàn thiện giao diện Web xem trước chứng từ, tối ưu hóa lõi xử lý dữ liệu.
- Giai đoạn 2 (Quý 1/2027): Tích hợp mô hình ngôn ngữ lớn (AI LLM) để tự động đọc hiểu các nội dung chuyển tiền viết tắt; xây dựng Bot RPA tự động nạp dữ liệu lên MISA.
- Giai đoạn 3 (Quý 2/2027): Mở rộng hệ thống phục vụ mô hình đa doanh nghiệp, bổ sung tính năng cảnh báo rủi ro thuế và dự báo dòng tiền.
