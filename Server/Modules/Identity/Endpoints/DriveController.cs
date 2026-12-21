using AmisAssistant.Server.Modules.FdiEInvoice;
using AmisAssistant.Server.Modules.Identity.Application;
using AmisAssistant.Server.Modules.Identity.Contracts;
using AmisAssistant.Server.Modules.Identity.Domain;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using System.Security.Cryptography;
using System.Text.Json;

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
    public async Task<IActionResult> Download(string taxCode, Guid document, [FromQuery] bool inline = false, CancellationToken ct = default)
    {
        var target = await repo.ResolveDrive(Scope.OrgId, taxCode, document, ct);
        if (target == null) return NotFound();
        var file = await storage.DownloadFileAsync(await Token(target.Value.Key, ct), target.Value.FileId, ct);
        var cleanName = Path.GetFileName(file.FileName);
        if (inline)
        {
            var mime = DocumentPreviewRenderer.ResolveMimeType(cleanName);
            Response.Headers.ContentDisposition = $"inline; filename=\"{cleanName}\"";
            return File(file.Content, mime);
        }
        return File(file.Content, "application/octet-stream", cleanName);
    }

    [HttpGet("files/{document:guid}/preview")]
    public async Task<IActionResult> Preview(string taxCode, Guid document, CancellationToken ct = default)
    {
        var target = await repo.ResolveDrive(Scope.OrgId, taxCode, document, ct);
        if (target == null) return NotFound();
        var file = await storage.DownloadFileAsync(await Token(target.Value.Key, ct), target.Value.FileId, ct);
        return Ok(await DocumentPreviewRenderer.BuildPreviewAsync(Path.GetFileName(file.FileName), file.Content, ct));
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

    /// <summary>
    /// Đổi tên thư mục gốc hiện tại trên Google Drive (VD: THL_&lt;orgId&gt;) sang tên chuẩn theo rule
    /// mà KHÔNG tạo thư mục mới, sau đó đảm bảo đủ 10 thư mục bước chuẩn bên trong MST.
    /// </summary>
    [HttpPost("normalize-folder-name")]
    public async Task<IActionResult> NormalizeFolderName(string taxCode, CancellationToken ct = default)
    {
        var org = Scope.OrgId;
        var target = await repo.ResolveDrive(org, taxCode, null, ct);
        if (target == null)
            return NotFound(new { message = "Chưa liên kết kho Google Drive cho MST này." });

        var key = target.Value.Key;
        var token = await Token(key, ct);
        var currentName = await storage.GetFileNameAsync(token, key.Root, ct) ?? "";
        var orgName = await repo.GetOrganizationNameAsync(org, ct);
        var companyName = await repo.GetCompanyNameAsync(org, taxCode, ct);
        var desiredName = !string.IsNullOrWhiteSpace(orgName)
            ? GoogleAuthService.BuildDriveRootFolderName(null, orgName, org)
            : GoogleAuthService.BuildDriveRootFolderName(taxCode, companyName, org);

        bool renamed = false;
        if (!string.IsNullOrWhiteSpace(desiredName) &&
            !string.Equals(currentName, desiredName, StringComparison.Ordinal))
        {
            await storage.RenameFolderAsync(token, key.Root, desiredName, ct);
            renamed = true;
        }

        var folders = await storage.EnsureAccountingFoldersAsync(token, key.Root, taxCode, ct);
        var soldMig = await storage.MigrateLegacyMonthlyWorkbooksAsync(token, folders.Sold, ct: ct);
        var purchaseMig = await storage.MigrateLegacyMonthlyWorkbooksAsync(token, folders.Purchase, ct: ct);
        var totalMoved = soldMig.Moved + purchaseMig.Moved;
        var totalTrashed = soldMig.TrashedDuplicates + purchaseMig.TrashedDuplicates;
        var migNote = (totalMoved + totalTrashed) > 0
            ? $" Đã gom {totalMoved} bảng kê cũ vào thư mục Năm YYYY và dọn {totalTrashed} bản phẳng trùng."
            : "";
        return Ok(new
        {
            renamed,
            rootFolderId = key.Root,
            oldName = currentName,
            newName = desiredName,
            migratedMoved = totalMoved,
            migratedTrashedDuplicates = totalTrashed,
            message = (renamed
                ? $"Đã đổi tên thư mục Drive hiện tại từ \"{currentName}\" sang \"{desiredName}\" (không tạo thư mục mới)."
                : $"Thư mục Drive hiện tại đã đúng tên chuẩn \"{desiredName}\".") + migNote
        });
    }

    [HttpGet("~/api/identity/drive/step-documents/{step}/catalog")]
    public IActionResult StepDocumentCatalog(string step)
    {
        try
        {
            var norm = AccountingDocumentNaming.NormalizeStep(step);
            return Ok(new
            {
                step = norm,
                category = AccountingDocumentNaming.GetDriveCategory(norm),
                folderName = AccountingDocumentNaming.GetFolderName(norm),
                items = AccountingDocumentNaming.GetCatalog(norm)
            });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost("step-documents/{step}/inspect"), RequestSizeLimit(100 * 1024 * 1024)]
    public IActionResult InspectStepDocuments(string taxCode, string step, [FromForm] List<IFormFile> files)
    {
        if (files == null || files.Count == 0)
            return BadRequest(new { message = "Vui lòng chọn ít nhất một tệp tài liệu." });

        string normStep;
        try { normStep = AccountingDocumentNaming.NormalizeStep(step); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }

        var results = new List<StepDocumentInspectResult>(files.Count);
        foreach (var file in files)
        {
            if (file.Length is <= 0 or > 25 * 1024 * 1024)
                return BadRequest(new { message = $"Tệp \"{file.FileName}\" vượt quá giới hạn 25 MB hoặc bị rỗng." });
            results.Add(AccountingDocumentNaming.Inspect(normStep, taxCode, file.FileName, file.Length));
        }
        return Ok(results);
    }

    [HttpPost("step-documents/{step}/upload"), RequestSizeLimit(100 * 1024 * 1024)]
    public async Task<IActionResult> UploadStepDocuments(
        string taxCode,
        string step,
        [FromForm] List<IFormFile> files,
        [FromForm] string? overridesJson = null,
        CancellationToken ct = default)
    {
        if (files == null || files.Count == 0)
            return BadRequest(new { message = "Vui lòng chọn ít nhất một tệp tài liệu." });

        string normStep;
        try { normStep = AccountingDocumentNaming.NormalizeStep(step); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }

        List<StepDocumentOverrideDto>? overrides = null;
        if (!string.IsNullOrWhiteSpace(overridesJson))
        {
            try
            {
                overrides = JsonSerializer.Deserialize<List<StepDocumentOverrideDto>>(
                    overridesJson, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            }
            catch
            {
                return BadRequest(new { message = "Tham số overridesJson không hợp lệ." });
            }
        }

        var org = Scope.OrgId;
        var target = await repo.ResolveDrive(org, taxCode, null, ct);
        if (target == null)
            return NotFound(new { message = "Chưa liên kết kho Google Drive cho MST này." });

        var key = target.Value.Key;
        var token = await Token(key, ct);
        var check = await quota.EvaluateQuotaAsync(token, null, null, ct);
        await repo.SaveQuota(org, key.Id, check, ct);
        if (!check.Meets10GbRequirement)
            return Conflict(new { message = check.Message });

        var stepBaseFolder = await storage.EnsureStepBaseFolderAsync(
            token, key.Root, taxCode, AccountingDocumentNaming.GetStepIndex(normStep), ct);
        var yearFolderCache = new Dictionary<int, string>();
        var category = AccountingDocumentNaming.GetDriveCategory(normStep);
        var results = new List<StepDocumentUploadItemResult>(files.Count);
        int succeeded = 0, updated = 0, failed = 0;

        for (int i = 0; i < files.Count; i++)
        {
            var file = files[i];
            var ov = overrides != null && i < overrides.Count ? overrides[i] : null;
            try
            {
                if (file.Length is <= 0 or > 25 * 1024 * 1024)
                {
                    failed++;
                    results.Add(new StepDocumentUploadItemResult(
                        file.FileName, false, "Kích thước tệp không hợp lệ (tối đa 25 MB).",
                        null, null, null, null, null, null, null, file.Length, false, null));
                    continue;
                }

                await using var ms = new MemoryStream();
                await file.CopyToAsync(ms, ct);
                var bytes = ms.ToArray();
                var inspected = AccountingDocumentNaming.Inspect(normStep, taxCode, file.FileName, bytes.Length, ov);

                if (!yearFolderCache.TryGetValue(inspected.Year, out var yearFolderId))
                {
                    yearFolderId = await storage.EnsureChildFolderAsync(token, stepBaseFolder, $"Năm {inspected.Year}", ct);
                    yearFolderCache[inspected.Year] = yearFolderId;
                }

                var sha256 = Convert.ToHexString(SHA256.HashData(bytes));
                var existing = await storage.FindManagedFileAsync(token, yearFolderId, "thlStepDoc", inspected.ManagedKey, ct);
                bool isUpdate = existing != null;

                var extraProps = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["thlStep"] = normStep,
                    ["thlDocType"] = inspected.DocType,
                    ["thlYear"] = inspected.Year.ToString(),
                    ["thlMonth"] = inspected.Month.ToString("00"),
                    ["thlSha256"] = sha256
                };
                if (!string.IsNullOrWhiteSpace(inspected.Partner))
                    extraProps["thlPartner"] = inspected.Partner;

                await using var uploadStream = new MemoryStream(bytes, writable: false);
                var mime = string.IsNullOrWhiteSpace(file.ContentType) ? "application/octet-stream" : file.ContentType;
                var uploaded = await storage.UpsertManagedFileAsync(
                    token, yearFolderId, category, "thlStepDoc", inspected.ManagedKey,
                    inspected.SuggestedFileName, mime, uploadStream, extraProps, ct);

                var auditDetail = $"Lưu hồ sơ {normStep} ({inspected.DocType}) T{inspected.Month:00}/{inspected.Year} -> {inspected.TargetDrivePath}";
                await repo.UpsertManagedDocumentAsync(
                    org, Actor, taxCode, key.Id, uploaded, sha256,
                    $"UPSERT_{normStep}_DOC", auditDetail, CancellationToken.None);

                succeeded++;
                if (isUpdate) updated++;
                results.Add(new StepDocumentUploadItemResult(
                    file.FileName, true, null, uploaded.FileId, uploaded.Name, inspected.TargetDrivePath,
                    inspected.DocType, inspected.Partner, inspected.Year, inspected.Month,
                    uploaded.SizeBytes > 0 ? uploaded.SizeBytes : bytes.Length, isUpdate, uploaded.WebViewLink));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                failed++;
                results.Add(new StepDocumentUploadItemResult(
                    file.FileName, false, ex.Message, null, null, null, null, null, null, null, file.Length, false, null));
            }
        }

        return Ok(new StepDocumentBatchUploadResult(normStep, files.Count, succeeded, updated, failed, results));
    }
}
