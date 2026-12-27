using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AmisAssistant.Server.Modules.Bank.Contracts;
using ClosedXML.Excel;

namespace AmisAssistant.Server.Modules.Bank.Domain;

public sealed record ParsedBankTransaction(
    int RowOrder,
    DateTime TxDate,
    DateTime? ValueDate,
    string RefNo,
    decimal DebitAmount,
    decimal CreditAmount,
    decimal? RunningBalance,
    string CurrencyCode,
    string Description,
    string CounterpartyName,
    string Kind); // "" | "PHI" | "THUE_PHI"

public sealed record ParsedBankStatementResult(
    BankStatementInspectResult Metadata,
    decimal OpeningBalance,
    decimal? StatementClosingBalance,
    decimal CalculatedClosingBalance,
    decimal TotalDebit,
    decimal TotalCredit,
    bool IsMatched,
    IReadOnlyList<ParsedBankTransaction> Transactions);

/// <summary>
/// Bộ đọc chi tiết từng dòng giao dịch sao kê ngân hàng (port chuẩn từ Engine.cs cũ:
/// tự động tìm dòng tiêu đề theo điểm từ khóa, tách phí/VAT, đảo ngược thứ tự mới nhất -> cũ nhất,
/// và đối chiếu số dư đầu kỳ + thu - chi = cuối kỳ).
/// </summary>
public static class BankStatementParser
{
    private static readonly string[] KwDate =
    [
        "NGAY GIAO DICH", "TRANSACTION DATE", "NGAY HACH TOAN", "POSTING DATE",
        "NGAY HIEU LUC", "VALUE DATE", "NGAY PHAT SINH", "TRANS DATE", "NGAY GD", "NGAY"
    ];

    private static readonly string[] KwValueDate =
    [
        "NGAY HACH TOAN", "POSTING DATE", "NGAY HIEU LUC", "VALUE DATE"
    ];

    private static readonly string[] KwTime =
    [
        "NGAY KH THUC HIEN", "REQUESTING DATE", "THOI GIAN", "DATE TIME", "GIO"
    ];

    private static readonly string[] KwNd =
    [
        "DIEN GIAI", "DESCRIPTION", "NOI DUNG", "REMARK", "MO TA", "CHI TIET GIAO DICH", "NARRATIVE"
    ];

    private static readonly string[] KwWho =
    [
        "TEN TAI KHOAN DOI UNG", "DON VI THU HUONG", "TAI KHOAN DOI UNG", "REMITTER",
        "BENEFICIARY", "TEN DOI TAC", "NGUOI THU HUONG", "NGUOI CHUYEN", "DOI TAC", "TEN DON VI"
    ];

    private static readonly string[] KwFt =
    [
        "SO BUT TOAN", "BUT TOAN", "REFERENCE", "SO THAM CHIEU", "MA GIAO DICH",
        "SO GIAO DICH", "SO CHUNG TU", "TRANS NO", "SO LENH"
    ];

    private static readonly string[] KwBal = ["SO DU", "BALANCE"];
    private static readonly string[] KwFee = ["PHI/LAI", "PHI DICH VU", "FEE", "PHI"];
    private static readonly string[] KwVat = ["THUE GTGT", "TRANSACTION VAT", "VAT", "THUE", "TAX"];
    private static readonly string[] KwOut =
    [
        "SO TIEN GHI NO", "PHAT SINH NO", "GHI NO", "NO/DEBIT", "DEBIT",
        "TIEN RA", "WITHDRAWAL", "SO TIEN RUT", "NO"
    ];

    private static readonly string[] KwIn =
    [
        "SO TIEN GHI CO", "PHAT SINH CO", "GHI CO", "CO/CREDIT", "CREDIT",
        "TIEN VAO", "DEPOSIT", "SO TIEN NOP", "CO"
    ];

    private sealed class ColMap
    {
        public int Date = -1, ValueDate = -1, Time = -1, In = -1, Out = -1, Nd = -1, Who = -1, Ft = -1, Bal = -1, Fee = -1, Vat = -1;
        public int Score;
    }

