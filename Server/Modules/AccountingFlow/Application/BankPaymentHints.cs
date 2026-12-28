using System.Globalization;
using System.Text.RegularExpressions;
using AmisAssistant.Server.Modules.Bank.Contracts;
using AmisAssistant.Server.Modules.MasterDataV2.Application;
using FdiEInvoice.Core.Models;

namespace AmisAssistant.Server.Modules.AccountingFlow.Application;

/// <summary>Giấy nộp tiền thuế đã nộp thành công trên cổng thuế.</summary>
public sealed record TaxReceipt(string Id, string Number, DateTime PaidOn, decimal Amount);

/// <summary>Nhận ra trả lương và nộp thuế từ nội dung sao kê, và ghép với giấy nộp tiền.</summary>
public static partial class BankPaymentHints
{
    /// <summary>Tiền có thể ra khỏi tài khoản lệch ngày nộp ghi trên giấy vài hôm.</summary>
    public const int MaxDays = 5;

    [GeneratedRegex(@"\b(?:(?:THANH TOAN|TT|TRA|CHI|TAM UNG|UNG)(?: TIEN)? LUONG|TIEN LUONG|(?<!\b(?:KHOI|SO|CHAT|TRONG|DUNG|SAN) )LUONG (?:THANG|T ?\d{1,2}))\b(?! (?:THI|VAN)\b)")]
    private static partial Regex SalaryRegex();

    [GeneratedRegex(@"\bTM[^A-Z0-9]*(1701|1001|1003|1004|1052)\b")]
    private static partial Regex TaxCodeRegex();

    [GeneratedRegex(@"\bNOP\b.{0,30}?\bTHUE\b.{0,15}?\b(?:GTGT|VAT|GIA TRI GIA TANG|TNCN|THU NHAP CA NHAN|TNDN|THU NHAP DOANH NGHIEP)\b")]
    private static partial Regex TaxNameRegex();

    public static bool IsSalary(string normDescription) => SalaryRegex().IsMatch(normDescription);

    /// <summary>Tài khoản 333 của khoản nộp thuế. Trả rỗng nếu không rõ hoặc một lần nộp gồm nhiều loại thuế.</summary>
    public static string TaxAccount(string normDescription)
    {
        var accounts = TaxCodeRegex().Matches(normDescription)
            .Select(m => m.Groups[1].Value switch { "1701" => "33311", "1052" => "3334", _ => "3335" }).ToHashSet();
        if (accounts.Count == 0 && TaxNameRegex().IsMatch(normDescription))
        {
            if (Regex.IsMatch(normDescription, @"\b(GTGT|VAT|GIA TRI GIA TANG)\b")) accounts.Add("33311");
            if (Regex.IsMatch(normDescription, @"\b(TNCN|THU NHAP CA NHAN)\b")) accounts.Add("3335");
            if (Regex.IsMatch(normDescription, @"\b(TNDN|THU NHAP DOANH NGHIEP)\b")) accounts.Add("3334");
        }
        return accounts.Count == 1 ? accounts.First() : "";
    }

    public static List<TaxReceipt> Receipts(IEnumerable<GiayNopTienEntity> items) => items
        .Where(x => AmisMasterExcelParser.Norm(x.TrangThai) is var s && (s.Length == 0 ||
            s.Contains("THANH CONG", StringComparison.Ordinal) && !s.Contains("KHONG THANH CONG", StringComparison.Ordinal)))
        .Select(x => new TaxReceipt(x.Id, new[] { x.SoGnt, x.SoChungTu, x.MaGiaoDich }.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "",
            PaidOn(x), Amount(x.SoTien)))
        .Where(x => x.Amount > 0m).DistinctBy(x => x.Number.Length > 0 ? x.Number : x.Id).ToList();

    private static DateTime PaidOn(GiayNopTienEntity x)
    {
        var m = Regex.Match(x.NgayNopThue ?? "", @"(\d{1,2})[/-](\d{1,2})[/-](\d{4})");
        return m.Success && DateTime.TryParseExact($"{m.Groups[1].Value}/{m.Groups[2].Value}/{m.Groups[3].Value}", "d/M/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d : x.NgayLapGNT.Date;
    }

    private static decimal Amount(string? text)
    {
        var digits = Regex.Replace(Regex.Replace(text ?? "", @"[.,]\d{1,2}\s*(VND|đ)?\s*$", ""), @"\D", "");
        return decimal.TryParse(digits, out var v) ? v : 0m;
    }

    /// <summary>Ghép mỗi giấy nộp tiền với đúng một giao dịch chi cùng số tiền, gần ngày nhất. Khóa là mã giao dịch.</summary>
    public static Dictionary<string, TaxReceipt> Match(IEnumerable<TaxReceipt> receipts, IEnumerable<BankTransactionRowDto> transactions)
    {
        var pairs = from r in receipts
                    from t in transactions
                    where t.DebitAmount == r.Amount && t.CreditAmount <= 0m && (t.CurrencyCode is null or "" or "VND")
                    let days = Math.Abs((t.TxDate.Date - r.PaidOn).Days)
                    where days <= MaxDays
                    orderby days, t.TxDate, t.Id
                    select (r, t);
        var result = new Dictionary<string, TaxReceipt>();
        var used = new HashSet<string>();
        foreach (var (r, t) in pairs)
            if (!result.ContainsKey(t.Id) && used.Add(r.Id)) result[t.Id] = r;
        return result;
    }
}
