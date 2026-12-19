using AmisAssistant.Server.Modules.FdiEInvoice;
using AmisAssistant.Server.Modules.Identity.Contracts;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using System.Security.Cryptography;

namespace AmisAssistant.Server.Modules.Identity.Endpoints;

[ApiController, Route("api/identity/drive/{taxCode}")]
public sealed class DriveController(
    SqlIdentityRepository repo,
    IGoogleDriveStorageClient storage,
    IGoogleDriveQuotaClient quota,
    IDataProtectionProvider dp,
    DriveVaultQuotaRefreshService? quotaRefresh = null,
    DriveSnapshotService? snapshotService = null) : ControllerBase
{
    Workspace Scope => (Workspace)HttpContext.Items[typeof(Workspace)]!;
    string Actor => (string)HttpContext.Items["actor"]!;
    private static readonly SemaphoreSlim[] Locks = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1)).ToArray();

    [HttpPost("~/api/identity/drive/vaults/{vault:guid}/quota")]
    public async Task<IActionResult> RefreshQuota(Guid vault, CancellationToken ct)
    {
        var cipher = await repo.QuotaKey(Scope.OrgId, vault, Scope.Role == "OWNER" ? null : Actor, ct);
        if (cipher == null) return NotFound();
        try
        {
            var token = await Token(new VaultKey(vault, "", cipher), ct);
            var value = await quota.EvaluateQuotaAsync(token, null, null, ct);
            await repo.SaveQuota(Scope.OrgId, vault, value, ct);
            quotaRefresh?.ClearFailureState(vault);
            return Ok(value);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var (needsRelink, code, message) = DriveVaultQuotaRefreshService.ClassifyRefreshFailure(ex);
            return StatusCode(StatusCodes.Status502BadGateway, new { message, code, needsRelink });
        }
    }

    [HttpGet("status")]
    public async Task<IActionResult> Status(string taxCode, [FromQuery] bool refresh = false, CancellationToken ct = default)
    {
        var status = await repo.GetCompanyDriveStatusAsync(Scope.OrgId, taxCode, ct);
        if (status.IsLinked && quotaRefresh != null)
        {
            var resolved = await repo.ResolveDrive(Scope.OrgId, taxCode, null, ct);
            if (resolved != null)
            {
                bool forceRefresh = refresh && Scope.Companies.TryGetValue(taxCode, out var rights) &&
                    (rights.Contains("DRIVE:MANAGE") || rights.Contains("DRIVE:WRITE") || Scope.Role == "OWNER");
                var outcome = await quotaRefresh.RefreshVaultWithDetailsAsync(
                    Scope.OrgId, resolved.Value.Key, status.UpdatedAtUtc, forceRefresh, ct);
                if (outcome.Evaluation != null)
                {
                    status = await repo.GetCompanyDriveStatusAsync(Scope.OrgId, taxCode, ct);
                }
                else if (!outcome.Succeeded)
                {
                    status = status with
                    {
                        NeedsRelink = outcome.NeedsRelink,
                        RefreshWarning = outcome.ErrorMessage
                    };
                    if (forceRefresh)
                    {
                        return StatusCode(StatusCodes.Status502BadGateway, new
                        {
                            message = outcome.ErrorMessage,
                            code = outcome.ErrorCode,
                            needsRelink = outcome.NeedsRelink,
                            status
                        });
                    }
                }
            }
            else if (refresh)
            {
                return StatusCode(StatusCodes.Status502BadGateway, new
                {
                    message = "Không tìm thấy token ủy quyền hợp lệ của kho Google Drive. Hãy bấm \"Liên kết hoặc đổi Gmail kho\" để kết nối lại.",
                    code = "DRIVE_TOKEN_MISSING",
                    needsRelink = true,
                    status = status with { NeedsRelink = true }
                });
            }
        }
        return Ok(status);
    }

    [HttpPost("unlink")]
    public async Task<IActionResult> Unlink(string taxCode, CancellationToken ct)
    {
        await repo.UnlinkDrive(Scope.OrgId, Actor, taxCode, ct);
        snapshotService?.InvalidateCache(Scope.OrgId, taxCode);
        return NoContent();
    }

    [HttpGet("files")]
    public async Task<IActionResult> List(string taxCode, [FromQuery] string? category = null, CancellationToken ct = default)
    {
        if (await repo.ResolveDrive(Scope.OrgId, taxCode, null, ct) == null) return NotFound();
        return Ok(await repo.Documents(Scope.OrgId, taxCode, ct, category));
    }

    private Task<string> Token(VaultKey vault, CancellationToken ct) =>
        storage.RefreshAccessTokenAsync(dp.CreateProtector("THL.Drive.v1", Scope.OrgId.ToString()).Unprotect(vault.Cipher), ct);

    [HttpGet("files/{document:guid}")]
    public async Task<IActionResult> Download(string taxCode, Guid document, CancellationToken ct)
    {
        var target = await repo.ResolveDrive(Scope.OrgId, taxCode, document, ct);
        if (target == null) return NotFound();
        var file = await storage.DownloadFileAsync(await Token(target.Value.Key, ct), target.Value.FileId, ct);
        return File(file.Content, "application/octet-stream", Path.GetFileName(file.FileName));
    }

    [HttpPost("files"), RequestSizeLimit(26 * 1024 * 1024)]
    public async Task<IActionResult> Upload(string taxCode, IFormFile file, [FromForm] string? category = null, CancellationToken ct = default)
    {
        if (file.Length is <= 0 or > 25 * 1024 * 1024 || file.FileName.Length > 255) return BadRequest();
        var org = Scope.OrgId;
        var resolvedCategory = DriveVaultCategories.Normalize(category);
        await using var stream = file.OpenReadStream();
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
        stream.Position = 0;
        var gate = Locks[HashCode.Combine(org, taxCode, hash) & 63];
        await gate.WaitAsync(ct);
        try
        {
            var target = await repo.ResolveDrive(org, taxCode, null, ct);
            if (target == null) return NotFound();
            if (await repo.Exists(org, taxCode, hash, ct)) return Ok(new { duplicate = true });
            var key = target.Value.Key;
            var token = await Token(key, ct);
            var check = await quota.EvaluateQuotaAsync(token, null, null, ct);
            await repo.SaveQuota(org, key.Id, check, ct);
            if (!check.Meets10GbRequirement) return Conflict(new { message = check.Message });
            var folder = await storage.EnsureCategoryFolderAsync(token, key.Root, taxCode, resolvedCategory, ct);
            var uploaded = await storage.UploadFileAsync(token, folder, resolvedCategory, Path.GetFileName(file.FileName), "application/octet-stream", stream, ct, hash);
            await repo.RecordDocument(org, Actor, taxCode, key.Id, uploaded, hash, CancellationToken.None);
            return Ok(new { duplicate = false, category = resolvedCategory });
        }
        finally { gate.Release(); }
    }

    /// <summary>
    /// Kiểm tra nhanh siêu dữ liệu gói đồng bộ chuẩn ETax_PGlite_Latest_&lt;MST&gt;.json.gz trên Kho Drive công ty.
    /// </summary>
    [HttpGet("pglite-snapshot/meta")]
    public async Task<IActionResult> SnapshotMeta(string taxCode, [FromQuery] bool refresh = false, CancellationToken ct = default)
    {
        if (snapshotService == null) return NotFound();
        var meta = await snapshotService.GetSnapshotMetaAsync(Scope.OrgId, taxCode, ct, bypassCache: refresh);
        return Ok(meta);
    }

    /// <summary>
    /// Tải gói đồng bộ PGlite chuẩn từ Kho Drive công ty (đã lọc theo đúng quyền :VIEW của người gọi)
    /// để tự động nạp dữ liệu cho nhân sự mới hoặc máy chưa đồng bộ.
    /// </summary>
    [HttpGet("pglite-snapshot")]
    public async Task<IActionResult> DownloadSnapshot(string taxCode, CancellationToken ct = default)
    {
        if (snapshotService == null) return NotFound();
        if (!Scope.Companies.TryGetValue(taxCode, out var rights)) return Forbid();
        var allowedStreams = ETaxClientSyncService.ResolveAllowedStreams(rights);
        if (allowedStreams.Count == 0) return Forbid();

        var payload = await snapshotService.DownloadSnapshotScopedAsync(Scope.OrgId, taxCode, allowedStreams, ct);
        if (payload == null) return NotFound(new { message = "Chưa có gói đồng bộ PGlite trên Kho Google Drive cho MST này." });

        Response.Headers["X-Payload-Sha256"] = payload.Sha256;
        Response.Headers["X-Snapshot-RowCount"] = payload.RowCount.ToString();
        Response.Headers["X-Snapshot-SchemaVersion"] = payload.SchemaVersion.ToString();
        if (!string.IsNullOrWhiteSpace(payload.Revision))
            Response.Headers["X-Snapshot-Revision"] = payload.Revision;
        Response.Headers.Append("Access-Control-Expose-Headers", "X-Payload-Sha256, X-Snapshot-RowCount, X-Snapshot-SchemaVersion, X-Snapshot-Revision");

        return File(payload.GzipBytes, "application/gzip", payload.FileName);
    }

    /// <summary>
    /// Đẩy ngược / cập nhật gói đồng bộ PGlite chuẩn từ máy Quản lý Drive hoặc thành viên có quyền ghi Drive
    /// lên Kho Google Drive công ty (ghi đè đúng 1 file chuẩn, không tạo bản trùng lặp).
    /// </summary>
    [HttpPut("pglite-snapshot"), RequestSizeLimit(26 * 1024 * 1024)]
    public async Task<IActionResult> UploadSnapshot(
        string taxCode,
        IFormFile file,
        [FromForm] int? rowCount = null,
        [FromForm] int? schemaVersion = null,
        [FromForm] string? revision = null,
        CancellationToken ct = default)
    {
        if (snapshotService == null) return NotFound();
        if (file == null || file.Length is <= 0 or > 25 * 1024 * 1024)
            return BadRequest(new { message = "Tệp gói đồng bộ PGlite không hợp lệ (tối đa 25 MB)." });

        await using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ct);
        try
        {
            var result = await snapshotService.UploadSnapshotAsync(
                Scope.OrgId, Actor, taxCode, ms.ToArray(), rowCount, schemaVersion, revision, ct);
            return Ok(result);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
    }
}
