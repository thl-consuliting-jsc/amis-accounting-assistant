using AmisAssistant.Server.Modules.AccountingFlow.Contracts;

namespace AmisAssistant.Server.Modules.AccountingFlow.Infrastructure;

public interface IStep5Repository
{
    Task<Step5PeriodSnapshotDto?> GetSnapshotAsync(string companyTaxCode, int month, int year, CancellationToken ct = default);
    Task SaveSnapshotAsync(Step5PeriodSnapshotDto snapshot, CancellationToken ct = default);

    /// <summary>Đọc bản mới nhất, sửa và ghi trong một lần khóa. Trả null từ updater để không ghi gì.</summary>
    Task<Step5PeriodSnapshotDto?> UpdateSnapshotAsync(
        string companyTaxCode,
        int month,
        int year,
        Func<Step5PeriodSnapshotDto?, Step5PeriodSnapshotDto?> updater,
        CancellationToken ct = default);

    async Task<Step5EntryDto?> UpdateEntryAsync(
        string companyTaxCode,
        int month,
        int year,
        string entryId,
        Func<Step5EntryDto, Step5EntryDto> updater,
        CancellationToken ct = default)
    {
        Step5EntryDto? updated = null;
        await UpdateSnapshotAsync(companyTaxCode, month, year, snap =>
        {
            var idx = snap?.Entries.FindIndex(e => e.EntryId.Equals(entryId, StringComparison.OrdinalIgnoreCase)) ?? -1;
            if (idx < 0) return null;
            updated = updater(snap!.Entries[idx]);
            snap.Entries[idx] = updated;
            return snap with { Summary = LocalJsonStep5Repository.RecomputeSummary(snap.Entries, snap.MissingInvoices.Count) };
        }, ct);
        return updated;
    }
}
