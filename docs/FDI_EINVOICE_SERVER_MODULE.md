# Module FDI hóa đơn điện tử

Module mới nằm trong `Server/Modules/FdiEInvoice`, dùng route `/api/fdi-einvoice`.
Các API `/api/accounting/.../einvoices`, repository SQL Server và giao diện hóa đơn cũ vẫn hoạt động riêng.
Màn hình mới mở từ **Trung tâm FDI → Mở nghiệp vụ FDI từ WPF**.

## Cấu hình kho dữ liệu

Mặc định module dùng PostgreSQL và cần biến môi trường
`ConnectionStrings__FdiEInvoicePostgres` chứa connection string của kho FDI WPF
(cơ sở dữ liệu đã được WPF tạo schema). Không ghi mật khẩu vào mã nguồn hay `appsettings.json`.

Để đối chiếu với một PostgreSQL nguồn khác, đặt thêm
`ConnectionStrings__FdiEInvoiceReferencePostgres`. Nút **Đối chiếu FDI** sẽ so
hóa đơn và dòng hàng của hai kho theo MST công ty.

Để thử nghiệm không cần PostgreSQL, đặt `FdiEInvoice__StorageMode=LOCAL`.
Kho JSON được tạo trong `FdiEInvoiceData/fdi_local_db.json` cạnh bản chạy Server.
Có thể chỉ định `FdiEInvoice__LocalJsonPath` để dùng tệp khác. Chế độ này không
phù hợp cho nhiều tiến trình Server cùng ghi một tệp.

Các mẫu Excel/HTML FDI được đóng gói vào `FdiEInvoiceTemplates` của bản chạy
Server. XML đồng bộ mới nằm trong `FdiEInvoiceData/XmlStorage`. Đường dẫn XML
cũ trong bản ghi WPF vẫn được đọc nếu Server truy cập được đường dẫn đó.

## Chức năng đã nối

- Công ty FDI; tra cứu hóa đơn bán ra/mua vào theo các bộ lọc WPF; chi tiết dòng hàng; cờ kê khai.
- Nhập XML/ZIP; đăng nhập CAPTCHA thủ công và đồng bộ GDT; lịch sử đồng bộ.
- Trích xuất, kiểm tra MST và xuất trạng thái nhà cung cấp.
- Xem trước hai mẫu HTML, tải XML/PDF; xuất bộ hồ sơ FDI thành ZIP gồm Excel,
  HTML/XML/PDF tùy chọn và `ket-qua.json` ghi các cảnh báo.
- Đối chiếu hóa đơn với PostgreSQL tham chiếu.

## Kiểm tra trước khi dùng với dữ liệu thật

1. Sao lưu PostgreSQL FDI và đặt connection string qua biến môi trường của tiến trình Server.
2. Mở Trung tâm FDI, chọn công ty trong danh sách FDI riêng; nhập MST và tên rồi bấm
   **Lưu công ty FDI** nếu kho chưa có công ty đó.
3. Tra cứu cùng một MST/kỳ trên WPF và web; so số hóa đơn, tổng tiền, cờ kê khai
   và số dòng. Chạy **Đối chiếu FDI** nếu có kho tham chiếu riêng.
4. Xuất cùng một kỳ trên WPF và web; đối chiếu số file và các cảnh báo trong
   `ket-qua.json` trước khi sử dụng ZIP.

Đồng bộ GDT chạy trong tác vụ nền và web theo dõi trạng thái qua API. Trạng thái
tác vụ đang lưu trong bộ nhớ Server; sau khi khởi động lại cần xem lịch sử đồng bộ
để kiểm tra kết quả của các tác vụ đã chạy. CAPTCHA tự nhận diện bằng mô hình Python và bộ công cụ gán nhãn
trong WPF chưa được chuyển lên web; người dùng nhập CAPTCHA thủ công. Việc kiểm
tra với PostgreSQL và cổng GDT thật cần thực hiện trên môi trường có quyền truy cập
tương ứng. API Server hiện chưa có xác thực/phân quyền theo công ty; cần bổ sung
trước khi công khai module qua Internet.
