using System.Globalization;
using System.Text.RegularExpressions;
using AmisAssistant.Server.Modules.MasterDataV2.Application;
using ClosedXML.Excel;

namespace AmisAssistant.Server.Modules.AccountingFlow.Application;

public sealed record PayrollPerson(string Code, string TaxCode, string Name, bool Contractor, decimal Gross, decimal Insurance, decimal Pit, decimal? Net);

public sealed record PayrollInsurance(decimal Bhxh, decimal Bhyt, decimal Bhtn, decimal Union = 0m)
{
    public decimal Total => Bhxh + Bhyt + Bhtn + Union;
}

/// <summary>Số liệu một tháng của bảng lương. Problem khác rỗng là chưa đọc được hoặc cần kế toán xem lại.</summary>
public sealed record PayrollMonth(
    string FileName,
    List<PayrollPerson> People,
    PayrollInsurance? Employee,
    PayrollInsurance? Employer,
    string Problem = "");

/// <summary>
/// Đọc bảng lương Excel theo tên cột, không theo vị trí cột, vì mỗi công ty kẻ một kiểu.
/// Một file có thể chứa cả năm: chỉ lấy đúng các dòng của tháng cần đọc.
/// </summary>
public static partial class PayrollWorkbook
{
    private const int HeaderRows = 25;

    public static PayrollMonth Read(Stream file, string fileName, int year, int month)
    {
        using var wb = new XLWorkbook(file);
        var sheets = wb.Worksheets.Select(Grid.From).Where(g => g != null).Select(g => g!).ToList();
        List<PayrollPerson>? people = null;
        var bestRank = 0;
        var otherPeriod = false;
        foreach (var g in sheets)
        {
            if (Salary(g, year, month, out var rank) is not { } found) continue;
            otherPeriod |= rank < 0;
            if (rank > bestRank && found.Count > 0) (people, bestRank) = (found, rank);
        }

        (PayrollInsurance Employee, PayrollInsurance? Employer)? insurance = null;
        // File lương của kỳ khác thì bảng BHXH trong đó cũng là của kỳ khác.
        foreach (var g in people == null && otherPeriod ? [] : sheets)
            if (Insurance(g, year, month) is { } found && (insurance == null || (insurance.Value.Employer == null && found.Employer != null)))
                insurance = found;

        if (people == null)
            return new(fileName, [], insurance?.Employee, insurance?.Employer, insurance != null ? "" : otherPeriod
                ? $"file {fileName} không có dòng lương nào của tháng {month}/{year}"
                : $"không tìm thấy bảng có cột Họ và tên và Tổng thu nhập trong file {fileName}");
        return new(fileName, people, insurance?.Employee, insurance?.Employer);
    }

