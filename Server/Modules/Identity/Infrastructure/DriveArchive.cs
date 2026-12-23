using System.Net.Http.Headers;
using System.Text.Json;
using AmisAssistant.Server.Modules.Identity.Contracts;
using Microsoft.AspNetCore.DataProtection;

namespace AmisAssistant.Server.Modules.Identity.Infrastructure;

public sealed class DriveArchiveConflict : InvalidOperationException { }

internal sealed record DriveArchiveTarget(Guid Org, string Mst, Guid Manifest, VaultKey Vault, string FileId,
    DateTime Uploaded, string? OriginalParent, string? Destination, bool Completed);

public sealed partial class SqlIdentityRepository
{
    internal async Task<DriveArchiveTarget?> ArchiveTargetAsync(Guid org, string mst, Guid document, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT f.VaultId,v.DriveRootFolderId,a.EncryptedRefreshToken,f.DriveFileId,
                   f.UploadedAtUtc,f.ArchiveOriginalParent,f.ArchiveFolderId,f.ArchivedAtUtc
            FROM storage.FileManifests f
            JOIN storage.CompanyVaults c ON c.OrgId=f.OrgId AND c.CompanyTaxCode=f.CompanyTaxCode AND c.Status='ACTIVE'
            JOIN storage.DriveVaults v ON v.OrgId=f.OrgId AND v.VaultId=f.VaultId AND v.IsActive=1
            JOIN storage.DriveAccounts a ON a.OrgId=f.OrgId AND a.DriveAccountId=v.DriveAccountId AND a.IsActive=1
            JOIN core.Companies co ON co.OrgId=f.OrgId AND co.TaxCode=f.CompanyTaxCode AND co.IsActive=1
            JOIN core.Organizations o ON o.OrgId=f.OrgId AND o.IsActive=1
            WHERE f.OrgId=@org AND f.CompanyTaxCode=@mst AND f.ManifestId=@doc AND f.FolderCategory<>@snapshot
              AND a.EncryptedRefreshToken IS NOT NULL
              AND NOT EXISTS(SELECT 1 FROM storage.FileManifests other
                  WHERE other.DriveFileId=f.DriveFileId AND other.ManifestId<>f.ManifestId);
            """;
        cmd.Parameters.AddWithValue("@org", org);
        cmd.Parameters.AddWithValue("@mst", mst);
        cmd.Parameters.AddWithValue("@doc", document);
        cmd.Parameters.AddWithValue("@snapshot", DriveVaultCategories.PgliteSnapshots);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return new(org, mst, document, new(r.GetGuid(0), r.GetString(1), r.GetString(2)),
            r.GetString(3), r.GetDateTime(4), r.IsDBNull(5) ? null : r.GetString(5),
            r.IsDBNull(6) ? null : r.GetString(6), !r.IsDBNull(7));
    }

    internal async Task ReserveArchiveAsync(DriveArchiveTarget file, string actor, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE storage.FileManifests
            SET ArchiveRequestedAtUtc=SYSUTCDATETIME(), ArchivedBySub=@actor,
                ArchiveOriginalParent=@source, ArchiveFolderId=@dest
            WHERE ManifestId=@doc AND OrgId=@org AND CompanyTaxCode=@mst AND ArchiveRequestedAtUtc IS NULL
              AND UploadedAtUtc=@uploaded AND DriveFileId=@file AND VaultId=@vault
              AND EXISTS(SELECT 1 FROM core.OrganizationMembers WHERE OrgId=@org AND GoogleSub=@actor
                AND Status='ACTIVE' AND IsSuperAdmin=1 AND (ExpiresAtUtc IS NULL OR ExpiresAtUtc>SYSUTCDATETIME()));
            """;
        cmd.Parameters.AddWithValue("@doc", file.Manifest);
        cmd.Parameters.AddWithValue("@vault", file.Vault.Id);
        cmd.Parameters.AddWithValue("@org", file.Org);
        cmd.Parameters.AddWithValue("@mst", file.Mst);
        cmd.Parameters.AddWithValue("@file", file.FileId);
        cmd.Parameters.Add("@uploaded", System.Data.SqlDbType.DateTime2).Value = file.Uploaded;
        cmd.Parameters.AddWithValue("@actor", actor);
        cmd.Parameters.AddWithValue("@source", file.OriginalParent);
        cmd.Parameters.AddWithValue("@dest", file.Destination);
        if (await cmd.ExecuteNonQueryAsync(ct) != 1) throw new DriveArchiveConflict();
    }

