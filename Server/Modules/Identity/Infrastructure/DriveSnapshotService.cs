using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AmisAssistant.Server.Modules.FdiEInvoice.Contracts;
using AmisAssistant.Server.Modules.Identity.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;

namespace AmisAssistant.Server.Modules.Identity.Infrastructure;

public sealed record DrivePgliteSnapshotMetaDto(
    bool Available,
    bool DriveLinked,
    string CompanyTaxCode,
    string? FileId,
    string? FileName,
    long SizeBytes,
    string? Sha256,
    int RowCount,
    int SchemaVersion,
    string? Revision,
    DateTime? ModifiedTimeUtc,
    string? UploadedBy,
    string? QuotaStatus);

public sealed record DriveSnapshotUploadResultDto(
    bool Uploaded,
    bool Duplicate,
    DrivePgliteSnapshotMetaDto Meta);

public sealed record DriveScopedSnapshotPayload(
    byte[] GzipBytes,
    string FileName,
    string Sha256,
    int RowCount,
    int SchemaVersion,
    string? Revision);

/// <summary>
/// Quản lý gói đồng bộ chuẩn ETax_PGlite_Latest_&lt;MST&gt;.json.gz trên Kho Google Drive công ty:
/// - Tự ghi đè đúng 1 file cố định theo khóa appProperties (thlPgliteSnapshot) để không sinh file trùng lặp.
/// - Kiểm tra SHA-256 chống tải trùng và kiểm tra ngưỡng dung lượng 10 GB trước khi ghi.
/// - Lọc đúng luồng dữ liệu theo quyền truy cập thực tế khi phát xuống máy nhân sự mới / máy chưa đồng bộ.
/// </summary>
public sealed class DriveSnapshotService
{
    public const string SnapshotCategory = DriveVaultCategories.PgliteSnapshots;
    public const string SnapshotAppPropertyKey = "thlPgliteSnapshot";
    private const int MaxSnapshotBytes = 25 * 1024 * 1024;
    private static readonly TimeSpan MetaCacheTtl = TimeSpan.FromSeconds(45);

    private static readonly SemaphoreSlim[] Locks =
        Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    private readonly SqlIdentityRepository _repo;
    private readonly IGoogleDriveStorageClient _storage;
    private readonly IGoogleDriveQuotaClient _quota;
    private readonly IDataProtectionProvider _dp;
    private readonly ILogger<DriveSnapshotService> _logger;
    private readonly DriveVaultQuotaRefreshService? _refresh;
    private readonly IReadOnlyList<IDriveSnapshotStreams> _modules;
    private readonly ConcurrentDictionary<(Guid OrgId, string TaxCode), (DateTime CachedAtUtc, DrivePgliteSnapshotMetaDto Meta)> _metaCache = new();

    public DriveSnapshotService(
        SqlIdentityRepository repo,
        IGoogleDriveStorageClient storage,
        IGoogleDriveQuotaClient quota,
        IDataProtectionProvider dp,
        ILogger<DriveSnapshotService> logger,
        DriveVaultQuotaRefreshService? refresh = null,
        IEnumerable<IDriveSnapshotStreams>? modules = null)
    {
        _modules = modules?.ToList() ?? [];
        _repo = repo;
        _storage = storage;
        _quota = quota;
        _dp = dp;
        _logger = logger;
        _refresh = refresh;
    }

    public static string NormalizeTaxCode(string taxCode) => (taxCode ?? string.Empty).Trim().ToUpperInvariant();
    public static string CanonicalFileName(string taxCode) => $"ETax_PGlite_Latest_{NormalizeTaxCode(taxCode)}.json.gz";

    public void InvalidateCache(Guid orgId, string taxCode)
    {
        _metaCache.TryRemove((orgId, NormalizeTaxCode(taxCode)), out _);
    }