    /// <summary>rank: 3 có cột tháng, 2 tiêu đề ghi đúng tháng, 1 không ghi tháng, -1 là của tháng khác.</summary>
    private static List<PayrollPerson>? Salary(Grid g, int year, int month, out int rank)
    {
        rank = 0;
        for (var r = 1; r <= Math.Min(HeaderRows, g.Rows); r++)
        {
            var name = g.Column(r, r, IsName);
            if (name == 0) continue;
            // Cột chi tiết có thể nằm ở hàng tiêu đề thứ hai.
            int Find(params string[] starts) => starts.Select(s => g.Column(r, r + 1, h => h.StartsWith(s, StringComparison.Ordinal))).FirstOrDefault(c => c > 0);
            var gross = Find("TONG THU NHAP", "TONG CONG THU NHAP", "TONG LUONG", "TONG TIEN LUONG");
            if (gross == 0) continue;
            var pit = g.Column(r, r + 1, h => h.Contains("THUE TNCN", StringComparison.Ordinal) || h.Contains("THUE THU NHAP CA NHAN", StringComparison.Ordinal));
            var ins = g.Column(r, r + 1, h => h.Contains("BAO HIEM", StringComparison.Ordinal) || h.StartsWith("BHXH", StringComparison.Ordinal));
            var net = g.Column(r, r + 1, h => h.Contains("LINH", StringComparison.Ordinal) || h.StartsWith("THUC NHAN", StringComparison.Ordinal) || h.StartsWith("THUC TRA", StringComparison.Ordinal));
            var position = Find("CHUC VU", "CHUC DANH");
            var code = Find("MA NV", "MA NHAN VIEN");
            var tax = Find("MST", "MA SO THUE");

            var rows = g.DataRows(r + 1, name).Where(x => g.Number(x, gross) >= 1000m).ToList();
            // Bảng tổng hợp cả năm cộng dồn 12 tháng, không phải lương của một tháng.
            var title = g.Title(r);
            if (title.Contains("TONG HOP LUONG NAM", StringComparison.Ordinal)) return null;
            var monthColumn = g.MonthColumn(r, r + 1, rows);
            if (g.TitleYear(r) is { } y && y != year) { rank = -1; return []; }
            if (monthColumn > 0)
            {
                rows = rows.Where(x => g.Number(x, monthColumn) == month).ToList();
                rank = rows.Count > 0 ? 3 : -1;
            }
            else if (g.TitleMonth(r) is { } m) rank = m == month ? 2 : -1;
            else rank = 1;
            if (rank < 0) return [];

            return rows.Select(x => new PayrollPerson(
                g.Text(x, code), g.Text(x, tax), g.Text(x, name),
                g.Number(x, ins) == 0m && AmisMasterExcelParser.Norm(g.Text(x, position)).Contains("KHOAN", StringComparison.Ordinal),
                g.Number(x, gross), g.Number(x, ins), g.Number(x, pit), net > 0 ? g.Number(x, net) : null)).ToList();
        }
        return null;
    }

    private static (PayrollInsurance Employee, PayrollInsurance? Employer)? Insurance(Grid g, int year, int month)
    {
        for (var r = 1; r <= Math.Min(HeaderRows, g.Rows); r++)
        {
            int[] Of(string name) => Enumerable.Range(1, g.Cols).Where(c => g.Norm(r, c).StartsWith(name, StringComparison.Ordinal)).ToArray();
            var (xh, yt, tn) = (Of("BHXH"), Of("BHYT"), Of("BHTN"));
            if (xh.Length == 0 || yt.Length == 0 || tn.Length == 0) continue;
            var name = g.Column(Math.Max(1, r - 2), r, IsName);
            if (name == 0) return null;
            var rows = g.DataRows(r + 1, name).ToList();
            var monthColumn = g.MonthColumn(Math.Max(1, r - 2), r, rows);
            if (g.TitleYear(r) is { } y && y != year) return null;
            if (monthColumn > 0) rows = rows.Where(x => g.Number(x, monthColumn) == month).ToList();
            else if (g.TitleMonth(r) is { } m && m != month) return null;
            if (rows.Count == 0) return null;

            decimal Sum(int[] columns, int part) => columns.Length > part ? rows.Sum(x => g.Number(x, columns[part])) : 0m;
            var union = Of("KPCD").Concat(Of("KINH PHI CONG DOAN")).ToArray();
            // Bên trái là phần trừ vào lương, bên phải là phần công ty đóng.
            return (new(Sum(xh, 0), Sum(yt, 0), Sum(tn, 0)),
                xh.Length > 1 && yt.Length > 1 && tn.Length > 1 ? new(Sum(xh, 1), Sum(yt, 1), Sum(tn, 1), Sum(union, 0)) : null);
        }
        return null;
    }

    private static bool IsName(string h) => h.StartsWith("HO VA TEN", StringComparison.Ordinal) ||
        h.StartsWith("HO TEN", StringComparison.Ordinal) || h.StartsWith("TEN NHAN VIEN", StringComparison.Ordinal);

    [GeneratedRegex(@"\bTHANG\s*0?(\d{1,2})\s*(?:[/.\-]|NAM)\s*(20\d{2})\b")]
    private static partial Regex PeriodRegex();

    // So cả dấu: "Tổng cộng" là dòng cộng, "Tống Văn A" và "Công Văn B" là người.
    [GeneratedRegex(@"^\s*(tổng|cộng|tong\s*(cong|so)?\s*:?\s*$|cong\s*:?\s*$)", RegexOptions.IgnoreCase)]
    private static partial Regex TotalRegex();

