using AmisAssistant.Server.Modules.AccountingFlow.Contracts;
using AmisAssistant.Server.Modules.MasterDataV2.Contracts;

namespace AmisAssistant.Server.Modules.AccountingFlow.Application;

/// <summary>Bảng lương của tháng thành các bút toán cuối tháng, giống cách kế toán đang ghi trong sổ nhật ký chung.</summary>
public static class PayrollPosting
{
    public const string NotePrefix = "Bảng lương: ";
    public const string Prefix = "PAYROLL:";
    private const string ContractorReason =
        "Người làm khoán, hãy chọn công trình. Nếu đã ghi theo hợp đồng khoán thì sửa TK Nợ thành KHT để bỏ dòng này";

    public static string KeyOf(PayrollPerson p) => First(p.TaxCode, p.Code, p.Name);

    public static List<Step5EntryDto> Build(PayrollMonth payroll, MasterSnapshotDto master, int month, int year, DateTime now,
        Func<PayrollPerson, (string Code, bool Pending)>? partnerOf = null)
    {
        var end = new DateTime(year, month, DateTime.DaysInMonth(year, month)).ToString("yyyy-MM-dd");
        var period = $"tháng {month:D2}/{year}";
        var cost = CostAccount(master);
        var staff = payroll.People.Where(p => !p.Contractor).ToList();
        var entries = new List<Step5EntryDto>();

        void Add(string id, string text, string debit, string credit, decimal amount, string rule, string reason, PayrollPerson? person = null)
        {
            amount = Math.Round(amount, 0, MidpointRounding.AwayFromZero);
            if (amount <= 0m) return;
            var (code, pending) = person != null && partnerOf != null ? partnerOf(person) : ("", false);
            entries.Add(new Step5EntryDto(
                EntryId: Prefix + id, SourceType: Step5SourceType.Payroll, SourceId: payroll.FileName, DocDate: end,
                DocNumber: $"BL-T{month:D2}.{year}", Description: text, PartnerTaxCode: person?.TaxCode ?? "", PartnerName: person?.Name ?? "",
                PartnerCode: code, PartnerPendingAmis: pending, ProjectCode: "", ProjectName: "",
                DebitAccount: debit, CreditAccount: credit, VatAccount: "", PreTaxAmount: amount, VatAmount: 0m, TotalAmount: amount,
                AmisVoucherType: "Chứng từ NVK", MatchedRuleCode: rule, MatchOrigin: "BUILTIN",
                Status: reason.Length == 0 ? Step5EntryStatus.AutoMatched : Step5EntryStatus.NeedsReview, ReviewReason: reason, UpdatedAtUtc: now,
                CostBucket: debit.StartsWith("154", StringComparison.Ordinal) ? "LABOR_1542" : debit.StartsWith("642", StringComparison.Ordinal) ? "OPEX_6422" : "NONE"));
        }

        var (gross, pit, deducted) = (staff.Sum(p => p.Gross), staff.Sum(p => p.Pit), staff.Sum(p => p.Insurance));
        // Tổng thu nhập trừ bảo hiểm và thuế phải ra số thực lĩnh. Lệch là web đọc nhầm cột hoặc bảng lương sai.
        var gap = staff.Count > 0 && staff.All(p => p.Net.HasValue) ? gross - deducted - pit - staff.Sum(p => p.Net!.Value) : 0m;
        var mismatch = Math.Abs(gap) > 1000m ? $"Tổng thu nhập trừ bảo hiểm và thuế lệch {gap:#,##0} so với số thực lĩnh trên bảng lương" : "";
        Add("LUONG", $"Lương phải trả nhân viên {period}", cost, "334", gross, "LUONG", mismatch);
        Add("TNCN", $"Thuế TNCN phải khấu trừ vào lương nhân viên {period}", "334", "3335", pit, "LUONG_TNCN", mismatch);

        var insuranceGap = payroll.Employee is { } e && payroll.People.Count > 0 && Math.Abs(e.Total - deducted) > 1000m
            ? $"Bảng BHXH trừ {e.Total:#,##0} nhưng bảng lương trừ {deducted:#,##0}" : "";
        void Insurance(string id, string text, string debit, PayrollInsurance? part)
        {
            if (part == null) return;
            foreach (var (account, amount) in new[] { ("3383", part.Bhxh), ("3384", part.Bhyt), ("3385", part.Bhtn), ("3382", part.Union) })
                Add($"{id}:{account}", $"{text} {period}", debit, account, amount, "LUONG_BH", insuranceGap);
        }
        Insurance("BHNLD", "BHXH khấu trừ vào lương người lao động", "334", payroll.Employee);
        Insurance("BHDN", "BHXH tính vào chi phí doanh nghiệp", cost, payroll.Employer);

        foreach (var group in payroll.People.Where(p => p.Contractor)
                     .GroupBy(KeyOf, StringComparer.OrdinalIgnoreCase))
        {
            var p = group.First();
            Add($"KHOAN:{group.Key}", $"Chi phí giao khoán cho {p.Name} {period}", "1542", "331", group.Sum(x => x.Gross), "KHOAN", ContractorReason, p);
            Add($"KHOAN:{group.Key}:TNCN", $"Thuế TNCN khấu trừ của {p.Name} {period}", "331", "3335", group.Sum(x => x.Pit), "KHOAN_TNCN", ContractorReason, p);
        }
        return entries;
    }

    /// <summary>Việc còn thiếu của bảng lương, rỗng nếu đủ.</summary>
    public static string NoteFor(PayrollMonth payroll, int month)
    {
        if (payroll.Problem.Length > 0) return $"{NotePrefix}{payroll.Problem}.";
        var deducted = payroll.People.Sum(p => p.Insurance);
        if (payroll.People.Count == 0) return $"{NotePrefix}mới có bảng BHXH, chưa có bảng lương tháng {month}.";
        return deducted > 0m && (payroll.Employee is not { Total: > 0m } || payroll.Employer is not { Total: > 0m })
            ? $"{NotePrefix}có trừ bảo hiểm {deducted:#,##0} đ nhưng chưa thấy bảng tính BHXH đủ phần người lao động và phần công ty, nên chưa hạch toán đủ BHXH."
            : "";
    }

    /// <summary>Tài khoản chi phí lương công ty đang dùng: theo sổ cũ, rồi quy tắc riêng, rồi quy tắc mẫu.</summary>
    private static string CostAccount(MasterSnapshotDto master)
    {
        static bool Salary(string debit, string credit) => debit.StartsWith("642", StringComparison.Ordinal) && credit.StartsWith("334", StringComparison.Ordinal);
        return First(
            master.LedgerHints.Where(h => Salary(h.DebitAccount, h.CreditAccount)).MaxBy(h => h.Occurrences)?.DebitAccount,
            master.Rules.Where(r => r.IsActive && Salary(r.DebitAccount, r.CreditAccount)).OrderBy(r => r.IsTemplate).FirstOrDefault()?.DebitAccount,
            "6422");
    }

    private static string First(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim() ?? "";
}
