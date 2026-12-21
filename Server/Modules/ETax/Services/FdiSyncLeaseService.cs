using System.Collections.Concurrent;

namespace AmisAssistant.Server.Modules.FdiEInvoice;

public sealed record FdiSyncLeaseInfo(
    string CompanyTaxCode,
    string HolderSub,
    string HolderEmail,
    string HolderName,
    Guid? RunId,
    DateTime AcquiredAtUtc,
    DateTime LastHeartbeatUtc,
    DateTime ExpiresAtUtc,
    bool IsExpired);

public sealed record FdiSyncLeaseAcquireResult(
    bool Acquired,
    bool TookOver,
    FdiSyncLeaseInfo? Lease);

/// <summary>
/// Điều phối phiên đồng bộ (leader lease có heartbeat &amp; timeout) theo từng MST / nhóm Drive:
/// - Khi nhiều tài khoản trong cùng nhóm đăng nhập cùng lúc, chỉ đúng 1 tài khoản thực hiện đồng bộ.
/// - Tài khoản giữ phiên được đánh dấu rõ để người khác không bắn đè.
/// - Nếu tài khoản đó thoát giữa chừng hoặc ngừng heartbeat quá thời gian TTL, người đăng nhập tiếp theo
///   sẽ tự động nhận lại phiên (takeover) để đảm bảo đủ dữ liệu.
/// </summary>
public sealed class FdiSyncLeaseService
{
    public static readonly TimeSpan DefaultLeaseTtl = TimeSpan.FromSeconds(90);

    private sealed class LeaseEntry
    {
        public string CompanyTaxCode { get; init; } = "";
        public string HolderSub { get; set; } = "";
        public string HolderEmail { get; set; } = "";
        public string HolderName { get; set; } = "";
        public Guid? RunId { get; set; }
        public DateTime AcquiredAtUtc { get; set; }
        public DateTime LastHeartbeatUtc { get; set; }
        public DateTime ExpiresAtUtc { get; set; }
    }

    private readonly ConcurrentDictionary<string, LeaseEntry> _leases = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private readonly Func<DateTime> _utcNow;
    private readonly TimeSpan _ttl;

    public FdiSyncLeaseService() : this(() => DateTime.UtcNow, DefaultLeaseTtl) { }

    public FdiSyncLeaseService(Func<DateTime> utcNow, TimeSpan ttl)
    {
        _utcNow = utcNow;
        _ttl = ttl;
    }

    public FdiSyncLeaseInfo? GetActiveLease(string taxCode)
    {
        var key = NormalizeTaxCode(taxCode);
        var now = _utcNow();
        lock (_gate)
        {
            if (!_leases.TryGetValue(key, out var entry)) return null;
            if (now >= entry.ExpiresAtUtc) return null;
            return ToInfo(entry, now);
        }
    }

    public FdiSyncLeaseAcquireResult TryAcquire(
        string taxCode,
        string holderSub,
        string holderEmail,
        string holderName,
        Guid? runId = null)
    {
        var key = NormalizeTaxCode(taxCode);
        var sub = (holderSub ?? "").Trim();
        var email = string.IsNullOrWhiteSpace(holderEmail) ? sub : holderEmail.Trim();
        var name = string.IsNullOrWhiteSpace(holderName) ? email : holderName.Trim();
        var now = _utcNow();

        lock (_gate)
        {
            if (_leases.TryGetValue(key, out var existing))
            {
                bool expired = now >= existing.ExpiresAtUtc;
                bool sameHolder = string.Equals(existing.HolderSub, sub, StringComparison.OrdinalIgnoreCase);
                if (!expired && !sameHolder)
                {
                    return new FdiSyncLeaseAcquireResult(false, false, ToInfo(existing, now));
                }

                bool tookOver = expired && !sameHolder;
                existing.HolderSub = sub;
                existing.HolderEmail = email;
                existing.HolderName = name;
                existing.RunId = runId ?? (sameHolder ? existing.RunId : null);
                if (!sameHolder || expired) existing.AcquiredAtUtc = now;
                existing.LastHeartbeatUtc = now;
                existing.ExpiresAtUtc = now.Add(_ttl);
                return new FdiSyncLeaseAcquireResult(true, tookOver, ToInfo(existing, now));
            }

            var created = new LeaseEntry
            {
                CompanyTaxCode = key,
                HolderSub = sub,
                HolderEmail = email,
                HolderName = name,
                RunId = runId,
                AcquiredAtUtc = now,
                LastHeartbeatUtc = now,
                ExpiresAtUtc = now.Add(_ttl)
            };
            _leases[key] = created;
            return new FdiSyncLeaseAcquireResult(true, false, ToInfo(created, now));
        }
    }

    public FdiSyncLeaseAcquireResult Heartbeat(
        string taxCode,
        string holderSub,
        string holderEmail,
        string holderName,
        Guid? runId = null)
    {
        var key = NormalizeTaxCode(taxCode);
        var sub = (holderSub ?? "").Trim();
        var now = _utcNow();

        lock (_gate)
        {
            if (!_leases.TryGetValue(key, out var existing) || now >= existing.ExpiresAtUtc)
            {
                return new FdiSyncLeaseAcquireResult(false, false, null);
            }

            if (!string.Equals(existing.HolderSub, sub, StringComparison.OrdinalIgnoreCase))
            {
                return new FdiSyncLeaseAcquireResult(false, false, ToInfo(existing, now));
            }

            existing.LastHeartbeatUtc = now;
            existing.ExpiresAtUtc = now.Add(_ttl);
            if (!string.IsNullOrWhiteSpace(holderEmail)) existing.HolderEmail = holderEmail.Trim();
            if (!string.IsNullOrWhiteSpace(holderName)) existing.HolderName = holderName.Trim();
            if (runId.HasValue) existing.RunId = runId;
            return new FdiSyncLeaseAcquireResult(true, false, ToInfo(existing, now));
        }
    }

    public void AttachRunId(string taxCode, Guid runId)
    {
        var key = NormalizeTaxCode(taxCode);
        var now = _utcNow();
        lock (_gate)
        {
            if (_leases.TryGetValue(key, out var existing))
            {
                existing.RunId = runId;
                existing.LastHeartbeatUtc = now;
                existing.ExpiresAtUtc = now.Add(_ttl);
            }
        }
    }

    public bool Release(string taxCode, string holderSub)
    {
        var key = NormalizeTaxCode(taxCode);
        var sub = (holderSub ?? "").Trim();
        lock (_gate)
        {
            if (!_leases.TryGetValue(key, out var existing)) return false;
            if (!string.Equals(existing.HolderSub, sub, StringComparison.OrdinalIgnoreCase)) return false;
            return _leases.TryRemove(key, out _);
        }
    }

    public void ClearRun(string taxCode, Guid? runId = null)
    {
        var key = NormalizeTaxCode(taxCode);
        lock (_gate)
        {
            if (!_leases.TryGetValue(key, out var existing)) return;
            if (runId == null || existing.RunId == runId)
                _leases.TryRemove(key, out _);
        }
    }

    private static string NormalizeTaxCode(string taxCode) => (taxCode ?? "").Trim().ToUpperInvariant();

    private static FdiSyncLeaseInfo ToInfo(LeaseEntry e, DateTime now) => new(
        e.CompanyTaxCode,
        e.HolderSub,
        e.HolderEmail,
        e.HolderName,
        e.RunId,
        e.AcquiredAtUtc,
        e.LastHeartbeatUtc,
        e.ExpiresAtUtc,
        now >= e.ExpiresAtUtc);
}
