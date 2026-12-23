using System.Security.Cryptography;
using AmisAssistant.Server.Modules.Identity.Contracts;

namespace AmisAssistant.Server.Modules.Identity.Infrastructure;

public interface IDriveMaintenanceStore
{
    Task<List<ActiveVaultRefreshTarget>> ListActiveVaultRefreshTargetsAsync(CancellationToken ct);
    Task SaveQuota(Guid org, Guid vault, QuotaEvaluationResult value, CancellationToken ct);
    Task<(VaultKey Key, string FileId)?> ResolveDrive(Guid org, string mst, Guid? document, CancellationToken ct);
    Task<bool> Exists(Guid org, string mst, string hash, CancellationToken ct);
    Task RecordDocument(Guid org, string actor, string mst, Guid vault, DriveVaultFileDto file, string hash, CancellationToken ct);
}

public sealed partial class SqlIdentityRepository : IDriveMaintenanceStore { }

public sealed record DriveUploadOutcome(bool Duplicate, string Category, string? Error = null);

public sealed class DriveFileUpload(
    IDriveMaintenanceStore store,
    IGoogleDriveStorageClient storage,
    IGoogleDriveQuotaClient quota,
    DriveVaultQuotaRefreshService? refresh)
{
    private static readonly SemaphoreSlim[] Locks = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1)).ToArray();
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".xml", ".pdf", ".xls", ".xlsx", ".xlsm", ".csv", ".doc", ".docx", ".zip", ".rar", ".7z", ".jpg",
        ".jpeg", ".png", ".webp", ".txt", ".json", ".gz", ".heic", ".tif", ".tiff", ".ods", ".docm", ".ofx", ".mt940"
    };

    public static string? ValidationError(IFormFile? file, string? category)
    {
        if (file == null || file.Length is <= 0 or > 25 * 1024 * 1024)
            return "Tệp phải có nội dung và không vượt quá 25 MB.";
        var name = file.FileName;
        if (string.IsNullOrWhiteSpace(name) || name.Length > 255 || name.Contains('/') || name.Contains('\\') ||
            name.Any(char.IsControl) || string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(name)) ||
            !Extensions.Contains(Path.GetExtension(name)))
            return "Tên hoặc định dạng tệp không hợp lệ.";
        if (category != null && category != DriveVaultCategories.Normalize(category))
            return "Thư mục lưu chứng từ không hợp lệ.";
        return null;
    }

    public async Task<DriveUploadOutcome?> SendAsync(Guid org, string actor, string taxCode,
        IFormFile file, string? category, Func<VaultKey, CancellationToken, Task<string>> tokenFor, CancellationToken ct)
    {
        var destination = DriveVaultCategories.Normalize(category);
        await using var stream = file.OpenReadStream();
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
        stream.Position = 0;
        var gate = Locks[HashCode.Combine(org, taxCode, hash) & 63];
        await gate.WaitAsync(ct);
        try
        {
            var target = await store.ResolveDrive(org, taxCode, null, ct);
            if (target == null) return null;
            if (await store.Exists(org, taxCode, hash, ct)) return new(true, destination);
            var key = target.Value.Key;
            var token = await tokenFor(key, ct);
            var check = await quota.EvaluateQuotaAsync(token, null, null, ct);
            await store.SaveQuota(org, key.Id, check, ct);
            if (!check.Meets10GbRequirement) return new(false, destination, check.Message);
            var folder = await storage.EnsureCategoryFolderAsync(token, key.Root, taxCode, destination, ct);
            // The Drive client recovers a prior timed-out write by checksum within this same folder.
            var uploaded = await storage.UploadFileAsync(token, folder, destination, file.FileName,
                "application/octet-stream", stream, ct, hash);
            refresh?.MarkChanged(key.Id);
            await store.RecordDocument(org, actor, taxCode, key.Id, uploaded, hash, CancellationToken.None);
            return new(false, destination);
        }
        finally { gate.Release(); }
    }
}
