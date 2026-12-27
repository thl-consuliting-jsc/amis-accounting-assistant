using ClosedXML.Excel;

namespace AmisAssistant.Server.Modules.AccountingFlow.Application;

public sealed partial class Step6ExportService
{
    private static readonly string[] TransferHeaders =
    [
        "Ngày hạch toán", "Ngày chứng từ", "Số chứng từ", "Tài khoản chuyển", "Tài khoản nhận",
        "Diễn giải", "TK Nợ", "TK Có", "Số tiền", "Mã công trình", "Tham chiếu bên nhận"
    ];

    private static readonly string[] ToolHeaders =
    [
        "Ngày hạch toán", "Số chứng từ", "Mã CCDC", "Tên CCDC", "Đơn vị tính", "Số lượng",
        "Đơn giá", "Thành tiền", "Số kỳ phân bổ", "Số tiền phân bổ hàng kỳ", "TK chờ phân bổ",
        "TK chi phí", "Mã đơn vị", "Mã công trình", "Chứng từ mua", "Ghi chú"
    ];

    private sealed class AmisSheet : IDisposable
    {
        private readonly XLWorkbook book = new();
        private readonly IXLWorksheet sheet;
        private readonly int header;
        private readonly int[] money;
        private int row;
        public AmisSheet(string title, int headerRow, string[] fields, params int[] moneyColumns)
        {
            sheet = book.AddWorksheet("Du_lieu");
            sheet.Cell(1, 1).Value = title.ToUpperInvariant() + " — MẪU NHẬP MISA AMIS";
            sheet.Cell(1, 1).Style.Font.Bold = true;
            WriteHeaderRow(sheet, headerRow, fields, "#E2E8F0");
            row = header = headerRow;
            money = moneyColumns;
        }
        public void Add(params XLCellValue[] cells)
        {
            row++;
            for (int i = 0; i < cells.Length; i++) sheet.Cell(row, i + 1).Value = cells[i];
        }
        public byte[] Bytes()
        {
            foreach (var col in money)
                sheet.Range(header + 1, col, Math.Max(header + 1, row), col).Style.NumberFormat.Format = "#,##0";
            sheet.Columns().AdjustToContents();
            using var stream = new MemoryStream();
            book.SaveAs(stream);
            return stream.ToArray();
        }
        public void Dispose() => book.Dispose();
    }
}