    internal async Task SetArchiveOutcomeAsync(Guid manifest, string? error, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = error != null ? """
            UPDATE storage.FileManifests SET ArchiveError=@error
            WHERE ManifestId=@doc AND ArchiveRequestedAtUtc IS NOT NULL AND ArchivedAtUtc IS NULL;
            """ : """
            SET XACT_ABORT ON;
            BEGIN TRAN;
            UPDATE storage.FileManifests SET ArchiveError=NULL, ArchivedAtUtc=SYSUTCDATETIME()
            OUTPUT inserted.OrgId, inserted.CompanyTaxCode, inserted.VaultId, inserted.ArchivedBySub,
                   'ARCHIVE_FILE', CONCAT('Manifest ', inserted.ManifestId)
              INTO audit.StorageLogs(OrgId,CompanyTaxCode,VaultId,ActorSub,Action,Detail)
            WHERE ManifestId=@doc AND ArchiveRequestedAtUtc IS NOT NULL AND ArchivedAtUtc IS NULL;
            COMMIT;
            """;
        cmd.Parameters.AddWithValue("@doc",manifest);
        if (error != null) cmd.Parameters.AddWithValue("@error",error);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    internal async Task<List<(Guid Org, string Mst, Guid Manifest)>> PendingArchivesAsync(CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT OrgId, CompanyTaxCode, ManifestId FROM storage.FileManifests
            WHERE ArchiveRequestedAtUtc IS NOT NULL AND ArchivedAtUtc IS NULL
            ORDER BY ArchiveRequestedAtUtc;
            """;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var rows = new List<(Guid, string, Guid)>();
        while (await r.ReadAsync(ct)) rows.Add((r.GetGuid(0), r.GetString(1), r.GetGuid(2)));
        return rows;
    }
}

// Never place archived files below a company folder: a later sync could rediscover them.
public sealed partial class GoogleDriveStorageClient
{
    private const string ArchiveFolderMime = "application/vnd.google-apps.folder";

    private async Task<string> ReadPrivateParentAsync(string token, string id, bool folder, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get,
            $"https://www.googleapis.com/drive/v3/files/{Uri.EscapeDataString(id)}?fields=id,parents,mimeType,ownedByMe,permissions(role),shared,trashed");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _httpFactory.CreateClient().SendAsync(req, ct);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var item = doc.RootElement;
        if (!item.TryGetProperty("id", out var fileId) || fileId.GetString() != id ||
            !item.TryGetProperty("ownedByMe", out var owned) || owned.ValueKind != JsonValueKind.True ||
            !item.TryGetProperty("shared", out var shared) || shared.ValueKind != JsonValueKind.False ||
            !item.TryGetProperty("trashed", out var trashed) || trashed.ValueKind != JsonValueKind.False ||
            !item.TryGetProperty("mimeType", out var mime) || (mime.GetString() == ArchiveFolderMime) != folder ||
            mime.GetString() == "application/vnd.google-apps.shortcut" ||
            !item.TryGetProperty("permissions", out var acl) || acl.GetArrayLength() != 1 ||
            !acl[0].TryGetProperty("role", out var role) || role.GetString() != "owner" ||
            !item.TryGetProperty("parents", out var parents) || parents.GetArrayLength() != 1 ||
            string.IsNullOrWhiteSpace(parents[0].GetString()))
            throw new DriveArchiveConflict();
        return parents[0].GetString()!;
    }

    internal async Task<DriveArchiveTarget> PrepareArchiveAsync(string token, DriveArchiveTarget file, CancellationToken ct)
    {
        var source = await ReadPrivateParentAsync(token, file.FileId, false, ct);
        var parent = source;
        for (int i = 0; i < 10 && parent != file.Vault.Root; i++)
            parent = await ReadPrivateParentAsync(token, parent, true, ct);
        if (parent != file.Vault.Root) throw new DriveArchiveConflict();
        var destination = await FindOrCreateFolderAsync(token, "root", $"THL_Archive_{file.Org:N}", ct);
        if (destination == file.Vault.Root || destination == source) throw new DriveArchiveConflict();
        await ReadPrivateParentAsync(token, destination, true, ct);
        return file with { OriginalParent = source, Destination = destination };
    }

    public async Task MoveToArchiveAsync(string token, string fileId, string source, string destination, CancellationToken ct)
    {
        // Reject public/shared items instead of silently inheriting or removing a user's grants.
        await ReadPrivateParentAsync(token, destination, true, ct);
        var parent = await ReadPrivateParentAsync(token, fileId, false, ct);
        if (parent == destination) return; // Google already committed a previous attempt.
        if (parent != source) throw new DriveArchiveConflict();
        using var req = new HttpRequestMessage(HttpMethod.Patch,
            $"https://www.googleapis.com/drive/v3/files/{Uri.EscapeDataString(fileId)}?addParents={Uri.EscapeDataString(destination)}&removeParents={Uri.EscapeDataString(source)}&fields=id")
        {
            Content = JsonContent.Create(new { })
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _httpFactory.CreateClient().SendAsync(req, ct);
        response.EnsureSuccessStatusCode();
        if (await ReadPrivateParentAsync(token, fileId, false, ct) != destination) throw new DriveArchiveConflict();
    }
}

public sealed class DriveArchiveService(
    SqlIdentityRepository repo, IGoogleDriveStorageClient storage, IDataProtectionProvider dp,
    ILogger<DriveArchiveService> logger) : BackgroundService
{
    private readonly SemaphoreSlim[] gates = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1)).ToArray();

    public Task<bool> ArchiveAsync(Guid org, string mst, Guid manifest, string actor, CancellationToken ct) =>
        ProcessAsync(org, mst, manifest, actor, ct);

    private async Task<bool> ProcessAsync(Guid org, string mst, Guid manifest, string? actor, CancellationToken ct)
    {
        var gate = gates[org.GetHashCode() & 63];
        await gate.WaitAsync(ct);
        try
        {
            var file = await repo.ArchiveTargetAsync(org, mst, manifest, ct);
            if (file == null) return false;
            if (file.Completed) return true;
            if (storage is not GoogleDriveStorageClient drive) throw new DriveArchiveConflict();
            var token = await drive.RefreshAccessTokenAsync(
                dp.CreateProtector("THL.Drive.v1", org.ToString()).Unprotect(file.Vault.Cipher), ct);
            if (file.Destination == null)
            {
                if (actor == null) return false;
                file = await drive.PrepareArchiveAsync(token, file, ct);
                await repo.ReserveArchiveAsync(file, actor, ct);
            }
            try
            {
                await drive.MoveToArchiveAsync(token, file.FileId, file.OriginalParent!, file.Destination!, ct);
                await repo.SetArchiveOutcomeAsync(manifest, null, ct);
                return true;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                await repo.SetArchiveOutcomeAsync(manifest, ex.GetType().Name, ct);
                throw;
            }
        }
        finally { gate.Release(); }
    }

    public async Task ReconcileAsync(CancellationToken ct)
    {
        foreach (var item in await repo.PendingArchivesAsync(ct))
        {
            try { await ProcessAsync(item.Org, item.Mst, item.Manifest, null, ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Archive {Manifest} pending: {Code}", item.Manifest, ex.GetType().Name);
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await ReconcileAsync(stoppingToken); }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Archive reconciliation failed: {Code}", ex.GetType().Name);
            }
        }
    }
}
