# RÀ SOÁT LOGIC TRA CỨU HÓA ĐƠN ĐIỆN TỬ (FDI vs AMIS C#) & KIẾN TRÚC APP C# ĐỘC LẬP

## 1. Kết quả rà soát đối chiếu logic FDI Accounting & Tax Pro v3.3.27

Khi rà soát trực tiếp lược đồ dữ liệu `schema.prisma` của FDI, `TONG_HOP_API_TRPC_FDI.md` và mã nguồn `Server/Services/Invoicing/*` hiện tại trong `AmisAssistant`, phát hiện **5 điểm lệch / lỗi logic quan trọng** ở bản `AmisAssistant` cũ:

1. **Lỗi lấy chi tiết dòng hàng & XML cho hóa đơn Bán ra (`OUT`) trong `GdtPortalClientService.cs`:**
   - Trong `TryFetchLineDetailsAsync` và `TryDownloadXmlAsync`, code cũ lấy `nbmst` cho hóa đơn `OUT` từ `dto.GdtInvoiceId.Split('_')[0]` hoặc rơi về `dto.BuyerTaxCode`.
   - Nhưng API cổng Tổng cục Thuế (`query/invoices/sold`) trả `id` là UUID, khiến tham số `nbmst` gửi lên `/detail` và `/export-xml` bị sai $\rightarrow$ không lấy được dòng hàng `hdhhdvu` và file XML cho hóa đơn bán ra.
   - **Khắc phục ở App C# mới:** Lưu raw đầy đủ 2 phía `Nb*` (bên bán) và `Nm*` (bên mua) giống hệt bảng `Invoice` của FDI; luôn truyền `inv.Nbmst` (MST người bán) khi gọi `/detail` và `/export-xml` cho cả `SOLD` và `PURCHASE`, đồng thời fallback giữa `sco-query` và `query`.

2. **Ghép dính `Ký hiệu mẫu số` (`khmshdon`) + `Ký hiệu hóa đơn` (`khhdon`) & lệch chuẩn số hóa đơn (`shdon`):**
   - Code cũ gộp `InvoiceSymbol = $"{khmshdon}{khhdon}"` (vd `1C26TND`) và so khớp chính xác chuỗi `InvoiceNo` (nên `"0000089"` từ XML và `"89"` từ Cổng TCT có thể bị tách thành 2 bản ghi trùng).
   - **Khắc phục ở App C# mới:** Tách riêng `Khmshdon` (`"1"`) và `Khhdon` (`"C26TND"`), đồng thời chuẩn hóa bỏ số `0` ở đầu (`NormalizeInvoiceNumber`) khi kiểm tra trùng và liên kết hóa đơn gốc (`tthai` 2/3/4/5/6).

3. **Chưa đủ bộ lọc & cột dữ liệu chuẩn FDI:**
   - Bản cũ thiếu bộ lọc 9 trường của FDI (`MST người mua/bán`, `CCCD người mua`, `Trạng thái tthai`, `Từ ngày – Đến ngày`, `Kết quả kiểm tra ttxly`, `Ký hiệu mẫu số`, `Số hóa đơn`, `Ký hiệu hóa đơn`, `Hóa đơn ủy nhiệm`) và các cột raw 2 bên (`Xem thông tin`, `CCCD`, `Tải hóa đơn gốc`, `Không đủ điều kiện khấu trừ`, `Từ chối kê khai`).
   - **Khắc phục ở App C# mới:** Dựng lại đầy đủ toàn bộ bộ lọc, 2 sub-tab (`Tổng quát` & `Chi tiết hoá đơn`), phân trang và nút `Tải hàng loạt hóa đơn gốc` (`.zip` gồm `.xml` + `.html`).

4. **Chặn WAF HTTP 403 trên VPS (`103.107.183.86`) khi đăng nhập Cổng TCT:**
   - App C# độc lập chạy **trực tiếp trên máy Windows của người dùng** (IP thật, không đi qua IP datacenter VPS) + hỗ trợ đăng nhập CAPTCHA 1 lần hoặc mở trình duyệt thật `https://hoadondientu.gdt.gov.vn` để dán JWT Token phiên, lưu theo từng công ty.

5. **Thiếu gói xuất Excel tổng hợp + kèm thư mục HTML / XML / PDF & Tab Lịch đồng bộ / Kiểm tra NCC đầy đủ:**
   - App C# mới bổ sung:
     - Modal `Xuất file excel` giống FDI (chọn loại HĐ, khoảng ngày, checkbox `HTML` / `XML` / `PDF`, chuyển HTML $\rightarrow$ PDF qua Edge/Chrome headless cục bộ).
     - Tab `Kiểm tra nhà cung cấp` đủ 3 thao tác (`Đồng bộ NCC từ HĐ mua vào`, `Đồng bộ thông tin NCC`, `Xuất file trạng thái NCC` Excel).
     - Tab `Lịch đồng bộ hóa đơn` và nút cầu nối `Đẩy sang HUNG_DB2 (Amis)` khi cần đồng bộ sang hệ thống chính.

---

## 2. Cấu trúc App C# Độc Lập (`FdiEInvoiceStandalone`)

- `FdiEInvoiceStandalone.csproj` — .NET 10 Web App (`ClosedXML`, `Dapper`, `Microsoft.Data.SqlClient`).
- `Models/EInvoiceModels.cs` — Bộ DTO/Model bám sát `Invoice`, `HdHhdVu`, `NhaCungCap`, `SyncHistory` của FDI.
- `Services/LocalStoreService.cs` — Lưu trữ JSON cục bộ an toàn (`Data/einvoice_store.json`), chống trùng hóa đơn và tự động liên kết nhóm Thay thế/Điều chỉnh.
- `Services/GdtPortalService.cs` — Kết nối cổng TCT (`query` + `sco-query`, chia chunk 30 ngày, phân trang `state`, tải chi tiết & XML).
- `Services/XmlAndRenderService.cs` — Đọc XML/ZIP NĐ123, render bản thể hiện HTML và xuất PDF qua Edge/Chrome headless.
- `Services/SupplierCheckService.cs` — Kiểm tra trạng thái hoạt động MST nhà cung cấp (VietQR + MaSoThue).
- `Services/ExcelExportService.cs` — Xuất Excel 4 sheet (`Tổng quát/Chi tiết bán ra & mua vào`), gói file `HTML/XML/PDF`, và Excel trạng thái NCC.
- `Services/AmisSqlSyncService.cs` — Đẩy dữ liệu đã kiểm chứng sang SQL Server `HUNG_DB2` của `AmisAssistant`.
- `wwwroot/index.html` — Giao diện Web chạy tại `http://localhost:5150`.
- `CHAY_APP_HOA_DON_FDI.bat` — File chạy nhanh 1 click trên Windows.
