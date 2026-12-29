using AmisAssistant.Server.BuildingBlocks.Excel;
using System.Globalization;
using ClosedXML.Excel;

namespace AmisAssistant.Server.Modules.AccountingFlow.Application;

// Column names and order follow the AMIS import templates used by the desktop engine (Server/Engine/Engine.cs).
// "Mã công trình" is always appended last, so the template columns keep their original letters.
public sealed partial class Step6ExportService
{
    private const string Project = "Mã công trình";

    private static readonly string[] ReceiptHeaders =
    [
        "Ngày hạch toán (*)", "Ngày chứng từ (*)", "Số chứng từ (*)", "Mã đối tượng", "Tên đối tượng", "Nộp vào TK",
        "Mở tại ngân hàng", "Lý do thu", "Diễn giải lý do thu", "Loại tiền", "Tỷ giá", "Diễn giải (hạch toán)",
        "TK Nợ (*)", "TK Có (*)", "Số tiền", "Quy đổi", "Mã đối tượng (hạch toán)", "Mã bút toán NH (tham chiếu)",
        "Ghi chú", Project
    ];

    private static readonly string[] PaymentHeaders =
    [
        "Phương thức thanh toán", "Ngày hạch toán (*)", "Ngày chứng từ (*)", "Số chứng từ (*)", "Lý do chi",
        "Là UNC chuyển tiền theo lô", "Nội dung thanh toán", "Số tài khoản chi", "Tên ngân hàng chi", "Mã đối tượng",
        "Tên đối tượng", "Số tài khoản nhận", "Tên ngân hàng nhận", "Loại tiền", "Tỷ giá", "Diễn giải (hạch toán)",
        "TK Nợ (*)", "TK Có (*)", "Số tiền", "Số tiền quy đổi", "Mã đối tượng (hạch toán)",
        "Mã bút toán NH (tham chiếu)", "Ghi chú", Project
    ];

    private static readonly string[] TransferHeaders =
    [
        "Ngày", "Số tiền", "Chiều", "Nội dung bên chuyển", "Nội dung bên nhận", "Bút toán bên chuyển",
        "Bút toán bên nhận", "Diễn giải đề xuất", "TK Nợ", "TK Có", Project
    ];

    private static readonly string[] PurchaseHeaders =
    [
        "Phương thức thanh toán", "Nhận kèm hóa đơn", "Là CP mua hàng", "Ngày hạch toán (*)", "Ngày chứng từ (*)",
        "Số chứng từ (*)", "Số tài khoản chi", "Tên ngân hàng chi", "Nhà cung cấp", "Tên nhà cung cấp", "Địa chỉ",
        "Diễn giải/Lý do chi/Nội dung thanh toán", "Loại tiền", "Tỷ giá", "Mã dịch vụ (*)", "Tên dịch vụ",
        "Là dòng ghi chú", "TK kho/TK chi phí (*)", "TK công nợ/TK tiền (*)", "Mã đối tượng", "ĐVT", "Số lượng",
        "Đơn giá", "Thành tiền", "Thành tiền quy đổi", "Tỷ lệ CK (%)", "Tiền chiết khấu", "Tiền chiết khấu quy đổi",
        "% thuế GTGT", "% thuế suất KHAC", "Tiền thuế GTGT", "Tiền thuế GTGT quy đổi", "TK thuế GTGT", "Ngày hóa đơn",
        "Số hóa đơn", "Mẫu số HĐ", "Ký hiệu HĐ", "Nhóm HHDV mua vào", "Mã NCC", "Tên NCC", "Mã số thuế NCC",
        "Địa chỉ NCC", "Ghi chú", Project
    ];

    private static readonly string[] ToolHeaders =
    [
        "Mã CCDC (*)", "Tên CCDC (*)", "Số CT ghi tăng (*)", "Ngày ghi tăng (*)", "Lý do ghi tăng", "Đơn vị tính",
        "Số lượng", "Đơn giá", "Thành tiền", "Tổng Số kỳ PB (tháng) (*)", "Số tiền phân bổ hàng kỳ", "TK chờ phân bổ",
        "Mã loại công cụ dụng cụ", "Nhóm công cụ dụng cụ", "Mã đơn vị (*)", "Số lượng đơn vị sử dụng",
        "Đối tượng phân bổ", "Tỷ lệ phân bổ (%)", "TK chi phí", "Mã khoản mục chi phí", "Mã thống kê", "Ghi chú", Project
    ];

