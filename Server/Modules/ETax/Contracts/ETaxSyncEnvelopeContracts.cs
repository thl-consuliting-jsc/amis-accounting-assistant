using System.Collections.Concurrent;

namespace AmisAssistant.Server.Modules.FdiEInvoice.Contracts;

public static class ETaxClientStreamKeys
{
    public const string Invoices = "invoices";
    public const string Declarations = "declarations";
    public const string PaymentVouchers = "payment_vouchers";
    public const string Suppliers = "suppliers";
    public const string SyncHistories = "sync_histories";
    public const string BankAccounts = "bank_accounts";
    public const string BankStatements = "bank_statements";
    public const string BankTransactions = "bank_transactions";
    public const string Contracts = "cflow_contracts";
    public const string ContractMilestones = "cflow_milestones";

    public static readonly string[] All =
    [
        Invoices,
        Declarations,
        PaymentVouchers,
        Suppliers,
        SyncHistories
    ];

    public static readonly string[] BankStreams =
    [
        BankAccounts,
        BankStatements,
        BankTransactions
    ];
}

public static class ETaxSyncOperations
{
    public const string Upsert = "UPSERT";
    public const string ReplaceStream = "REPLACE_STREAM";
}

/// <summary>
/// Phong bì dữ liệu có khóa phiên bản (minSchemaVersion) cho từng luồng dữ liệu PGlite máy khách.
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
    string CompressedPayloadBase64,
    string Operation = ETaxSyncOperations.Upsert,
    string? Revision = null);

/// <summary>
/// Bản ghi mục lục siêu nhẹ (~100 byte) lưu trên Server để trình duyệt máy khách biết
/// có gói dữ liệu mới nào cần kéo về PGlite (OPFS).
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
    DateTime? ExpiresAtUtc = null,
    string Operation = ETaxSyncOperations.Upsert,
    string? Revision = null);

public sealed record ETaxStreamRevisionDto(
    string StreamKey,
    int RowCount,
    string Revision);

public sealed record ETaxClientSyncStateDto(
    string TaxCode,
    int SchemaVersion,
    long LatestSequence,
    DateTime ServerTimeUtc,
    Dictionary<string, ETaxStreamRevisionDto> Streams);

public sealed record ETaxBootstrapResponseDto(
    int EnvelopeVersion,
    int MinSchemaVersion,
    string ModuleId,
    string CompanyTaxCode,
    long LatestSequence,
    DateTime CreatedAtUtc,
    string PayloadSha256,
    string CompressedPayloadBase64,
    Dictionary<string, ETaxStreamRevisionDto> Streams);

public interface IETaxClientSyncRelay
{
    long GetLatestSequence(string companyTaxCode);
    Task<ETaxSyncManifestEntry> PublishPackageAsync(ETaxSyncEnvelope envelope, CancellationToken ct = default);
    Task<IReadOnlyList<ETaxSyncManifestEntry>> GetPendingManifestAsync(string companyTaxCode, long afterSequence, CancellationToken ct = default);
    Task<ETaxSyncEnvelope?> PullStagingPackageAsync(string companyTaxCode, long sequenceNumber, CancellationToken ct = default);
    Task<bool> AcknowledgeAndPurgeStagingAsync(string companyTaxCode, long upToSequenceNumber, CancellationToken ct = default);
    Task<bool> AcknowledgeClientAsync(string companyTaxCode, string actorKey, long upToSequenceNumber, CancellationToken ct = default);
}

/// <summary>
/// Trạm trung chuyển gói Delta đa người dùng (giữ tối đa 64 gói gần nhất / công ty trong TTL 7 ngày
/// để nhiều kế toán cùng phụ trách 1 MST đều kéo được gói chênh lệch nhanh mà không xóa nhầm của nhau).
/// </summary>
public sealed class ZeroRetentionETaxSyncRelay : IETaxClientSyncRelay
{
    private static readonly TimeSpan StagingTtl = TimeSpan.FromDays(7);
    private const int MaxPackagesPerCompany = 64;
    private long _globalSeq;

    private readonly ConcurrentDictionary<string, List<ETaxSyncManifestEntry>> _manifests =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<(string TaxCode, long Seq), ETaxSyncEnvelope> _ephemeralStaging = new();
    private readonly ConcurrentDictionary<(string TaxCode, string Actor), long> _actorAcks = new();

    public long NextSequence() => Interlocked.Increment(ref _globalSeq);

    public long GetLatestSequence(string companyTaxCode)
    {
        var taxCode = FdiSuiteService.TaxCode(companyTaxCode);
        if (!_manifests.TryGetValue(taxCode, out var list))
            return 0;

        lock (list)
        {
            return list.Count == 0 ? 0 : list[^1].SequenceNumber;
        }
    }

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
            ExpiresAtUtc: expiresAt,
            Operation: normalized.Operation,
            Revision: normalized.Revision);

        var list = _manifests.GetOrAdd(taxCode, _ => new List<ETaxSyncManifestEntry>());
        List<long>? evictedSeqs = null;
        lock (list)
        {
            list.Add(entry);
            if (list.Count > MaxPackagesPerCompany)
            {
                int removeCount = list.Count - MaxPackagesPerCompany;
                evictedSeqs = list.Take(removeCount).Select(x => x.SequenceNumber).ToList();
                list.RemoveRange(0, removeCount);
            }
        }

        if (evictedSeqs != null)
        {
            foreach (var oldSeq in evictedSeqs)
            {
                _ephemeralStaging.TryRemove((taxCode, oldSeq), out _);
            }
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

    public Task<bool> AcknowledgeClientAsync(
        string companyTaxCode,
        string actorKey,
        long upToSequenceNumber,
        CancellationToken ct = default)
    {
        var taxCode = FdiSuiteService.TaxCode(companyTaxCode);
        var normalizedActor = string.IsNullOrWhiteSpace(actorKey) ? "anonymous" : actorKey.Trim();
        _actorAcks.AddOrUpdate(
            (taxCode, normalizedActor),
            upToSequenceNumber,
            (_, prev) => Math.Max(prev, upToSequenceNumber));
        PurgeExpiredStaging();
        return Task.FromResult(true);
    }

    public Task<bool> AcknowledgeAndPurgeStagingAsync(
        string companyTaxCode,
        long upToSequenceNumber,
        CancellationToken ct = default) =>
        AcknowledgeClientAsync(companyTaxCode, "legacy", upToSequenceNumber, ct);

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

        foreach (var kv in _manifests)
        {
            lock (kv.Value)
            {
                kv.Value.RemoveAll(m => m.CreatedAtUtc < cutoff);
            }
        }
    }
}