    public async Task<DrivePgliteSnapshotMetaDto> GetSnapshotMetaAsync(
        Guid orgId,
        string taxCode,
        CancellationToken ct = default,
        bool bypassCache = false)
    {
        var mst = NormalizeTaxCode(taxCode);
        if (!bypassCache &&
            _metaCache.TryGetValue((orgId, mst), out var cached) &&
            (DateTime.UtcNow - cached.CachedAtUtc) < MetaCacheTtl)
        {
            return cached.Meta;
        }

        var target = await _repo.ResolveDrive(orgId, mst, null, ct);
        if (target == null)
        {
            var unlinked = new DrivePgliteSnapshotMetaDto(
                Available: false,
                DriveLinked: false,
                CompanyTaxCode: mst,
                FileId: null,
                FileName: CanonicalFileName(mst),
                SizeBytes: 0,
                Sha256: null,
                RowCount: 0,
                SchemaVersion: 0,
                Revision: null,
                ModifiedTimeUtc: null,
                UploadedBy: null,
                QuotaStatus: null);
            _metaCache[(orgId, mst)] = (DateTime.UtcNow, unlinked);
            return unlinked;
        }

        var status = await _repo.GetCompanyDriveStatusAsync(orgId, mst, ct);
        var manifest = await _repo.GetManagedSnapshotManifestAsync(orgId, mst, CanonicalFileName(mst), ct);

        try
        {
            var token = await GetAccessTokenAsync(orgId, target.Value.Key, ct);
            var folderId = await _storage.EnsureCategoryFolderAsync(token, target.Value.Key.Root, mst, SnapshotCategory, ct);
            var found = await _storage.FindManagedFileAsync(token, folderId, SnapshotAppPropertyKey, mst, ct);
            if (found == null)
            {
                var empty = new DrivePgliteSnapshotMetaDto(
                    Available: false,
                    DriveLinked: true,
                    CompanyTaxCode: mst,
                    FileId: null,
                    FileName: CanonicalFileName(mst),
                    SizeBytes: 0,
                    Sha256: null,
                    RowCount: 0,
                    SchemaVersion: 0,
                    Revision: null,
                    ModifiedTimeUtc: null,
                    UploadedBy: null,
                    QuotaStatus: status.QuotaStatus);
                _metaCache[(orgId, mst)] = (DateTime.UtcNow, empty);
                return empty;
            }

            var meta = BuildMetaFromDriveFile(mst, found, manifest?.UploadedBy, status.QuotaStatus);
            _metaCache[(orgId, mst)] = (DateTime.UtcNow, meta);
            return meta;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Không đọc được metadata snapshot Drive cho MST {Mst}; dùng dữ liệu manifest cục bộ.", mst);
            if (manifest != null)
            {
                return new DrivePgliteSnapshotMetaDto(
                    Available: true,
                    DriveLinked: true,
                    CompanyTaxCode: mst,
                    FileId: manifest.DriveFileId,
                    FileName: manifest.FileName,
                    SizeBytes: manifest.SizeBytes,
                    Sha256: manifest.Sha256?.ToLowerInvariant(),
                    RowCount: 0,
                    SchemaVersion: 4,
                    Revision: manifest.Sha256?.ToLowerInvariant(),
                    ModifiedTimeUtc: manifest.UploadedAtUtc,
                    UploadedBy: manifest.UploadedBy,
                    QuotaStatus: status.QuotaStatus);
            }
            return new DrivePgliteSnapshotMetaDto(
                Available: false,
                DriveLinked: true,
                CompanyTaxCode: mst,
                FileId: null,
                FileName: CanonicalFileName(mst),
                SizeBytes: 0,
                Sha256: null,
                RowCount: 0,
                SchemaVersion: 0,
                Revision: null,
                ModifiedTimeUtc: null,
                UploadedBy: null,
                QuotaStatus: status.QuotaStatus);
        }
    }

