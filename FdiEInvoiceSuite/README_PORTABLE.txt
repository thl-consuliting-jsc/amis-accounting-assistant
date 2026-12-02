FDI E-Invoice Pro - bản Windows x64 chạy độc lập

1. Giải nén toàn bộ tệp ZIP vào một thư mục bạn có quyền ghi, ví dụ Documents\FDI-EInvoice-Pro.
2. Chạy FdiEInvoiceWpf.exe. Không cần cài .NET hoặc PostgreSQL để dùng chế độ lưu cục bộ.
3. Bấm "Thêm Cty" để nhập mã số thuế và tên doanh nghiệp của bạn.
4. Bấm "Đồng bộ dữ liệu GDT", đăng nhập Cổng HĐĐT hoặc nhập token của chính bạn, chọn kỳ và bấm "Bắt đầu đồng bộ".
5. Nếu dùng PostgreSQL, mở "Cấu hình DB" và nhập thông tin kết nối của bạn.

Gói phát hành không chứa hóa đơn, XML, token, mật khẩu, danh sách công ty hay cấu hình của máy đóng gói.
Dữ liệu mới được ứng dụng lưu trong thư mục Data cạnh tệp EXE; mật khẩu Cổng HĐĐT được Windows bảo vệ trong tài khoản người dùng hiện tại.
Để sao lưu, hãy đóng ứng dụng rồi sao chép thư mục Data và XmlStorage do ứng dụng tạo ra.

Đồng bộ và tải XML cần Internet. Ứng dụng thử OCR Python trên máy trước; nếu máy chưa có Python hoặc thiếu thư viện OCR, ứng dụng dùng dịch vụ OCR trực tuyến đã cấu hình. Nếu dịch vụ không dùng được, bạn có thể nhập captcha đăng nhập bằng tay.