    private sealed class Grid
    {
        private readonly XLCellValue[,] _cells;
        public int Rows { get; }
        public int Cols { get; }

        private Grid(XLCellValue[,] cells, int rows, int cols) => (_cells, Rows, Cols) = (cells, rows, cols);

        public static Grid? From(IXLWorksheet ws)
        {
            var last = ws.LastCellUsed(XLCellsUsedOptions.Contents);
            if (last == null) return null;
            var (rows, cols) = (Math.Min(last.Address.RowNumber, 5000), Math.Min(last.Address.ColumnNumber, 120));
            var cells = new XLCellValue[rows + 1, cols + 1];
            foreach (var cell in ws.CellsUsed(XLCellsUsedOptions.Contents))
                if (cell.Address.RowNumber <= rows && cell.Address.ColumnNumber <= cols)
                    // Lấy số Excel đã tính sẵn, tránh lỗi với công thức mà thư viện không hỗ trợ.
                    cells[cell.Address.RowNumber, cell.Address.ColumnNumber] = cell.HasFormula ? cell.CachedValue : cell.Value;
            return new Grid(cells, rows, cols);
        }

        public string Text(int r, int c) => r < 1 || c < 1 || r > Rows || c > Cols || _cells[r, c].IsError ? "" : _cells[r, c].ToString(CultureInfo.InvariantCulture).Trim();
        public string Norm(int r, int c) => AmisMasterExcelParser.Norm(Text(r, c));

        public decimal Number(int r, int c)
        {
            if (r < 1 || c < 1 || r > Rows || c > Cols) return 0m;
            var v = _cells[r, c];
            if (v.IsNumber) return Math.Round(Convert.ToDecimal(v.GetNumber()), 4);
            return v.IsText && decimal.TryParse(v.GetText().Replace(".", "").Replace(",", "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0m;
        }

        public int Column(int fromRow, int toRow, Func<string, bool> match)
        {
            for (var r = fromRow; r <= Math.Min(toRow, Rows); r++)
                for (var c = 1; c <= Cols; c++)
                    if (Norm(r, c) is { Length: > 0 } h && match(h)) return c;
            return 0;
        }

        /// <summary>Dòng có tên người thật, bỏ dòng ký hiệu cột (A, B, C) và dòng cộng.</summary>
        public IEnumerable<int> DataRows(int from, int name)
        {
            for (var r = from; r <= Rows; r++)
            {
                var n = Norm(r, name);
                if (n.Length >= 3 && n.Any(char.IsLetter) && !_cells[r, name].IsNumber && !TotalRegex().IsMatch(Text(r, name).Normalize())) yield return r;
            }
        }

        /// <summary>Cột ghi tháng 1 đến 12 ở mọi dòng. Chỉ nhận cột tên "Tháng" hoặc cột phụ không có tên.</summary>
        public int MonthColumn(int headerFrom, int header, List<int> rows)
        {
            if (rows.Count == 0) return 0;
            var unnamed = 0;
            for (var c = 1; c <= Cols; c++)
            {
                if (!rows.All(r => _cells[r, c].IsNumber && Number(r, c) is >= 1 and <= 12 and var n && n == Math.Floor(n))) continue;
                var titles = Enumerable.Range(headerFrom, header - headerFrom + 1).Select(r => Norm(r, c)).Where(h => h.Length > 0).ToList();
                if (titles.Contains("THANG")) return c;
                if (titles.Count == 0) unnamed = c;
            }
            return unnamed;
        }

        public string Title(int header) => string.Join(" ", Enumerable.Range(1, Math.Max(0, header - 1))
            .SelectMany(r => Enumerable.Range(1, Cols).Select(c => Norm(r, c))).Where(t => t.Length > 0));

        public int? TitleMonth(int header) => PeriodRegex().Match(Title(header)) is { Success: true } m ? int.Parse(m.Groups[1].Value) : null;
        public int? TitleYear(int header) => PeriodRegex().Match(Title(header)) is { Success: true } m ? int.Parse(m.Groups[2].Value) : null;
    }
}