    public async Task<DriveSnapshotUploadResultDto> UploadSnapshotAsync(
        Guid orgId,
        string actor,
        string taxCode,
        byte[] rawBytes,
        int? declaredRowCount,
        int? declaredSchemaVersion,
        string? declaredRevision,
        CancellationToken ct = default)
    {
        var mst = NormalizeTaxCode(taxCode);
        if (rawBytes.Length is <= 0 or > MaxSnapshotBytes)
            throw new ArgumentException("Kích thước gói đồng bộ PGlite không hợp lệ (tối đa 25 MB).");

        var (gzipBytes, inspected) = NormalizeAndInspectSnapshot(rawBytes, mst);
        int finalRowCount = Math.Max(declaredRowCount ?? 0, inspected.RowCount);
        int finalSchemaVer = Math.Max(declaredSchemaVersion ?? 0, inspected.SchemaVersion);
        string sha256Lower = Convert.ToHexString(SHA256.HashData(gzipBytes)).ToLowerInvariant();
        string finalRevision = !string.IsNullOrWhiteSpace(declaredRevision)
            ? declaredRevision.Trim()
            : (!string.IsNullOrWhiteSpace(inspected.Revision) ? inspected.Revision! : sha256Lower);

        var gate = Locks[HashCode.Combine(orgId, mst) & 63];
        await gate.WaitAsync(ct);
        try
        {
            var target = await _repo.ResolveDrive(orgId, mst, null, ct)
                ?? throw new KeyNotFoundException($"Chưa liên kết kho Google Drive cho MST {mst}.");
            (gzipBytes, sha256Lower, finalRowCount) = await WithModuleStreamsAsync(mst, gzipBytes, sha256Lower, finalRowCount, ct);

            return await WriteSnapshotCoreAsync(
                orgId, actor, mst, target.Key, gzipBytes, sha256Lower, finalRowCount, finalSchemaVer, finalRevision, ct);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<DriveSnapshotUploadResultDto?> PublishServerSnapshotAsync(
        Guid orgId,
        VaultKey vault,
        string taxCode,
        byte[] gzipBytes,
        int rowCount,
        int schemaVersion,
        string? revision,
        CancellationToken ct = default)
    {
        var mst = NormalizeTaxCode(taxCode);
        if (gzipBytes.Length is <= 0 or > MaxSnapshotBytes)
            return null;

        string sha256Lower = Convert.ToHexString(SHA256.HashData(gzipBytes)).ToLowerInvariant();
        string finalRevision = string.IsNullOrWhiteSpace(revision) ? sha256Lower : revision.Trim();

        var gate = Locks[HashCode.Combine(orgId, mst) & 63];
        await gate.WaitAsync(ct);
        try
        {
            (gzipBytes, sha256Lower, rowCount) = await WithModuleStreamsAsync(mst, gzipBytes, sha256Lower, rowCount, ct);
            return await WriteSnapshotCoreAsync(
                orgId, "SYSTEM_SYNC", mst, vault, gzipBytes, sha256Lower, rowCount, schemaVersion, finalRevision, ct);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Cập nhật phần sao kê, hợp đồng trong gói trên Drive theo dữ liệu máy chủ, giữ nguyên phần thuế.</summary>
    public Task<DriveSnapshotUploadResultDto?> RefreshModuleStreamsAsync(Guid orgId, string actor, string taxCode, CancellationToken ct = default) =>
        MergeAndPublishStreamsAsync(orgId, actor, taxCode, new Dictionary<string, JsonObject>(), ct: ct);

    /// <summary>Trình duyệt và phần hóa đơn chỉ gửi luồng thuế; ghép thêm sao kê, hợp đồng để gói trên Drive luôn đủ.
    /// Gọi khi đang giữ khóa của MST, để bản đọc trước không đè bản mới hơn.</summary>
    private async Task<(byte[] GzipBytes, string Sha256, int RowCount)> WithModuleStreamsAsync(
        string mst, byte[] gzipBytes, string sha256, int rowCount, CancellationToken ct)
    {
        if (_modules.Count == 0) return (gzipBytes, sha256, rowCount);
        (gzipBytes, rowCount) = MergeStreams(gzipBytes, await CollectModuleStreamsAsync(mst, ct));
        if (gzipBytes.Length > MaxSnapshotBytes)
            throw new ArgumentException("Gói đồng bộ PGlite vượt quá giới hạn 25 MB.");
        return (gzipBytes, Convert.ToHexString(SHA256.HashData(gzipBytes)).ToLowerInvariant(), rowCount);
    }

    private async Task<Dictionary<string, JsonObject>> CollectModuleStreamsAsync(string mst, CancellationToken ct)
    {
        var all = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var module in _modules)
            foreach (var (key, stream) in await module.BuildAsync(mst, ct)) all[key] = stream;
        return all;
    }

    /// <summary>Thay các luồng có trong <paramref name="streams"/>, luồng khác giữ nguyên.</summary>
    public static (byte[] GzipBytes, int RowCount) MergeStreams(byte[] bytes, IReadOnlyDictionary<string, JsonObject> streams)
    {
        var root = JsonNode.Parse(DecompressToUtf8Text(bytes, IsGzip(bytes))) as JsonObject
            ?? throw new InvalidOperationException("Tệp snapshot PGlite không hợp lệ.");
        if (root["streams"] is not JsonObject target) root["streams"] = target = new JsonObject();
        foreach (var (key, stream) in streams) target[key] = stream.DeepClone();
        var count = CountRows(target);
        root["rowCount"] = count;
        return (CompressGzip(Encoding.UTF8.GetBytes(root.ToJsonString())), count);
    }

    // Trình duyệt so số này với số dòng thuế trên máy, nên chỉ đếm sao kê, hợp đồng khi gói không có dòng thuế nào.
    private static int CountRows(JsonObject streams)
    {
        int Count(bool tax) => streams
            .Where(s => ETaxClientStreamKeys.All.Contains(s.Key, StringComparer.OrdinalIgnoreCase) == tax)
            .Sum(s => (s.Value?["rows"] as JsonArray)?.Count ?? 0);
        var tax = Count(true);
        return tax > 0 ? tax : Count(false);
    }

    /// <summary>
    /// Hợp nhất (merge) các luồng dữ liệu mới (VD: bank_accounts, bank_statements, bank_transactions)
    /// vào đúng 1 tệp gói đồng bộ chuẩn ETax_PGlite_Latest_&lt;MST&gt;.json.gz trên Kho Drive công ty,
    /// giữ nguyên các luồng eTax hiện có và cập nhật SHA-256 / Revision để máy khách khác tự phát hiện bản mới.
    /// </summary>
    public async Task<DriveSnapshotUploadResultDto?> MergeAndPublishStreamsAsync(
        Guid orgId,
        string actor,
        string taxCode,
        IReadOnlyDictionary<string, JsonObject> updatedStreams,
        int minSchemaVersion = 4,
        CancellationToken ct = default)
    {
        var mst = NormalizeTaxCode(taxCode);
        if (updatedStreams.Count == 0 && _modules.Count == 0) return null;

        var gate = Locks[HashCode.Combine(orgId, mst) & 63];
        await gate.WaitAsync(ct);
        try
        {
            var target = await _repo.ResolveDrive(orgId, mst, null, ct);
            if (target == null) return null;

            var token = await GetAccessTokenAsync(orgId, target.Value.Key, ct);
            var folderId = await _storage.EnsureCategoryFolderAsync(token, target.Value.Key.Root, mst, SnapshotCategory, ct);
            var existing = await _storage.FindManagedFileAsync(token, folderId, SnapshotAppPropertyKey, mst, ct);

            JsonObject root;
            if (existing != null)
            {
                // Tải lỗi thì dừng, không coi gói cũ là rỗng rồi ghi đè mất phần thuế.
                var downloaded = await _storage.DownloadFileAsync(token, existing.FileId, ct);
                byte[] rawBytes;
                await using (downloaded.Content)
                {
                    using var ms = new MemoryStream();
                    await downloaded.Content.CopyToAsync(ms, ct);
                    rawBytes = ms.ToArray();
                }
                try
                {
                    var text = DecompressToUtf8Text(rawBytes, IsGzip(rawBytes));
                    root = JsonNode.Parse(text) as JsonObject ?? CreateEmptyEnvelope(mst, minSchemaVersion);
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException)
                {
                    root = CreateEmptyEnvelope(mst, minSchemaVersion);
                }
            }
            else
            {
                root = CreateEmptyEnvelope(mst, minSchemaVersion);
            }

            root["envelopeVersion"] = 2;
            root["minSchemaVersion"] = Math.Max(root["minSchemaVersion"]?.GetValue<int>() ?? minSchemaVersion, minSchemaVersion);
            root["companyTaxCode"] = mst;
            root["createdAtUtc"] = DateTime.UtcNow.ToString("O");

            if (root["streams"] is not JsonObject streamsObj)
            {
                streamsObj = new JsonObject();
                root["streams"] = streamsObj;
            }

            foreach (var kv in updatedStreams.Concat(await CollectModuleStreamsAsync(mst, ct)))
            {
                streamsObj[kv.Key] = kv.Value.DeepClone();
            }

            int totalRows = CountRows(streamsObj);
            var revParts = new List<string>();
            foreach (var prop in streamsObj.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                int cnt = 0;
                string rev = "";
                if (prop.Value is JsonObject sObj)
                {
                    if (sObj["rows"] is JsonArray arr) cnt = arr.Count;
                    rev = sObj["revision"]?.GetValue<string>() ?? "";
                }
                revParts.Add($"{prop.Key}:{cnt}:{rev}");
            }

            var revision = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("|", revParts))).AsSpan(0, 10)).ToLowerInvariant();
            root["rowCount"] = totalRows;
            root["revision"] = revision;

            var utf8 = Encoding.UTF8.GetBytes(root.ToJsonString());
            var gzBytes = CompressGzip(utf8);
            if (gzBytes.Length > MaxSnapshotBytes)
                throw new InvalidOperationException("Gói đồng bộ PGlite sau khi hợp nhất vượt quá giới hạn 25 MB.");

            var sha256Lower = Convert.ToHexString(SHA256.HashData(gzBytes)).ToLowerInvariant();
            return await WriteSnapshotCoreAsync(
                orgId, actor, mst, target.Value.Key, gzBytes, sha256Lower, totalRows,
                root["minSchemaVersion"]!.GetValue<int>(), revision, ct);
        }
        finally
        {
            gate.Release();
        }
    }

