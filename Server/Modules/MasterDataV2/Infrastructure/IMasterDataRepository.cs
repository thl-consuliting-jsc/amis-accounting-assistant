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
    Task<int> SeedDefaultRulesAsync(string companyTaxCode, CancellationToken ct = default);
    Task<(List<MasterPartnerDto> Partners, List<MasterProjectDto> Projects)> GetPendingDeltasAsync(
        string companyTaxCode,
        IReadOnlyCollection<string>? partnerCodes = null,
        IReadOnlyCollection<string>? projectCodes = null,
        CancellationToken ct = default);
    Task<ConfirmAmisDeltaResultDto> ConfirmPendingDeltasAsync(
        string companyTaxCode,
        string period,
        string confirmedBy,
        IReadOnlyCollection<string>? partnerCodes,
        IReadOnlyCollection<string>? projectCodes,
        string? driveFileName,
        bool driveArchived,
        CancellationToken ct = default);
}
