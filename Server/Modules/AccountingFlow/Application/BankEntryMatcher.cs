using System.Text.RegularExpressions;
using AmisAssistant.Server.Modules.AccountingFlow.Contracts;
using AmisAssistant.Server.Modules.Bank.Contracts;
using AmisAssistant.Server.Modules.MasterDataV2.Application;
using FdiEInvoice.Core.Models;

namespace AmisAssistant.Server.Modules.AccountingFlow.Application;

/// <summary>
/// Mã giao dịch chỉ là số thứ tự dòng trong sao kê, nên gửi lại sao kê có thêm dòng là mã bị lệch.
/// Phần này tìm lại đúng giao dịch theo nội dung để giữ câu trả lời, xác nhận và dòng kế toán đã sửa.
/// </summary>
public static partial class BankEntryMatcher
{
    public static string KeyOf(Step5EntryDto e) =>
        e.BankKey.Length > 0 ? e.BankKey : Key(e.DocDate, e.SourceType, e.TotalAmount, e.DocNumber, e.Description);

    public static string Key(string date, string sourceType, decimal amount, string docNumber, string description) =>
        $"{Loose(date, sourceType, amount, docNumber)}|{AmisMasterExcelParser.Norm(description)}";

    private static string Loose(string date, string sourceType, decimal amount, string docNumber) =>
        FormattableString.Invariant($"{date}|{sourceType}|{amount:0.####}|{docNumber.Trim()}");

    /// <summary>Ghép mỗi giao dịch hiện có với tối đa một dòng cũ. Dòng cũ không còn trên sao kê thì bỏ.</summary>
    public static Dictionary<string, Step5EntryDto> Match(IReadOnlyList<Step5EntryDto> current, IEnumerable<Step5EntryDto> previous)
    {
        var open = current.ToList();
        var left = previous.ToList();
        var result = new Dictionary<string, Step5EntryDto>(StringComparer.OrdinalIgnoreCase);

        void Pass(Func<Step5EntryDto, string> key, bool uniqueOnly = false)
        {
            var groups = open.GroupBy(key).ToDictionary(g => g.Key, g => new Queue<Step5EntryDto>(g));
            var counts = uniqueOnly ? left.GroupBy(key).ToDictionary(g => g.Key, g => g.Count()) : null;
            foreach (var old in left.ToList())
            {
                var k = key(old);
                if (!groups.TryGetValue(k, out var q) || q.Count == 0) continue;
                if (counts != null && (counts[k] > 1 || q.Count > 1)) continue;
                var hit = q.Dequeue();
                result[hit.EntryId] = old;
                open.Remove(hit);
                left.Remove(old);
            }
        }

        Pass(e => $"{e.EntryId.ToUpperInvariant()}|{KeyOf(e)}");
        Pass(e => $"{Statement(e)}|{KeyOf(e)}");
        Pass(KeyOf);
        // Dòng lưu trước đây chưa có BankKey và có thể đã bị sửa diễn giải.
        Pass(e => Loose(e.DocDate, e.SourceType, e.TotalAmount, e.DocNumber), uniqueOnly: true);
        return result;
    }

    private static string Statement(Step5EntryDto e)
    {
        var cut = e.EntryId.LastIndexOf(':');
        return (cut < 0 ? e.EntryId : e.EntryId[..cut]).ToUpperInvariant();
    }

    /// <summary>Tìm hóa đơn được nhắc số trong nội dung chuyển khoản. Phải trùng cả số, số tiền và tên đối tác.</summary>
    public static FdiInvoiceEntity? FindPaidInvoice(BankTransactionRowDto tx, bool isIn, ILookup<int, FdiInvoiceEntity> invoicesByNo)
    {
        if (tx.CurrencyCode is not (null or "" or "VND")) return null;
        var amount = isIn ? tx.CreditAmount : tx.DebitAmount;
        var partner = Tokens(tx.CounterpartyName);
        var tax = tx.CounterpartyTaxCode?.Trim() ?? "";
        var hits = InvoiceNoRegex().Matches(AmisMasterExcelParser.Norm(tx.Description))
            .Select(m => int.Parse(m.Groups[1].Value)).Where(n => n > 0).Distinct()
            .SelectMany(n => invoicesByNo[n])
            .Where(i => i.Tthai is not (4 or 6) && (i.Dvtte is null or "" or "VND") &&
                        i.Tgtttbso is { } total && Math.Abs((decimal)total - amount) < 1m)
            .Where(i =>
            {
                var invTax = (isIn ? i.Nmmst : i.Nbmst)?.Trim() ?? "";
                if (tax.Length > 0 && tax.Equals(invTax, StringComparison.OrdinalIgnoreCase)) return true;
                return partner.Count > 0 && partner.IsSubsetOf(Tokens(isIn ? i.Nmten : i.Nbten));
            })
            .Take(2).ToList();
        return hits.Count == 1 ? hits[0] : null;
    }

    private static readonly HashSet<string> CompanyWords =
    [
        "CONG", "TY", "CTY", "CT", "TNHH", "CP", "CO", "PHAN", "TM", "TMAI", "THUONG", "MAI", "VA", "DICH", "VU", "DV", "TMDV",
        "XAY", "DUNG", "XD", "NOI", "THAT", "NT", "MTV", "MOT", "THANH", "VIEN", "SX", "SAN", "XUAT", "DAU", "TU", "DT", "PHAT",
        "TRIEN", "PT", "KY", "THUAT", "KT", "HO", "KINH", "DOANH", "HKD", "CHI", "NHANH", "CN", "TAP", "DOAN", "VIET", "NAM", "VN"
    ];

    private static HashSet<string> Tokens(string? name) =>
        Regex.Split(AmisMasterExcelParser.Norm(name), "[^A-Z0-9]+").Where(t => t.Length > 1 && !CompanyWords.Contains(t)).ToHashSet();

    [GeneratedRegex(@"\b(?:HOA ?DON|HDON|HDGTGT|HD)\s*(?:S\s?O)?\s*[:.]?\s*0*(\d{1,8})\b")]
    private static partial Regex InvoiceNoRegex();
}