    private static JsonObject CreateEmptyEnvelope(string mst, int minSchemaVersion) => new()
    {
        ["envelopeVersion"] = 2,
        ["minSchemaVersion"] = minSchemaVersion,
        ["moduleId"] = "etax",
        ["companyTaxCode"] = mst,
        ["createdAtUtc"] = DateTime.UtcNow.ToString("O"),
        ["streams"] = new JsonObject()
    };

    public async Task<DriveScopedSnapshotPayload?> DownloadSnapshotScopedAsync(
        Guid orgId,
        string taxCode,
        IReadOnlySet<string> allowedStreams,
        CancellationToken ct = default)
    {
        var mst = NormalizeTaxCode(taxCode);
        if (allowedStreams.Count == 0)
            return null;

        var target = await _repo.ResolveDrive(orgId, mst, null, ct);
        if (target == null)
            return null;

        var token = await GetAccessTokenAsync(orgId, target.Value.Key, ct);
        var folderId = await _storage.EnsureCategoryFolderAsync(token, target.Value.Key.Root, mst, SnapshotCategory, ct);
        var found = await _storage.FindManagedFileAsync(token, folderId, SnapshotAppPropertyKey, mst, ct);
        if (found == null)
            return null;

        var downloaded = await _storage.DownloadFileAsync(token, found.FileId, ct);
        byte[] rawBytes;
        await using (downloaded.Content)
        {
            using var ms = new MemoryStream();
            await downloaded.Content.CopyToAsync(ms, ct);
            rawBytes = ms.ToArray();
        }

        var (scopedBytes, sha256, rowCount, schemaVer) = FilterSnapshotStreamsGzip(rawBytes, allowedStreams);
        found.AppProperties.TryGetValue("thlRevision", out var rev);
        return new DriveScopedSnapshotPayload(
            GzipBytes: scopedBytes,
            FileName: CanonicalFileName(mst),
            Sha256: sha256,
            RowCount: rowCount,
            SchemaVersion: schemaVer,
            Revision: string.IsNullOrWhiteSpace(rev) ? sha256 : rev);
    }