    private static readonly string[] SaleHeaders =
    [
        "Phương thức thanh toán", "Kiêm phiếu xuất kho", "Lập kèm hóa đơn", "Đã lập hóa đơn", "Ngày hạch toán (*)",
        "Ngày chứng từ (*)", "Số chứng từ (*)", "Số phiếu xuất", "Mẫu số HĐ", "Ký hiệu HĐ", "Số hóa đơn", "Ngày hóa đơn",
        "Khách hàng", "Địa chỉ", "Mã số thuế", "Nộp vào TK", "Diễn giải/Lý do nộp", "Lý do xuất", "Loại tiền", "Tỷ giá",
        "Mã hàng (*)", "Tên hàng", "Hàng khuyến mại", "Chiết khấu thương mại", "TK Tiền/Chi phí/Nợ (*)",
        "TK Doanh thu/Có (*)", "ĐVT", "Số lượng", "Đơn giá", "Thành tiền", "Thành tiền quy đổi", "Tỷ lệ CK (%)",
        "Tiền chiết khấu", "Tiền chiết khấu quy đổi", "TK chiết khấu", "% thuế GTGT", "Tiền thuế GTGT",
        "Tiền thuế GTGT quy đổi", "TK thuế GTGT", "Mã kho", "TK giá vốn", "TK Kho", "Đơn giá vốn", "Tiền vốn",
        "Ghi chú", Project
    ];

    private static readonly string[] JournalHeaders =
    [
        "Ngày hạch toán (*)", "Ngày chứng từ (*)", "Số chứng từ (*)", "Diễn giải", "Loại tiền", "Diễn giải (Hạch toán)",
        "TK Nợ (*)", "TK Có (*)", "Mã đối tượng Nợ", "Mã đối tượng Có", "Số tiền", "Ghi chú", Project
    ];

    private sealed class AmisSheet : IDisposable
    {
        private readonly XLWorkbook book = new();
        private readonly IXLWorksheet sheet;
        private readonly int header;
        private readonly string[] fields;
        private int row;

        /// <summary>Header row 8 or 3 is what the accountant selects in the AMIS import screen.</summary>
        public AmisSheet(string name, string title, int headerRow, string[] headers, params (string Field, string Text)[] groups)
        {
            fields = headers;
            sheet = book.AddWorksheet(name);
            if (headerRow > 1)
            {
                sheet.Cell(1, 1).Value = title;
                sheet.Cell(1, 1).Style.Font.Bold = true;
            }
            if (headerRow == 8)
            {
                sheet.Cell(2, 1).Value = "Hướng dẫn:";
                sheet.Cell(3, 1).Value = "- Điền dữ liệu vào các cột tương ứng trên file này";
                sheet.Cell(4, 1).Value = "- Các cột có dấu (*) là những cột bắt buộc";
                sheet.Cell(5, 1).Value = "- Nếu muốn nhập nhiều thông tin hơn người dùng có thể tải mẫu đầy đủ/hoặc tự thêm cột trên mẫu cơ bản";
                sheet.Cell(6, 1).Value = "- Dữ liệu lập tự động, kiểm tra cột Ghi chú trước khi nhập";
            }
            foreach (var (field, text) in groups)
                sheet.Cell(headerRow - 1, Array.IndexOf(headers, field) + 1).Value = text;
            WriteHeaderRow(sheet, headerRow, headers, "#E2E8F0");
            sheet.SheetView.FreezeRows(headerRow);
            row = header = headerRow;
        }

        public void Add(params (string Field, XLCellValue Value)[] cells)
        {
            row++;
            foreach (var (field, value) in cells)
            {
                var col = Array.IndexOf(fields, field) + 1;
                if (col == 0) throw new InvalidOperationException($"Không có cột {field} trong mẫu AMIS.");
                sheet.Cell(row, col).Value = value;
            }
        }

        public byte[] Bytes()
        {
            for (int c = 0; c < fields.Length; c++)
                if (fields[c] is "Số tiền" or "Đơn giá" or "Thành tiền" or "Tiền thuế GTGT" or "Số tiền phân bổ hàng kỳ")
                    sheet.Range(header + 1, c + 1, Math.Max(header + 1, row), c + 1).Style.NumberFormat.Format = "#,##0";
            ExcelFit.Fit(sheet, header);
            using var stream = new MemoryStream();
            book.SaveAs(stream);
            return stream.ToArray();
        }

        public void Dispose() => book.Dispose();
    }

    // AMIS limits: 500 characters for descriptions.
    private static string Cut(string text, int max = 500) => text.Length <= max ? text : text[..max].TrimEnd();

    private static string AmisDate(string text) =>
        TryParseEntryDate(text, out var d) ? d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : text;

    private static string Account(string code) =>
        MasterDataV2.Application.AmisMasterExcelParser.SanitizeRuleAccountCode(code, code);

    private static string Notes(params string?[] notes) =>
        string.Join("; ", notes.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!.Trim()).Distinct());

    private static XLCellValue RateCell(string rate) =>
        decimal.TryParse(rate, NumberStyles.Number, CultureInfo.InvariantCulture, out var n) ? n : rate;
}
