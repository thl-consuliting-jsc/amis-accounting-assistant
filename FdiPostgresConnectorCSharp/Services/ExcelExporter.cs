using ClosedXML.Excel;

namespace FdiPostgresConnector.Services;

public static class ExcelExporter
{
    public static byte[] ExportInvoicesExcel(List<Dictionary<string, object?>> invoices, string machineName = "Máy A")
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Danh Sach Hoa Don");

        // Title
        ws.Range("A1:L1").Merge();
        ws.Cell("A1").Value = "BẢNG KÊ DANH SÁCH HÓA ĐƠN ĐIỆN TỬ";
        ws.Cell("A1").Style.Font.Bold = true;
        ws.Cell("A1").Style.Font.FontSize = 16;
        ws.Cell("A1").Style.Font.FontColor = XLColor.FromHtml("#1F497D");
        ws.Cell("A1").Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

        ws.Range("A2:L2").Merge();
        ws.Cell("A2").Value = $"Nguồn dữ liệu: Trích xuất trực tiếp từ CSDL PostgreSQL ({machineName})";
        ws.Cell("A2").Style.Font.Italic = true;
        ws.Cell("A2").Style.Font.FontSize = 10;
        ws.Cell("A2").Style.Font.FontColor = XLColor.FromHtml("#595959");
        ws.Cell("A2").Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

        var headers = new (string Title, double Width, XLAlignmentHorizontalValues Align)[]
        {
            ("STT", 6, XLAlignmentHorizontalValues.Center),
            ("Loại HĐ", 12, XLAlignmentHorizontalValues.Center),
            ("Mẫu số", 10, XLAlignmentHorizontalValues.Center),
            ("Ký hiệu", 12, XLAlignmentHorizontalValues.Center),
            ("Số HĐ", 12, XLAlignmentHorizontalValues.Center),
            ("Ngày lập", 14, XLAlignmentHorizontalValues.Center),
            ("MST Người bán", 16, XLAlignmentHorizontalValues.Center),
            ("Tên đơn vị bán", 32, XLAlignmentHorizontalValues.Left),
            ("Tên người mua", 28, XLAlignmentHorizontalValues.Left),
            ("Tiền trước thuế (VNĐ)", 20, XLAlignmentHorizontalValues.Right),
            ("Tiền thuế (VNĐ)", 16, XLAlignmentHorizontalValues.Right),
            ("Tổng tiền TT (VNĐ)", 22, XLAlignmentHorizontalValues.Right)
        };

        int headerRow = 4;
        for (int i = 0; i < headers.Length; i++)
        {
            var cell = ws.Cell(headerRow, i + 1);
            cell.Value = headers[i].Title;
            cell.Style.Font.Bold = true;
            cell.Style.Font.FontSize = 11;
            cell.Style.Font.FontColor = XLColor.White;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#1F497D");
            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            cell.Style.Alignment.WrapText = true;
            cell.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            cell.Style.Border.OutsideBorderColor = XLColor.FromHtml("#BFBFBF");
            ws.Column(i + 1).Width = headers[i].Width;
        }
        ws.Row(headerRow).Height = 28;

        int currRow = 5;
        double totBeforeTax = 0;
        double totTax = 0;
        double totAmount = 0;

        for (int idx = 0; idx < invoices.Count; idx++)
        {
            var inv = invoices[idx];
            var invType = inv.GetValueOrDefault("invoiceType")?.ToString() == "PURCHASE" ? "Mua vào" : "Bán ra";
            double preTax = ToDouble(inv.GetValueOrDefault("tgtcthue"));
            double tax = ToDouble(inv.GetValueOrDefault("tgtthue"));
            double total = ToDouble(inv.GetValueOrDefault("tgttthue"));

            totBeforeTax += preTax;
            totTax += tax;
            totAmount += total;

            var tdlap = inv.GetValueOrDefault("tdlap")?.ToString() ?? "";
            if (tdlap.Length > 10) tdlap = tdlap[..10];

            object[] vals =
            {
                idx + 1,
                invType,
                inv.GetValueOrDefault("khmshdon")?.ToString() ?? "",
                inv.GetValueOrDefault("khhdon")?.ToString() ?? "",
                inv.GetValueOrDefault("shdon")?.ToString() ?? "",
                tdlap,
                inv.GetValueOrDefault("nbanMst")?.ToString() ?? "",
                inv.GetValueOrDefault("nbanTen")?.ToString() ?? "",
                inv.GetValueOrDefault("nmuaTen")?.ToString() ?? "",
                preTax,
                tax,
                total
            };

            for (int c = 0; c < vals.Length; c++)
            {
                var cell = ws.Cell(currRow, c + 1);
                cell.Value = XLCellValue.FromObject(vals[c]);
                cell.Style.Font.FontSize = 10;
                cell.Style.Alignment.Horizontal = headers[c].Align;
                cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                cell.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                cell.Style.Border.OutsideBorderColor = XLColor.FromHtml("#BFBFBF");

                if (c >= 9)
                {
                    cell.Style.NumberFormat.Format = "#,##0";
                }
            }
            ws.Row(currRow).Height = 20;
            currRow++;
        }

        // Total row
        ws.Range(currRow, 1, currRow, 9).Merge();
        var totalLabel = ws.Cell(currRow, 1);
        totalLabel.Value = "TỔNG CỘNG:";
        totalLabel.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;

        ws.Cell(currRow, 10).Value = totBeforeTax;
        ws.Cell(currRow, 11).Value = totTax;
        ws.Cell(currRow, 12).Value = totAmount;

        for (int c = 1; c <= 12; c++)
        {
            var cell = ws.Cell(currRow, c);
            cell.Style.Font.Bold = true;
            cell.Style.Font.FontSize = 11;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#D9E1F2");
            cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            cell.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            cell.Style.Border.OutsideBorderColor = XLColor.FromHtml("#BFBFBF");
            if (c >= 10)
            {
                cell.Style.NumberFormat.Format = "#,##0";
                cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
            }
        }
        ws.Row(currRow).Height = 24;

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static double ToDouble(object? val)
    {
        if (val == null) return 0;
        if (double.TryParse(val.ToString(), out var d)) return d;
        return 0;
    }
}
