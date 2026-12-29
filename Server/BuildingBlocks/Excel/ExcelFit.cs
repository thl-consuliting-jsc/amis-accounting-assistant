using System.Globalization;
using System.Text;
using ClosedXML.Excel;

namespace AmisAssistant.Server.BuildingBlocks.Excel;

/// <summary>
/// Khuôn căn chỉnh chung cho mọi file Excel web xuất ra: số luôn nằm trọn một dòng (không thành ####),
/// chữ dài thì nới cột tới một mức vừa mắt rồi xuống dòng, và hàng cao đủ để thấy hết chữ.
/// Căn lề giống nhau ở mọi file: số bên phải, mã và ngày ở giữa, tên và diễn giải bên trái, đều nằm giữa hàng.
/// Chỉ nới rộng, không thu hẹp cột đã đặt sẵn trong file mẫu. Gọi sau khi đã điền hết dữ liệu.
/// </summary>
public static class ExcelFit
{
    private const double MinWidth = 8;
    private const double NormalTextWidth = 48;
    private const double LongTextWidth = 80;
    private const int LongTextLines = 8;
    private const double LabelWidth = 20;
    private const double CodeWidth = 22;
    private const double MaxColumnWidth = 255;
    private const double MaxRowHeight = 409;
    private const double CellPadding = 9;
    private const double FilterButton = 18;

    // Các cột chứa số nhưng là số thứ tự hoặc mã, không phải số lượng hay số tiền.
    private static readonly string[] Counters = ["STT", "Mẫu số", "Ký hiệu", "Số hóa đơn", "Số HĐ"];

    private sealed record Item(IXLCell Cell, int Row, int Column, string Text, bool IsText, double Size, bool Bold, double Font, bool Header)
    {
        public double Pixels(string text) => Measure(text, Size, Bold, Font);
    }

    /// <param name="headerRow">Hàng tiêu đề của bảng; các hàng phía trên là tên bảng nên không dùng để tính độ rộng.</param>
    /// <param name="align">Tắt với mẫu tờ khai, nơi từng ô đã có căn lề riêng theo mẫu.</param>
    public static void Fit(IXLWorksheet sheet, int headerRow, bool align = true)
    {
        var merged = sheet.MergedRanges.Select(m => m.RangeAddress).ToList();
        var filtered = sheet.AutoFilter.IsEnabled ? sheet.AutoFilter.Range.RangeAddress : null;
        var unit = Unit(sheet);
        FitTitles(sheet, headerRow, merged, unit);
        var items = new List<Item>();
        var mergedItems = new List<(Item Item, IXLRangeAddress Range)>();
        foreach (var cell in sheet.CellsUsed(XLCellsUsedOptions.Contents))
        {
            int row = cell.Address.RowNumber, column = cell.Address.ColumnNumber;
            if (row < headerRow) continue;
            var isText = cell.Value.IsText;
            var text = isText ? cell.Value.GetText() : cell.GetFormattedString();
            if (text.Length == 0) continue;
            var font = cell.Style.Font;
            var item = new Item(cell, row, column, text, isText, font.FontSize, font.Bold,
                font.FontName.StartsWith("Times", StringComparison.OrdinalIgnoreCase) ? 1 : 1.12, row == headerRow);
            var range = merged.FirstOrDefault(m => m.FirstAddress.RowNumber <= row && m.LastAddress.RowNumber >= row
                && m.FirstAddress.ColumnNumber <= column && m.LastAddress.ColumnNumber >= column);
            if (range == null) items.Add(item);
            // Ô gộp nhiều hàng đã có đủ chỗ theo mẫu, chỉ cần tính chiều cao cho ô gộp trên một hàng.
            else if (range.FirstAddress.RowNumber == range.LastAddress.RowNumber) mergedItems.Add((item, range));
        }

        // Hàng chỉ có một ô chữ là tên mục, chữ tràn sang ô trống bên cạnh nên không kéo giãn cột.
        var titles = items.GroupBy(i => i.Row).Where(g => g.Count() == 1 && g.First().IsText && !g.First().Header
            && items.Any(i => i.Row == headerRow && i.Column > g.First().Column) && g.First().Column == 1)
            .Select(g => g.Key).ToHashSet();
        items.RemoveAll(i => titles.Contains(i.Row));

        double Button(Item i) => filtered != null && i.Row == filtered.FirstAddress.RowNumber ? FilterButton : 0;

        var codes = new HashSet<int>();
        var counters = new HashSet<int>();
        foreach (var group in items.GroupBy(i => i.Column))
        {
            double single = 0, longest = 0, word = 0;
            foreach (var item in group)
            {
                if (!item.IsText) single = Math.Max(single, item.Pixels(item.Text));
                else if (item.Header) word = Math.Max(word, item.Text.Split([' ', '\n']).Max(item.Pixels) + Button(item));
                else longest = Math.Max(longest, item.Text.Split('\n').Max(item.Pixels));
            }
            if (ToWidth(longest, unit) <= CodeWidth) codes.Add(group.Key);
            if (group.Any(i => i.Header && Counters.Any(c => i.Text.Trim().StartsWith(c, StringComparison.OrdinalIgnoreCase)))) counters.Add(group.Key);
            var column = sheet.Column(group.Key);
            var limit = longest / (NormalTextWidth * unit) > LongTextLines ? LongTextWidth : NormalTextWidth;
            var needed = Math.Max(ToWidth(Math.Max(single, word), unit), Math.Min(ToWidth(longest, unit), limit));
            column.Width = Math.Min(MaxColumnWidth, Math.Max(Math.Max(MinWidth, needed),
                column.Width == sheet.ColumnWidth ? 0 : column.Width));
        }

        var widths = new Dictionary<int, double>();
        double Room(int column) => (widths.TryGetValue(column, out var w) ? w
            : widths[column] = sheet.Column(column).Width) * unit - CellPadding;

        foreach (var row in items.Select(i => (Item: i, Room: Room(i.Column) - Button(i)))
            .Concat(mergedItems.Select(m => (m.Item, Room: Enumerable.Range(m.Range.FirstAddress.ColumnNumber,
                m.Range.LastAddress.ColumnNumber - m.Range.FirstAddress.ColumnNumber + 1).Sum(Room))))
            .GroupBy(x => x.Item.Row))
        {
            double height = 0;
            foreach (var (item, room) in row)
            {
                var lines = item.IsText ? CountLines(item, room) : 1;
                var style = item.Cell.Style.Alignment;
                if ((lines > 1 || align && item.IsText) && !style.WrapText) style.WrapText = true;
                if (style.Vertical != XLAlignmentVerticalValues.Center) style.Vertical = XLAlignmentVerticalValues.Center;
                // Chữ đậm là tiêu đề, dòng tổng: giữ căn lề của mẫu.
                if (align && !item.Header && !item.Bold)
                {
                    var side = item.IsText ? codes.Contains(item.Column) ? XLAlignmentHorizontalValues.Center : XLAlignmentHorizontalValues.Left
                        : item.Cell.Value.IsDateTime || counters.Contains(item.Column) ? XLAlignmentHorizontalValues.Center
                        : XLAlignmentHorizontalValues.Right;
                    if (style.Horizontal != side) style.Horizontal = side;
                }
                height = Math.Max(height, lines * item.Size * 1.38 + 4);
            }
            var line = sheet.Row(row.Key);
            if (height > line.Height) line.Height = Math.Min(MaxRowHeight, Math.Ceiling(height));
        }
    }