    private async Task<DriveSnapshotUploadResultDto> WriteSnapshotCoreAsync(
        Guid orgId,
        string actor,
        string mst,
        VaultKey vaultKey,
        byte[] gzipBytes,
        string sha256Lower,
        int rowCount,
        int schemaVersion,
        string revision,
        CancellationToken ct)
    {
        var token = await GetAccessTokenAsync(orgId, vaultKey, ct);
        var check = await _quota.EvaluateQuotaAsync(token, null, null, ct);
        await _repo.SaveQuota(orgId, vaultKey.Id, check, ct);
        if (!check.Meets10GbRequirement)
            throw new InvalidOperationException(check.Message);

        var folderId = await _storage.EnsureCategoryFolderAsync(token, vaultKey.Root, mst, SnapshotCategory, ct);
        var existing = await _storage.FindManagedFileAsync(token, folderId, SnapshotAppPropertyKey, mst, ct);
        if (existing != null &&
            existing.AppProperties.TryGetValue("thlSha256", out var existingSha) &&
            string.Equals(existingSha, sha256Lower, StringComparison.OrdinalIgnoreCase))
        {
            var unchangedMeta = BuildMetaFromDriveFile(mst, existing, actor, check.QuotaStatus);
            _metaCache[(orgId, mst)] = (DateTime.UtcNow, unchangedMeta);
            return new DriveSnapshotUploadResultDto(Uploaded: false, Duplicate: true, Meta: unchangedMeta);
        }

        var extraProps = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["thlSha256"] = sha256Lower,
            ["thlRowCount"] = Math.Max(0, rowCount).ToString(),
            ["thlSchemaVersion"] = Math.Max(1, schemaVersion).ToString(),
            ["thlRevision"] = revision.Length > 100 ? revision[..100] : revision,
            ["thlUpdatedAtUtc"] = DateTime.UtcNow.ToString("O")
        };

