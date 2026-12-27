using AmisAssistant.Server.Modules.MasterDataV2.Application;
using AmisAssistant.Server.Modules.MasterDataV2.Contracts;

namespace AmisAssistant.Server.Modules.MasterDataV2.Infrastructure;

public sealed record MasterUpsertStats(int Inserted, int Updated, int PromotedFromPending, int TotalAfterImport);

public interface IMasterDataRepository
{
    Task<MasterSnapshotDto> GetSnapshotAsync(string companyTaxCode, CancellationToken ct = default);
    Task<MasterUpsertStats> ApplyImportAsync(string companyTaxCode, ParsedMasterImport parsed, CancellationToken ct = default);
    Task<MasterPartnerDto> UpsertPartnerAsync(string companyTaxCode, UpsertPartnerRequest req, CancellationToken ct = default);
    Task<MasterProjectDto> UpsertProjectAsync(string companyTaxCode, UpsertProjectRequest req, CancellationToken ct = default);
    Task<MasterAccountingRuleDto> UpsertRuleAsync(string companyTaxCode, UpsertRuleRequest req, CancellationToken ct = default);
    Task<bool> DeleteRuleAsync(string companyTaxCode, string ruleCode, CancellationToken ct = default);
    Task<int> SeedDefaultRulesAsync(string companyTaxCode, CancellationToken ct = default);
    Task<(List<MasterPartnerDto> Partners, List<MasterProjectDto> Projects)> GetPendingDeltasAsync(
        string companyTaxCode,
        IReadOnlyCollection<string>? partnerCodes = null,
        IReadOnlyCollection<string>? projectCodes = null,
        DateTime? before = null,
        CancellationToken ct = default);
    Task<ConfirmAmisDeltaResultDto> ConfirmPendingDeltasAsync(
        string companyTaxCode,
        string period,
        string confirmedBy,
        IReadOnlyCollection<string>? partnerCodes,
        IReadOnlyCollection<string>? projectCodes,
        string? driveFileName,
        bool driveArchived,
        DateTime? before = null,
        CancellationToken ct = default);
}

/// <summary>Quy tắc nhận trùng dùng chung cho kho JSON và PostgreSQL.</summary>
internal static class MasterMatching
{
    /// <summary>
    /// Tìm đối tượng đã có cho một dòng nhập từ AMIS. Khớp theo mã trước. Theo MST chỉ khớp với mục web tự tạo đang chờ,
    /// vì trên AMIS nhiều mã có thể dùng chung một MST (chi nhánh, kho).
    /// </summary>
    public static int FindImported(List<MasterPartnerDto> partners, MasterPartnerDto item)
    {
        bool SameKind(MasterPartnerDto x) => x.Kind.Equals(item.Kind, StringComparison.OrdinalIgnoreCase);
        var byCode = partners.FindIndex(x => SameKind(x) && x.AmisCode.Equals(item.AmisCode, StringComparison.OrdinalIgnoreCase));
        if (byCode >= 0 || string.IsNullOrWhiteSpace(item.TaxCodeOrIdentity)) return byCode;
        return partners.FindIndex(x => SameKind(x) && x.SyncStatus == MasterSyncStatus.PendingAmis &&
            x.TaxCodeOrIdentity.Equals(item.TaxCodeOrIdentity, StringComparison.OrdinalIgnoreCase));
    }

    public static void WarnSharedTaxCodes(List<MasterPartnerDto> partners, ParsedMasterImport parsed)
    {
        var kind = parsed.Partners.FirstOrDefault()?.Kind;
        var touched = parsed.Partners.Select(p => p.TaxCodeOrIdentity).Where(t => t.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var shared = partners.Where(p => p.Kind == kind && touched.Contains(p.TaxCodeOrIdentity))
            .GroupBy(p => p.TaxCodeOrIdentity, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToList();
        parsed.Warnings.AddRange(shared.Take(10).Select(g => $"MST {g.Key} có nhiều mã: {string.Join(", ", g.Select(p => p.AmisCode))}"));
        if (shared.Count > 10) parsed.Warnings.Add($"Và {shared.Count - 10} MST khác có nhiều mã.");
    }

    public static void EnsureNewPartner(List<MasterPartnerDto> partners, string kind, string code, string tax)
    {
        var old = partners.FirstOrDefault(x => x.Kind == kind && (x.AmisCode.Equals(code, StringComparison.OrdinalIgnoreCase) ||
            (tax.Length > 0 && x.TaxCodeOrIdentity.Equals(tax, StringComparison.OrdinalIgnoreCase))));
        if (old != null) throw new InvalidOperationException($"Đã có đối tượng {old.AmisCode} · {old.Name}, không thêm trùng.");
    }

    public static void EnsureNewProject(List<MasterProjectDto> projects, string code)
    {
        var old = projects.FirstOrDefault(x => x.ProjectCode.Equals(code, StringComparison.OrdinalIgnoreCase));
        if (old != null) throw new InvalidOperationException($"Đã có công trình {old.ProjectCode} · {old.ProjectName}, không thêm trùng.");
    }

    public static void EnsureNewRule(List<MasterAccountingRuleDto> rules, string code)
    {
        var old = rules.FirstOrDefault(x => x.RuleCode.Equals(code, StringComparison.OrdinalIgnoreCase));
        if (old != null) throw new InvalidOperationException($"Đã có quy tắc {old.RuleCode} · {old.TransactionName}. Hãy bấm Sửa ở dòng đó.");
    }

    public static bool InDelta(DateTime updatedAtUtc, DateTime? before) =>
        before == null || updatedAtUtc <= before.Value.ToUniversalTime();
}
