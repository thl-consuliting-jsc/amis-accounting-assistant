using System.Text.Json;
using AmisAssistant.Server.Modules.Bank.Application;
using AmisAssistant.Server.Modules.Bank.Contracts;
using AmisAssistant.Server.Modules.Bank.Domain;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace AmisAssistant.Server.Modules.Bank.Endpoints;

[ApiController]
[Route("api/bank/{taxCode}/statements")]
public sealed class BankStatementsController(BankStatementDriveService driveService) : ControllerBase
{
    private Workspace Scope => (Workspace)HttpContext.Items[typeof(Workspace)]!;
    private string Actor => (string)HttpContext.Items["actor"]!;

    [HttpGet("~/api/bank/catalog")]
    public IActionResult Catalog() => Ok(BankStatementClassifier.Catalog);

    [HttpGet]
    public async Task<IActionResult> List(string taxCode, CancellationToken ct = default)
    {
        var items = await driveService.ListAsync(Scope.OrgId, taxCode, ct);
        return Ok(items);
    }

    [HttpGet("overview")]
    public async Task<IActionResult> Overview(
        string taxCode,
        [FromQuery] int? year = null,
        [FromQuery] string? bankCode = null,
        CancellationToken ct = default)
    {
        var overview = await driveService.GetOverviewAsync(taxCode, year, bankCode, ct);
        return Ok(overview);
    }

    [HttpGet("transactions")]
    public async Task<IActionResult> Transactions(
        string taxCode,
        [FromQuery] string? statementId = null,
        [FromQuery] string? accountNumber = null,
        [FromQuery] int? year = null,
        [FromQuery] int? month = null,
        [FromQuery] string? search = null,
        [FromQuery] int limit = 500,
        CancellationToken ct = default)
    {
        var rows = await driveService.GetTransactionsAsync(taxCode, statementId, accountNumber, year, month, search, limit, ct);
        return Ok(rows);
    }

    [HttpPost("publish-snapshot")]
    public async Task<IActionResult> PublishSnapshot(string taxCode, CancellationToken ct = default)
    {
        try
        {
            var result = await driveService.PublishBankSnapshotToDriveAsync(Scope.OrgId, Actor, taxCode, ct);
            if (result == null)
                return NotFound(new { message = "Chưa liên kết kho Google Drive cho MST này." });
            return Ok(result);
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
    }

    [HttpGet("{manifestId:guid}/download")]
    public async Task<IActionResult> Download(string taxCode, Guid manifestId, [FromQuery] bool inline = false, CancellationToken ct = default)
    {
        var file = await driveService.DownloadAsync(Scope.OrgId, taxCode, manifestId, ct);
        if (file == null) return NotFound();
        var cleanName = Path.GetFileName(file.Value.FileName);
        if (inline)
        {
            var mime = Modules.Identity.Application.DocumentPreviewRenderer.ResolveMimeType(cleanName, file.Value.ContentType);
            Response.Headers.ContentDisposition = $"inline; filename=\"{cleanName}\"";
            return File(file.Value.Content, mime);
        }
        return File(file.Value.Content, file.Value.ContentType, cleanName);
    }

    [HttpGet("{manifestId:guid}/preview")]
    public async Task<IActionResult> Preview(string taxCode, Guid manifestId, CancellationToken ct = default)
    {
        var file = await driveService.DownloadAsync(Scope.OrgId, taxCode, manifestId, ct);
        if (file == null) return NotFound();
        return Ok(await Modules.Identity.Application.DocumentPreviewRenderer.BuildPreviewAsync(Path.GetFileName(file.Value.FileName), file.Value.Content, ct));
    }

    [HttpPost("inspect")]
    [RequestSizeLimit(100 * 1024 * 1024)]
    public async Task<IActionResult> Inspect(string taxCode, [FromForm] List<IFormFile> files, CancellationToken ct = default)
    {
        if (files == null || files.Count == 0)
            return BadRequest(new { message = "Vui lòng chọn ít nhất một tệp sao kê ngân hàng." });

        var results = new List<BankStatementInspectResult>(files.Count);
        foreach (var file in files)
        {
            if (file.Length is <= 0 or > BankStatementDriveService.MaxFileSizeBytes)
                return BadRequest(new { message = $"Tệp \"{file.FileName}\" vượt quá giới hạn 25 MB hoặc bị rỗng." });

            await using var ms = new MemoryStream();
            await file.CopyToAsync(ms, ct);
            ms.Position = 0;
            results.Add(BankStatementClassifier.Inspect(taxCode, file.FileName, ms, file.Length));
        }

        return Ok(results);
    }

    [HttpPost("upload")]
    [RequestSizeLimit(100 * 1024 * 1024)]
    public async Task<IActionResult> Upload(
        string taxCode,
        [FromForm] List<IFormFile> files,
        [FromForm] string? overridesJson = null,
        CancellationToken ct = default)
    {
        if (files == null || files.Count == 0)
            return BadRequest(new { message = "Vui lòng chọn ít nhất một tệp sao kê ngân hàng." });

        List<BankStatementOverrideDto>? overrides = null;
        if (!string.IsNullOrWhiteSpace(overridesJson))
        {
            try
            {
                overrides = JsonSerializer.Deserialize<List<BankStatementOverrideDto>>(
                    overridesJson,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            }
            catch
            {
                return BadRequest(new { message = "Tham số overridesJson không hợp lệ." });
            }
        }

        var payload = new List<(string OriginalFileName, string ContentType, byte[] Bytes, BankStatementOverrideDto? Override)>(files.Count);
        for (int i = 0; i < files.Count; i++)
        {
            var file = files[i];
            await using var ms = new MemoryStream();
            await file.CopyToAsync(ms, ct);
            BankStatementOverrideDto? ov = overrides != null && i < overrides.Count ? overrides[i] : null;
            payload.Add((file.FileName, file.ContentType ?? "application/octet-stream", ms.ToArray(), ov));
        }

        try
        {
            var result = await driveService.UploadBatchAsync(Scope.OrgId, Actor, taxCode, payload, ct);
            return Ok(result);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
    }
}
