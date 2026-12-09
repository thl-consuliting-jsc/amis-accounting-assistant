using System.Collections.Concurrent;

namespace AmisAssistant.Server.Modules.FdiEInvoice.Contracts;

/// <summary>
/// Phong bì dữ liệu có khóa phiên bản (minSchemaVersion) khi Server cào Thuế
/// đẩy sang Google Drive khách hàng hoặc Hòm thư tạm TTL 7 ngày.
/// </summary>
public sealed record ETaxSyncEnvelope(
    int EnvelopeVersion,
    int MinSchemaVersion,
    string ModuleId,
    string CompanyTaxCode,
    string StreamKey,
    long SequenceNumber,
    DateTime CreatedAtUtc,
    string PayloadSha256,
    int RowCount,
    string CompressedPayloadBase64);

/// <summary>
/// Bản ghi mục lục siêu nhẹ (~100 byte) lưu trên Server để trình duyệt máy khách biết
/// có gói dữ liệu mới nào cần kéo về PGlite (OPFS) và thư mục Documents.
/// </summary>
public sealed record ETaxSyncManifestEntry(
    long SequenceNumber,
    string CompanyTaxCode,
    string StreamKey,
    int MinSchemaVersion,
    string DeliveryChannel, // GOOGLE_DRIVE | TTL_STAGING
    string ExternalFileId,
    string PayloadSha256,
    int RowCount,
    DateTime CreatedAtUtc,
    DateTime? ExpiresAtUtc = null);

public interface IETaxClientSyncRelay
{
    Task<ETaxSyncManifestEntry> PublishPackageAsync(ETaxSyncEnvelope envelope, CancellationToken ct = default);
    Task<IReadOnlyList<ETaxSyncManifestEntry>> GetPendingManifestAsync(string companyTaxCode, long afterSequence, CancellationToken ct = default);
    Task<ETaxSyncEnvelope?> PullStagingPackageAsync(string companyTaxCode, long sequenceNumber, CancellationToken ct = default);
    Task<bool> AcknowledgeAndPurgeStagingAsync(string companyTaxCode, long upToSequenceNumber, CancellationToken ct = default);
}

/// <summary>
/// Trạm trung chuyển mặc định có cơ chế Tự Xóa (Zero-Retention / TTL 7 ngày):
/// Ngay khi trình duyệt máy khách báo ACK đã lưu vào PGlite/Documents hoặc đẩy lên Google Drive xong,
/// gói dữ liệu tạm trên Server được giải phóng ngay để Server không bị phình to.
/// </summary>
public sealed class ZeroRetentionETaxSyncRelay : IETaxClientSyncRelay
{
    private static readonly TimeSpan StagingTtl = TimeSpan.FromDays(7);
    private long _globalSeq;

    private readonly ConcurrentDictionary<string, List<ETaxSyncManifestEntry>> _manifests =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<(string TaxCode, long Seq), ETaxSyncEnvelope> _ephemeralStaging = new();

    public long NextSequence() => Interlocked.Increment(ref _globalSeq);

    public Task<ETaxSyncManifestEntry> PublishPackageAsync(ETaxSyncEnvelope envelope, CancellationToken ct = default)
    {
        PurgeExpiredStaging();

        var taxCode = FdiSuiteService.TaxCode(envelope.CompanyTaxCode);
        var seq = envelope.SequenceNumber > 0 ? envelope.SequenceNumber : NextSequence();
        var normalized = envelope with { CompanyTaxCode = taxCode, SequenceNumber = seq };
        var expiresAt = DateTime.UtcNow.Add(StagingTtl);

        _ephemeralStaging[(taxCode, seq)] = normalized;

        var entry = new ETaxSyncManifestEntry(
            SequenceNumber: seq,
            CompanyTaxCode: taxCode,
            StreamKey: normalized.StreamKey,
            MinSchemaVersion: normalized.MinSchemaVersion,
            DeliveryChannel: "TTL_STAGING",
            ExternalFileId: $"staging:{taxCode}:{seq}",
            PayloadSha256: normalized.PayloadSha256,
            RowCount: normalized.RowCount,
            CreatedAtUtc: normalized.CreatedAtUtc,
            ExpiresAtUtc: expiresAt);

        var list = _manifests.GetOrAdd(taxCode, _ => new List<ETaxSyncManifestEntry>());
        lock (list)
        {
            list.Add(entry);
        }

        return Task.FromResult(entry);
    }

    public Task<IReadOnlyList<ETaxSyncManifestEntry>> GetPendingManifestAsync(
        string companyTaxCode,
        long afterSequence,
        CancellationToken ct = default)
    {
        PurgeExpiredStaging();
        var taxCode = FdiSuiteService.TaxCode(companyTaxCode);
        if (!_manifests.TryGetValue(taxCode, out var list))
            return Task.FromResult<IReadOnlyList<ETaxSyncManifestEntry>>(Array.Empty<ETaxSyncManifestEntry>());

        lock (list)
        {
            var result = list
                .Where(x => x.SequenceNumber > afterSequence)
                .OrderBy(x => x.SequenceNumber)
                .ToList();
            return Task.FromResult<IReadOnlyList<ETaxSyncManifestEntry>>(result);
        }
    }

    public Task<ETaxSyncEnvelope?> PullStagingPackageAsync(
        string companyTaxCode,
        long sequenceNumber,
        CancellationToken ct = default)
    {
        PurgeExpiredStaging();
        var taxCode = FdiSuiteService.TaxCode(companyTaxCode);
        _ephemeralStaging.TryGetValue((taxCode, sequenceNumber), out var envelope);
        return Task.FromResult(envelope);
    }

    public Task<bool> AcknowledgeAndPurgeStagingAsync(
        string companyTaxCode,
        long upToSequenceNumber,
        CancellationToken ct = default)
    {
        var taxCode = FdiSuiteService.TaxCode(companyTaxCode);
        var keysToRemove = _ephemeralStaging.Keys
            .Where(k => k.TaxCode.Equals(taxCode, StringComparison.OrdinalIgnoreCase) && k.Seq <= upToSequenceNumber)
            .ToList();

        var removedAny = false;
        foreach (var key in keysToRemove)
        {
            removedAny |= _ephemeralStaging.TryRemove(key, out _);
        }

        return Task.FromResult(removedAny);
    }

    private void PurgeExpiredStaging()
    {
        var cutoff = DateTime.UtcNow - StagingTtl;
        foreach (var kv in _ephemeralStaging)
        {
            if (kv.Value.CreatedAtUtc < cutoff)
            {
                _ephemeralStaging.TryRemove(kv.Key, out _);
            }
        }
    }
}