    /// <summary>Lý do không lưu được một sao kê đọc ra 0 giao dịch, kèm việc người dùng cần làm.</summary>
    public static string UnreadableMessage(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() is ".xlsx" or ".xlsm"
            ? "Không thấy giao dịch nào trong file nên chưa lưu được. Hãy tải lại bản Excel chi tiết từ ngân hàng. Nếu tháng này không phát sinh, bấm \"Tháng này không có\" ở tổng quan."
            : "Web chưa đọc được giao dịch từ loại file này nên chưa lưu được. Hãy tải bản Excel (.xlsx) từ ngân hàng.";

    public static ParsedBankStatementResult Parse(
        string companyTaxCode,
        string originalFileName,
        Stream stream,
        long sizeBytes)
    {
        if (stream.CanSeek) stream.Position = 0;
        var metadata = BankStatementClassifier.Inspect(companyTaxCode, originalFileName, stream, sizeBytes);

        var ext = Path.GetExtension(originalFileName).ToLowerInvariant();
        if (ext is not (".xlsx" or ".xlsm"))
        {
            var openFallback = metadata.OpeningBalance ?? 0m;
            var calcFallback = openFallback + metadata.TotalCredit - metadata.TotalDebit;
            return new ParsedBankStatementResult(
                metadata, openFallback, null, calcFallback, metadata.TotalDebit, metadata.TotalCredit, true, []);
        }

        try
        {
            if (stream.CanSeek) stream.Position = 0;
            using var wb = new XLWorkbook(stream);
            var sheets = wb.Worksheets.ToList();
            if (sheets.Count == 0)
                return EmptyResult(metadata);

            IXLWorksheet? ws = null;
            ColMap? map = null;
            int hdrRow = -1;

            // Ưu tiên sheet "Tổng hợp" (VPBank) nếu có, sau đó quét toàn bộ sheet
            var orderedSheets = sheets
                .OrderByDescending(s => NormalizeAsciiUpper(s.Name).Contains("TONG HOP"))
                .ToList();

            foreach (var sh in orderedSheets)
            {
                var lastRow = Math.Min(sh.LastRowUsed()?.RowNumber() ?? 0, 80);
                var lastCol = Math.Min(sh.LastColumnUsed()?.ColumnNumber() ?? 0, 25);
                if (lastRow == 0 || lastCol == 0) continue;

                ColMap? best = null;
                int bestRow = -1;
                for (int r = 1; r <= lastRow; r++)
                {
                    var hdr = new string[lastCol];
                    for (int c = 1; c <= lastCol; c++)
                        hdr[c - 1] = NormalizeAsciiUpper(sh.Cell(r, c).GetFormattedString());

                    var m = MapCols(hdr);
                    if (m.Date < 0 || (m.In < 0 && m.Out < 0)) continue;
                    if (m.Score < 3) continue;
                    if (best == null || m.Score > best.Score)
                    {
                        best = m;
                        bestRow = r;
                    }
                }

                if (best != null)
                {
                    ws = sh;
                    map = best;
                    hdrRow = bestRow;
                    break;
                }
            }

            if (ws == null || map == null || hdrRow < 0)
                return EmptyResult(metadata);

            int maxRow = Math.Min(ws.LastRowUsed()?.RowNumber() ?? 0, 15000);
            int maxCol = Math.Min(ws.LastColumnUsed()?.ColumnNumber() ?? 0, 25);

            // Quét số dư đầu kỳ / cuối kỳ trên toàn bộ sheet
            decimal? openingBalance = metadata.OpeningBalance;
            decimal? closingBalance = null;
            for (int r = 1; r <= maxRow; r++)
            {
                if (r > hdrRow && r < maxRow - 20) continue; // tối ưu: đầu kỳ ở trên header, cuối kỳ ở cuối sheet
                for (int c = 1; c <= maxCol; c++)
                {
                    var raw = ws.Cell(r, c).GetFormattedString();
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    var norm = NormalizeAsciiUpper(raw);

                    if (!openingBalance.HasValue && (norm.Contains("SO DU DAU") || norm.Contains("OPENING BALANCE")))
                        openingBalance = ExtractMoneyInCellOrRight(ws, r, c, maxCol);
                    if (!closingBalance.HasValue && (norm.Contains("SO DU CUOI") || norm.Contains("CLOSING BALANCE")))
                        closingBalance = ExtractMoneyInCellOrRight(ws, r, c, maxCol);
                }
            }

            // Đọc các dòng giao dịch
            var rawRows = new List<(DateTime TxDate, DateTime? ValueDate, string RefNo, decimal Debit, decimal Credit, decimal? Bal, string Nd, string Who, decimal Fee, decimal Vat)>();
            for (int r = hdrRow + 1; r <= maxRow; r++)
            {
                var dateCell = ws.Cell(r, map.Date + 1);
                if (!TryReadDate(dateCell, out var txDate)) continue;

                // Bỏ qua dòng tổng cộng / footer
                var firstNorm = NormalizeAsciiUpper(ws.Cell(r, 1).GetFormattedString() + " " + dateCell.GetFormattedString());
                if (firstNorm.Contains("TONG CONG") || firstNorm.Contains("TOTAL") || firstNorm.Contains("SO DU CUOI KY"))
                    continue;

                decimal vin = map.In >= 0 ? Math.Abs(TryReadDecimal(ws.Cell(r, map.In + 1)) ?? 0m) : 0m;
                decimal vout = map.Out >= 0 ? Math.Abs(TryReadDecimal(ws.Cell(r, map.Out + 1)) ?? 0m) : 0m;
                decimal fee = map.Fee >= 0 ? Math.Abs(TryReadDecimal(ws.Cell(r, map.Fee + 1)) ?? 0m) : 0m;
                decimal vat = map.Vat >= 0 ? Math.Abs(TryReadDecimal(ws.Cell(r, map.Vat + 1)) ?? 0m) : 0m;

                // Hỗ trợ sao kê chỉ có 1 cột số tiền (dương = thu, âm = chi)
                if (map.In < 0 && map.Out >= 0)
                {
                    var signed = TryReadDecimal(ws.Cell(r, map.Out + 1)) ?? 0m;
                    if (signed >= 0) { vin = signed; vout = 0m; }
                    else { vout = -signed; vin = 0m; }
                }

                if (vin == 0m && vout == 0m && fee == 0m && vat == 0m) continue;

                DateTime? valueDate = map.ValueDate >= 0 && TryReadDate(ws.Cell(r, map.ValueDate + 1), out var vd) ? vd.Date : txDate.Date;
                if (map.Time >= 0 && TryReadDate(ws.Cell(r, map.Time + 1), out var tm) && txDate.TimeOfDay == TimeSpan.Zero)
                    txDate = txDate.Date + tm.TimeOfDay;

                decimal? bal = map.Bal >= 0 ? TryReadDecimal(ws.Cell(r, map.Bal + 1)) : null;
                string nd = map.Nd >= 0 ? CleanSpaces(ws.Cell(r, map.Nd + 1).GetFormattedString()) : "";
                string who = map.Who >= 0 ? CleanSpaces(ws.Cell(r, map.Who + 1).GetFormattedString()) : "";
                string ft = map.Ft >= 0 ? CleanSpaces(ws.Cell(r, map.Ft + 1).GetFormattedString()) : "";

                rawRows.Add((txDate, valueDate, ft, vout, vin, bal, nd, who, fee, vat));
            }

            // Đảo ngược nếu sao kê xếp mới nhất trước (VD: MB Bank xếp từ ngày 31 -> ngày 01)
            bool isDescending = rawRows.Count > 1 && rawRows[0].TxDate > rawRows[^1].TxDate;
            if (isDescending) rawRows.Reverse();

            var transactions = new List<ParsedBankTransaction>(rawRows.Count);
            int order = 0;
            foreach (var row in rawRows)
            {
                if (row.Debit > 0m || row.Credit > 0m)
                {
                    order++;
                    transactions.Add(new ParsedBankTransaction(
                        order,
                        row.TxDate,
                        row.ValueDate,
                        row.RefNo,
                        row.Debit,
                        row.Credit,
                        row.Bal,
                        metadata.Currency,
                        row.Nd,
                        row.Who,
                        ""));
                }

                if (row.Fee > 0m)
                {
                    order++;
                    transactions.Add(new ParsedBankTransaction(
                        order,
                        row.TxDate,
                        row.ValueDate,
                        row.RefNo,
                        row.Fee,
                        0m,
                        row.Bal,
                        metadata.Currency,
                        string.IsNullOrWhiteSpace(row.Nd) ? "Phí dịch vụ ngân hàng" : $"Phí giao dịch - {row.Nd}",
                        row.Who,
                        "PHI"));
                }

                if (row.Vat > 0m)
                {
                    order++;
                    transactions.Add(new ParsedBankTransaction(
                        order,
                        row.TxDate,
                        row.ValueDate,
                        row.RefNo,
                        row.Vat,
                        0m,
                        row.Bal,
                        metadata.Currency,
                        string.IsNullOrWhiteSpace(row.Nd) ? "Thuế GTGT phí ngân hàng" : $"Thuế GTGT phí - {row.Nd}",
                        row.Who,
                        "THUE_PHI"));
                }
            }

            decimal totalDebit = transactions.Sum(t => t.DebitAmount);
            decimal totalCredit = transactions.Sum(t => t.CreditAmount);
            decimal openVal = openingBalance ?? 0m;
            decimal calcClose = openVal + totalCredit - totalDebit;
            decimal? actualClose = closingBalance ?? transactions.LastOrDefault()?.RunningBalance;
            bool isMatched = !actualClose.HasValue || Math.Abs(calcClose - actualClose.Value) < 1m;

            return new ParsedBankStatementResult(
                metadata,
                openVal,
                actualClose,
                calcClose,
                totalDebit,
                totalCredit,
                isMatched,
                transactions);
        }
        catch
        {
            return EmptyResult(metadata);
        }
    }

    private static ParsedBankStatementResult EmptyResult(BankStatementInspectResult metadata)
    {
        var open = metadata.OpeningBalance ?? 0m;
        return new ParsedBankStatementResult(
            metadata, open, null, open + metadata.TotalCredit - metadata.TotalDebit,
            metadata.TotalDebit, metadata.TotalCredit, true, []);
    }

    private static ColMap MapCols(string[] hdr)
    {
        var used = new HashSet<int>();
        var m = new ColMap
        {
            Time = FindCol(hdr, KwTime, used),
            Date = FindCol(hdr, KwDate, used),
            ValueDate = FindCol(hdr, KwValueDate, used),
            Nd = FindCol(hdr, KwNd, used),
            Who = FindCol(hdr, KwWho, used),
            Ft = FindCol(hdr, KwFt, used),
            Bal = FindCol(hdr, KwBal, used),
            Fee = FindCol(hdr, KwFee, used),
            Vat = FindCol(hdr, KwVat, used),
            Out = FindCol(hdr, KwOut, used),
            In = FindCol(hdr, KwIn, used)
        };
        int score = 0;
        if (m.Date >= 0) score++;
        if (m.Nd >= 0) score++;
        if (m.Out >= 0) score++;
        if (m.In >= 0) score++;
        if (m.Bal >= 0) score++;
        if (m.Ft >= 0) score++;
        if (m.Who >= 0) score++;
        m.Score = score;
        return m;
    }

    private static int FindCol(string[] hdr, string[] kws, HashSet<int> used)
    {
        foreach (var kw in kws)
        {
            for (int i = 0; i < hdr.Length; i++)
            {
                if (used.Contains(i)) continue;
                if (HdrHit(hdr[i], kw))
                {
                    used.Add(i);
                    return i;
                }
            }
        }
        return -1;
    }

    private static bool HdrHit(string cell, string kw)
    {
        if (cell.Length == 0) return false;
        if (kw.Length > 3) return cell.Contains(kw, StringComparison.Ordinal);
        return Regex.IsMatch(cell, "(^|[^A-Z0-9])" + Regex.Escape(kw) + "([^A-Z0-9]|$)");
    }

    private static decimal? ExtractMoneyInCellOrRight(IXLWorksheet ws, int row, int col, int maxCol)
    {
        var cellText = ws.Cell(row, col).GetFormattedString();
        var m = Regex.Match(cellText, @"[:\-]\s*([0-9][0-9,\.]+)");
        if (m.Success)
        {
            var numStr = m.Groups[1].Value.Replace(",", "");
            if (decimal.TryParse(numStr, NumberStyles.Any, CultureInfo.InvariantCulture, out var val))
                return val;
        }
        for (int c = col + 1; c <= maxCol; c++)
        {
            var v = TryReadDecimal(ws.Cell(row, c));
            if (v.HasValue) return v.Value;
        }
        return null;
    }

    private static decimal? TryReadDecimal(IXLCell cell)
    {
        if (cell.IsEmpty()) return null;
        if (cell.DataType == XLDataType.Number) return (decimal)cell.GetDouble();
        var raw = cell.GetFormattedString().Trim().Replace(",", "").Replace(" ", "");
        if (string.IsNullOrEmpty(raw)) return null;
        return decimal.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var val) ? val : null;
    }

    private static bool TryReadDate(IXLCell cell, out DateTime result)
    {
        result = default;
        if (cell.IsEmpty()) return false;
        if (cell.DataType == XLDataType.DateTime)
        {
            result = cell.GetDateTime();
            return true;
        }
        var raw = cell.GetFormattedString().Trim();
        string[] formats =
        [
            "dd/MM/yyyy HH:mm:ss", "d/M/yyyy HH:mm:ss", "dd/MM/yyyy HH:mm", "d/M/yyyy HH:mm",
            "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy", "d-M-yyyy", "yyyy-MM-dd", "yyyy/MM/dd"
        ];
        return DateTime.TryParseExact(raw, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out result);
    }

    private static string CleanSpaces(string s) =>
        Regex.Replace((s ?? "").Replace('\r', ' ').Replace('\n', ' '), @"\s+", " ").Trim();

    private static string NormalizeAsciiUpper(string input)
    {
        if (string.IsNullOrEmpty(input)) return "";
        var decomposed = input.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(ch switch { 'đ' or 'Đ' => 'D', _ => char.ToUpperInvariant(ch) });
        }
        return sb.ToString();
    }
}
