using AmisAssistant.Server.Modules.AccountingFlow.Contracts;

namespace AmisAssistant.Server.Modules.AccountingFlow.Infrastructure;

public interface IStep5Repository
{
    Task<Step5PeriodSnapshotDto?> GetSnapshotAsync(string companyTaxCode, int month, int year, CancellationToken ct = default);
    Task SaveSnapshotAsync(Step5PeriodSnapshotDto snapshot, CancellationToken ct = default);
    Task<Step5EntryDto?> UpdateEntryAsync(
        string companyTaxCode,
        int month,
        int year,
        string entryId,
        Func<Step5EntryDto, Step5EntryDto> updater,
        CancellationToken ct = default);
}
