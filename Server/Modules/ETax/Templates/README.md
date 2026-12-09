# Mẫu xuất FDI

Các file trong thư mục này được đóng gói cùng ứng dụng. Mỗi lần xuất, ứng dụng đọc lại mẫu từ `Templates` trong thư mục chạy, tạo workbook/HTML mới và chỉ điền dữ liệu; mẫu gốc không bị sửa.

- `Excel/SummarySold.xlsx` và `Excel/SummaryPurchase.xlsx`: mẫu danh sách hóa đơn. Hàng 7 chứa các biến `{{INDEX}}`, `{{MODEL_SYMBOL}}`, `{{SERIES}}`, `{{NUMBER}}`...; ô A4 chứa khoảng ngày.
- `Excel/DetailSold.xlsx` và `Excel/DetailPurchase.xlsx`: mẫu chi tiết. Hàng 3 chứa các biến cho từng trường như `{{ITEM_NAME}}`, `{{TAX_RATE}}`, `{{LOOKUP_URL}}`... Ứng dụng lặp hàng dữ liệu và giữ kiểu ô từ mẫu.
- `FdiInvoiceTemplate.html`: bố cục hóa đơn lấy từ app FDI, với các biến như `{{NBTEN}}`, `{{NMTEN}}`, `{{TGTTTBSO}}`, `{{SIGN_SUBJECT}}`, `{{RELATED_NOTE}}`, `{{ITEM_ROWS}}`, `{{TAX_ROWS}}`.
- `FdiInvoiceItemRow.html` và `FdiInvoiceTaxRow.html`: mẫu hàng hóa và hàng thuế được điền rồi chèn vào mẫu hóa đơn.

Có thể chỉnh màu, font, đường viền, kích thước cột và đổi thứ tự cột trong các file `.xlsx`; ứng dụng điền ô theo **tên biến**. Giữ nguyên vị trí hàng mẫu và mỗi tên biến xuất hiện đúng một lần. HTML/PDF dùng cùng dữ liệu hóa đơn; PDF được in từ HTML đã điền biến.