        await using var stream = new MemoryStream(gzipBytes, writable: false);
        var uploaded = await _storage.UpsertManagedFileAsync(
            token,
            folderId,
            SnapshotCategory,
            SnapshotAppPropertyKey,
            mst,
            CanonicalFileName(mst),
            "application/gzip",
            stream,
            extraProps,
            ct);

        _refresh?.MarkChanged(vaultKey.Id);
        await _repo.UpsertManagedSnapshotDocumentAsync(
            orgId, actor, mst, vaultKey.Id, uploaded, sha256Lower.ToUpperInvariant(), CancellationToken.None);

        var meta = new DrivePgliteSnapshotMetaDto(
            Available: true,
            DriveLinked: true,
            CompanyTaxCode: mst,
            FileId: uploaded.FileId,
            FileName: uploaded.Name,
            SizeBytes: uploaded.SizeBytes > 0 ? uploaded.SizeBytes : gzipBytes.LongLength,
            Sha256: sha256Lower,
            RowCount: Math.Max(0, rowCount),
            SchemaVersion: Math.Max(1, schemaVersion),
            Revision: revision,
            ModifiedTimeUtc: uploaded.ModifiedTimeUtc ?? DateTime.UtcNow,
            UploadedBy: actor,
            QuotaStatus: check.QuotaStatus);
        _metaCache[(orgId, mst)] = (DateTime.UtcNow, meta);
        return new DriveSnapshotUploadResultDto(Uploaded: true, Duplicate: false, Meta: meta);
    }

    private Task<string> GetAccessTokenAsync(Guid orgId, VaultKey vault, CancellationToken ct) =>
        _storage.RefreshAccessTokenAsync(
            _dp.CreateProtector("THL.Drive.v1", orgId.ToString()).Unprotect(vault.Cipher),
            ct);

    private static DrivePgliteSnapshotMetaDto BuildMetaFromDriveFile(
        string mst,
        ManagedDriveFileMeta file,
        string? uploadedBy,
        string? quotaStatus)
    {
        file.AppProperties.TryGetValue("thlSha256", out var sha);
        file.AppProperties.TryGetValue("thlRevision", out var rev);
        int rowCount = file.AppProperties.TryGetValue("thlRowCount", out var rc) && int.TryParse(rc, out var rcv) ? rcv : 0;
        int schemaVer = file.AppProperties.TryGetValue("thlSchemaVersion", out var sv) && int.TryParse(sv, out var svv) ? svv : 4;
        return new DrivePgliteSnapshotMetaDto(
            Available: true,
            DriveLinked: true,
            CompanyTaxCode: mst,
            FileId: file.FileId,
            FileName: file.Name,
            SizeBytes: file.SizeBytes,
            Sha256: string.IsNullOrWhiteSpace(sha) ? null : sha.ToLowerInvariant(),
            RowCount: rowCount,
            SchemaVersion: schemaVer,
            Revision: string.IsNullOrWhiteSpace(rev) ? sha?.ToLowerInvariant() : rev,
            ModifiedTimeUtc: file.ModifiedTimeUtc,
            UploadedBy: uploadedBy,
            QuotaStatus: quotaStatus);
    }

    /// <summary>
    /// Lọc bỏ các luồng dữ liệu mà người dùng không có quyền :VIEW trước khi phát tệp snapshot từ Drive xuống trình duyệt.
    /// </summary>
    public static (byte[] GzipBytes, string Sha256, int RowCount, int SchemaVersion) FilterSnapshotStreamsGzip(
        byte[] inputBytes,
        IReadOnlySet<string> allowedStreams)
    {
        bool wasGzip = IsGzip(inputBytes);
        string jsonText = DecompressToUtf8Text(inputBytes, wasGzip);
        var root = JsonNode.Parse(jsonText) as JsonObject
            ?? throw new InvalidOperationException("Tệp snapshot PGlite trên Drive không hợp lệ.");

        int schemaVer = root["minSchemaVersion"]?.GetValue<int>() ?? 4;
        bool mutated = false;
        int totalRows = 0;

        if (root["streams"] is JsonObject streamsObj)
        {
            var keysToRemove = new List<string>();
            foreach (var kv in streamsObj)
            {
                if (!allowedStreams.Contains(kv.Key))
                {
                    keysToRemove.Add(kv.Key);
                    mutated = true;
                    continue;
                }
                if (kv.Value is JsonObject sObj && sObj["rows"] is JsonArray arr)
                {
                    totalRows += arr.Count;
                }
            }
            foreach (var k in keysToRemove)
                streamsObj.Remove(k);
        }

        if (!allowedStreams.Contains("invoices") && root.ContainsKey("rows"))
        {
            root.Remove("rows");
            mutated = true;
        }
        else if (totalRows == 0 && root["rows"] is JsonArray legacyRows)
        {
            totalRows = legacyRows.Count;
        }

        if (!mutated && wasGzip)
        {
            var sha = Convert.ToHexString(SHA256.HashData(inputBytes)).ToLowerInvariant();
            return (inputBytes, sha, totalRows, schemaVer);
        }

        root["rowCount"] = totalRows;
        var utf8 = Encoding.UTF8.GetBytes(root.ToJsonString());
        var gzBytes = CompressGzip(utf8);
        var filteredSha = Convert.ToHexString(SHA256.HashData(gzBytes)).ToLowerInvariant();
        return (gzBytes, filteredSha, totalRows, schemaVer);
    }

    private static (byte[] GzipBytes, (int RowCount, int SchemaVersion, string? Revision)) NormalizeAndInspectSnapshot(
        byte[] rawBytes,
        string expectedTaxCode)
    {
        bool isGz = IsGzip(rawBytes);
        string jsonText = DecompressToUtf8Text(rawBytes, isGz);
        using var doc = JsonDocument.Parse(jsonText);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Nội dung tệp snapshot PGlite không đúng định dạng JSON.");

        if (root.TryGetProperty("companyTaxCode", out var mstEl) &&
            mstEl.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(mstEl.GetString()) &&
            !string.Equals(NormalizeTaxCode(mstEl.GetString()!), expectedTaxCode, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"Tệp snapshot thuộc MST {mstEl.GetString()}, không khớp MST {expectedTaxCode}.");
        }

        int schemaVer = root.TryGetProperty("minSchemaVersion", out var svEl) && svEl.TryGetInt32(out var sv) ? sv : 4;
        int rowCount = 0;
        var revParts = new List<string>();
        if (root.TryGetProperty("streams", out var streamsEl) && streamsEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in streamsEl.EnumerateObject().OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
            {
                int cnt = 0;
                if (prop.Value.TryGetProperty("rows", out var rowsEl) && rowsEl.ValueKind == JsonValueKind.Array)
                    cnt = rowsEl.GetArrayLength();
                rowCount += cnt;
                string rev = prop.Value.TryGetProperty("revision", out var rEl) ? rEl.GetString() ?? "" : "";
                revParts.Add($"{prop.Name}:{cnt}:{rev}");
            }
        }
        else if (root.TryGetProperty("rows", out var legacyRows) && legacyRows.ValueKind == JsonValueKind.Array)
        {
            rowCount = legacyRows.GetArrayLength();
        }

        string? computedRev = revParts.Count > 0
            ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("|", revParts))).AsSpan(0, 10)).ToLowerInvariant()
            : null;

        byte[] gzBytes = isGz ? rawBytes : CompressGzip(Encoding.UTF8.GetBytes(jsonText));
        return (gzBytes, (rowCount, schemaVer, computedRev));
    }

    private static bool IsGzip(byte[] bytes) => bytes.Length >= 2 && bytes[0] == 0x1F && bytes[1] == 0x8B;

    private static string DecompressToUtf8Text(byte[] bytes, bool isGzip)
    {
        if (!isGzip) return Encoding.UTF8.GetString(bytes);
        using var input = new MemoryStream(bytes);
        using var gz = new GZipStream(input, CompressionMode.Decompress);
        using var reader = new StreamReader(gz, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static byte[] CompressGzip(byte[] utf8)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        {
            gz.Write(utf8, 0, utf8.Length);
        }
        return ms.ToArray();
    }
}
