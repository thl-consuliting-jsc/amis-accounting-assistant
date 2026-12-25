using System.Text.Json;
using AmisAssistant.Server.Modules.AccountingFlow.Contracts;

namespace AmisAssistant.Server.Modules.AccountingFlow.Infrastructure;

public sealed class LocalJsonStep5Repository : IStep5Repository
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private readonly string _filePath;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private sealed class StoreRoot
    {
        public Dictionary<string, Step5PeriodSnapshotDto> Periods { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public LocalJsonStep5Repository(string? filePath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath)
            ? Path.Combine(AppContext.BaseDirectory, "Data", "accounting_flow_step5.json")
            : filePath;
    }

    private static string Key(string taxCode, int month, int year) => $"{taxCode.Trim()}|{year:D4}-{month:D2}";

    private async Task<StoreRoot> LoadAsync(CancellationToken ct)
    {
        if (!File.Exists(_filePath)) return new StoreRoot();
        var json = await File.ReadAllTextAsync(_filePath, ct);
        return string.IsNullOrWhiteSpace(json)
            ? new StoreRoot()
            : JsonSerializer.Deserialize<StoreRoot>(json, JsonOpts) ?? new StoreRoot();
    }

    private async Task SaveRootAsync(StoreRoot root, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        var tmp = _filePath + ".tmp";
        await File.WriteAllTextAsync(tmp, JsonSerializer.Serialize(root, JsonOpts), ct);
        File.Move(tmp, _filePath, overwrite: true);
    }

    public async Task<Step5PeriodSnapshotDto?> GetSnapshotAsync(string companyTaxCode, int month, int year, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var root = await LoadAsync(ct);
            return root.Periods.TryGetValue(Key(companyTaxCode, month, year), out var snap) ? snap : null;
        }
        finally { _gate.Release(); }
    }

    public async Task SaveSnapshotAsync(Step5PeriodSnapshotDto snapshot, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var root = await LoadAsync(ct);
            root.Periods[Key(snapshot.CompanyTaxCode, snapshot.Month, snapshot.Year)] = snapshot;
            await SaveRootAsync(root, ct);
        }
        finally { _gate.Release(); }
    }

    public async Task<Step5EntryDto?> UpdateEntryAsync(
        string companyTaxCode,
        int month,
        int year,
        string entryId,
        Func<Step5EntryDto, Step5EntryDto> updater,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var root = await LoadAsync(ct);
            var key = Key(companyTaxCode, month, year);
            if (!root.Periods.TryGetValue(key, out var snap)) return null;

            var idx = snap.Entries.FindIndex(e => e.EntryId.Equals(entryId, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return null;

            var updated = updater(snap.Entries[idx]);
            snap.Entries[idx] = updated;
            var newSummary = RecomputeSummary(snap.Entries, snap.MissingInvoices.Count);
            root.Periods[key] = snap with { Summary = newSummary };
            await SaveRootAsync(root, ct);
            return updated;
        }
        finally { _gate.Release(); }
    }

    public static Step5SummaryDto RecomputeSummary(IReadOnlyList<Step5EntryDto> entries, int missingInvoicesCount) =>
        new(
            TotalEntries: entries.Count,
            AutoMatchedCount: entries.Count(e => e.Status == Step5EntryStatus.AutoMatched),
            NeedsReviewCount: entries.Count(e => e.Status == Step5EntryStatus.NeedsReview),
            ManuallyEditedCount: entries.Count(e => e.Status == Step5EntryStatus.ManuallyEdited),
            BlockedCount: entries.Count(e => e.Status == Step5EntryStatus.Blocked),
            MissingInvoicesCount: missingInvoicesCount,
            TotalPurchaseAmount: entries.Where(e => e.SourceType == Step5SourceType.InvoicePurchase && !e.ExcludeFromAmis).Sum(e => e.TotalAmount),
            TotalSoldAmount: entries.Where(e => e.SourceType == Step5SourceType.InvoiceSold && !e.ExcludeFromAmis).Sum(e => e.TotalAmount),
            TotalBankIn: entries.Where(e => e.SourceType == Step5SourceType.BankIn).Sum(e => e.TotalAmount),
            TotalBankOut: entries.Where(e => e.SourceType == Step5SourceType.BankOut).Sum(e => e.TotalAmount),
            SharedVatPoolAmount: entries.Where(e => e.SourceType == Step5SourceType.InvoicePurchase && e.IsSharedVat && !e.ExcludeFromAmis).Sum(e => e.VatAmount));
}