    // Tên công ty, MST, tên bảng phía trên tiêu đề: để chữ tràn ngang thay vì gãy dòng trong cột hẹp.
    private static void FitTitles(IXLWorksheet sheet, int headerRow, List<IXLRangeAddress> merged, double unit)
    {
        foreach (var cell in sheet.CellsUsed(XLCellsUsedOptions.Contents).Where(c => c.Address.RowNumber < headerRow).ToList())
        {
            var row = sheet.Row(cell.Address.RowNumber);
            var font = cell.Style.Font;
            var height = Math.Ceiling(font.FontSize * 1.38);
            if (!row.IsHidden && row.Height < height) row.Height = height;
            if (!cell.Value.IsText || merged.Any(m => m.Contains(cell.Address))) continue;
            if (cell.Style.Alignment.WrapText) cell.Style.Alignment.WrapText = false;
            if (cell.CellRight().IsEmpty()) continue;
            var width = ToWidth(Measure(cell.GetText(), font.FontSize, font.Bold, 1.12), unit);
            if (width <= LabelWidth && width > cell.WorksheetColumn().Width) cell.WorksheetColumn().Width = width;
        }
    }

    // Excel đo độ rộng cột theo bề ngang chữ số của phông mặc định trong file: cỡ 10 là 6 điểm ảnh, cỡ 11 là 7.
    private static double Unit(IXLWorksheet sheet) =>
        Math.Max(5, Math.Floor(sheet.Workbook.Style.Font.FontSize * 96 / 72 * 0.5));

    private static double ToWidth(double pixels, double unit) => pixels <= 0 ? 0 : Math.Ceiling((pixels + CellPadding) / unit);

    private static int CountLines(Item item, double room)
    {
        var lines = 0;
        var space = item.Pixels(" ");
        foreach (var paragraph in item.Text.Split('\n'))
        {
            lines++;
            double used = 0;
            foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var width = item.Pixels(word);
                if (used > 0 && used + space + width > room)
                {
                    lines++;
                    used = 0;
                }
                else if (used > 0) used += space;
                used += width;
                // Đường dẫn dài không có dấu cách vẫn bị Excel bẻ giữa chừng.
                if (used <= room) continue;
                var extra = (int)Math.Ceiling(used / room) - 1;
                lines += extra;
                used -= extra * room;
            }
        }
        return lines;
    }

    // Ước lượng thay cho đo bằng font thật, để kết quả như nhau dù máy chủ có cài font hay không.
    private static double Measure(string text, double size, bool bold, double font)
    {
        double em = 0;
        foreach (var ch in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            em += ch switch
            {
                ' ' => 0.26,
                'W' or 'M' or 'm' or 'w' or '@' or '%' => 0.85,
                >= '0' and <= '9' => 0.51,
                '.' or ',' or ':' or ';' or '\'' or '|' or 'i' or 'l' or 'j' or 't' or 'I' or '/' or '(' or ')' or '-' => 0.33,
                _ when char.IsUpper(ch) => 0.74,
                _ => 0.5
            };
        }
        return em * size * 96 / 72 * font * (bold ? 1.08 : 1);
    }
}
