using System.Text.RegularExpressions;
using AmisAssistant.Server.Modules.AccountingFlow.Contracts;
using AmisAssistant.Server.Modules.AccountingFlow.Infrastructure;
using AmisAssistant.Server.Modules.MasterDataV2.Application;

namespace AmisAssistant.Server.Modules.AccountingFlow.Application;

/// <summary>
/// Nhớ câu trả lời theo đối tác để lần sau tự điền. Chỉ học từ câu do người dùng chọn, không học từ câu web tự điền,
/// nên người dùng đổi câu trả lời thì những khoản web đã tự điền cũng được tính lại.
/// </summary>
public static class AnswerMemory
{
    /// <summary>Số tháng trước đó còn được nhớ.</summary>
    public const int Months = 12;
    /// <summary>Số khoản phải được trả lời giống nhau thì web mới tự điền.</summary>
    public const int MinTimes = 2;

    /// <summary>Ngân hàng hay chèn khoảng trắng vào giữa tên, nên chỉ so chữ và số.</summary>
    public static (bool IsIn, string Name) PartnerKey(Step5EntryDto e) =>
        (e.SourceType == Step5SourceType.BankIn, Regex.Replace(AmisMasterExcelParser.Norm(e.PartnerName), "[^A-Z0-9]+", ""));

    public static bool Locked(Step5PeriodSnapshotDto? snap) =>
        snap?.Approval?.Status is PeriodApprovalStatus.Approved or PeriodApprovalStatus.Submitted;

    /// <summary>Đọc các tháng từ <paramref name="from"/> đến <paramref name="to"/>, bỏ tháng chưa phân loại.</summary>
    public static async Task<Dictionary<DateTime, Step5PeriodSnapshotDto>> LoadAsync(IStep5Repository repo, string mst, DateTime from, DateTime to, CancellationToken ct)
    {
        var result = new Dictionary<DateTime, Step5PeriodSnapshotDto>();
        for (var m = from; m <= to; m = m.AddMonths(1))
            if (await repo.GetSnapshotAsync(mst, m.Month, m.Year, ct) is { } snap) result[m] = snap;
        return result;
    }

    /// <summary>Tính lại các câu tự điền của một tháng. Trả về mã những dòng đã đổi.</summary>
    public static HashSet<string> Fill(List<Step5EntryDto> entries, IEnumerable<Step5EntryDto> earlier)
    {
        var known = earlier.Concat(entries)
            .Where(e => e.CustomerAnswer.Length > 0 && !e.AutoAnswered && e.CustomerAnswer != MonthOverviewService.AskAccountant)
            .GroupBy(PartnerKey)
            // Đối tác từng có hai câu trả lời khác nhau thì vẫn hỏi, không đoán.
            .Where(g => g.Key.Name.Length > 0 && g.Count() >= MinTimes && g.Select(e => e.CustomerAnswer).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
            .ToDictionary(g => g.Key, g => g.First().CustomerAnswer);

        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            if (!MonthOverviewService.IsQuestion(e) || e.AutoFillOff || (e.CustomerAnswer.Length > 0 && !e.AutoAnswered)) continue;
            var answer = known.GetValueOrDefault(PartnerKey(e), "");
            // Nội dung chuyển khoản lần này nói khác thì để người dùng chọn.
            if (answer.Length > 0 && MonthOverviewService.GuessAnswer(e) is { Length: > 0 } guess && guess != answer) answer = "";
            if (answer == e.CustomerAnswer) continue;
            entries[i] = MonthOverviewService.WithAnswer(e, answer, auto: answer.Length > 0);
            changed.Add(e.EntryId);
        }
        return changed;
    }
}
