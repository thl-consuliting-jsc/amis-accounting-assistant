using System.Collections.Concurrent;

namespace AmisAssistant.Server.Modules.FdiEInvoice;

/// <summary>
/// Khóa điều phối theo từng doanh nghiệp (MST) dùng chung giữa Lịch đồng bộ tự động và Đồng bộ GDT thủ công,
/// đảm bảo các công ty khác nhau chạy song song trên nhiều luồng nhưng cùng 1 MST không bao giờ bị bắn đè 2 luồng gây HTTP 429.
/// </summary>
public sealed class FdiCompanySyncGate
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _activeOwners = new(StringComparer.OrdinalIgnoreCase);

    public bool IsBusy(string taxCode) =>
        _activeOwners.ContainsKey(FdiSuiteService.TaxCode(taxCode));

    public string? GetActiveOwner(string taxCode) =>
        _activeOwners.TryGetValue(FdiSuiteService.TaxCode(taxCode), out var owner) ? owner : null;

    public async Task<IDisposable> AcquireAsync(string taxCode, string owner, CancellationToken ct = default)
    {
        string norm = FdiSuiteService.TaxCode(taxCode);
        var sem = _locks.GetOrAdd(norm, _ => new SemaphoreSlim(1, 1));
        await sem.WaitAsync(ct);
        _activeOwners[norm] = owner;
        return new Releaser(norm, sem, _activeOwners);
    }

    public IDisposable? TryAcquireImmediate(string taxCode, string owner)
    {
        string norm = FdiSuiteService.TaxCode(taxCode);
        var sem = _locks.GetOrAdd(norm, _ => new SemaphoreSlim(1, 1));
        if (!sem.Wait(0)) return null;
        _activeOwners[norm] = owner;
        return new Releaser(norm, sem, _activeOwners);
    }

    private sealed class Releaser : IDisposable
    {
        private readonly string _taxCode;
        private readonly SemaphoreSlim _sem;
        private readonly ConcurrentDictionary<string, string> _owners;
        private int _disposed;

        public Releaser(string taxCode, SemaphoreSlim sem, ConcurrentDictionary<string, string> owners)
        {
            _taxCode = taxCode;
            _sem = sem;
            _owners = owners;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _owners.TryRemove(_taxCode, out _);
            _sem.Release();
        }
    }
}
