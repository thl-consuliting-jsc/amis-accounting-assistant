using AmisAssistant.Server.Modules.Identity.Infrastructure;
using AmisAssistant.Server.Modules.MasterDataV2.Application;
using AmisAssistant.Server.Modules.MasterDataV2.Contracts;
using AmisAssistant.Server.Modules.MasterDataV2.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace AmisAssistant.Server.Modules.MasterDataV2.Endpoints;

[ApiController]
[Route("api/master/{taxCode}")]
public sealed class MasterDataController(
    MasterDataService service,
    IMasterDataRepository repo) : ControllerBase
{
    private Workspace Scope => (Workspace)HttpContext.Items[typeof(Workspace)]!;
    private string Actor => (HttpContext.Items["actorEmail"] as string)
        ?? (HttpContext.Items["actor"] as string)
        ?? "unknown";

    [HttpGet]
    public async Task<IActionResult> GetSnapshot(string taxCode, CancellationToken ct = default) =>
        Ok(await service.GetSnapshotAsync(taxCode.Trim(), ct));

    [HttpPost("import"), RequestSizeLimit(26 * 1024 * 1024)]
    public async Task<IActionResult> ImportExcel(
        string taxCode,
        IFormFile file,
        [FromForm] string? kind = null,
        CancellationToken ct = default)
    {
        if (file == null || file.Length is <= 0 or > 25 * 1024 * 1024)
            return BadRequest(new { message = "Tệp Excel không hợp lệ (tối đa 25 MB)." });

        await using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ct);
        try
        {
            var res = await service.ImportExcelAsync(Scope.OrgId, taxCode.Trim(), file.FileName, ms.ToArray(), kind, ct);
            return Ok(res);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost("partners")]
    public async Task<IActionResult> UpsertPartner(string taxCode, [FromBody] UpsertPartnerRequest req, CancellationToken ct = default)
    {
        if (req == null || string.IsNullOrWhiteSpace(req.Name))
            return BadRequest(new { message = "Tên đối tượng không được để trống." });
        return await Save(() => repo.UpsertPartnerAsync(taxCode.Trim(), req with { FailIfExists = true }, ct));
    }

    [HttpPost("projects")]
    public async Task<IActionResult> UpsertProject(string taxCode, [FromBody] UpsertProjectRequest req, CancellationToken ct = default)
    {
        if (req == null || string.IsNullOrWhiteSpace(req.ProjectName))
            return BadRequest(new { message = "Tên công trình / vụ việc không được để trống." });
        return await Save(() => repo.UpsertProjectAsync(taxCode.Trim(), req with { FailIfExists = true }, ct));
    }

    [HttpPost("rules")]
    public Task<IActionResult> UpsertRule(string taxCode, [FromBody] UpsertRuleRequest req, CancellationToken ct = default) =>
        SaveRule(taxCode, req, isNew: true, ct);

    [HttpPut("rules/{ruleCode}")]
    public Task<IActionResult> UpdateRule(string taxCode, string ruleCode, [FromBody] UpsertRuleRequest req, CancellationToken ct = default) =>
        SaveRule(taxCode, req with { RuleCode = ruleCode }, isNew: false, ct);

    [HttpDelete("rules/{ruleCode}")]
    public async Task<IActionResult> DeleteRule(string taxCode, string ruleCode, CancellationToken ct = default) =>
        await repo.DeleteRuleAsync(taxCode.Trim(), ruleCode, ct) ? NoContent() : NotFound(new { message = "Không tìm thấy quy tắc, có thể đã bị xóa." });

    private async Task<IActionResult> SaveRule(string taxCode, UpsertRuleRequest req, bool isNew, CancellationToken ct)
    {
        if (req == null || string.IsNullOrWhiteSpace(req.TransactionName) || string.IsNullOrWhiteSpace(req.DebitAccount) || string.IsNullOrWhiteSpace(req.CreditAccount))
            return BadRequest(new { message = "Nghiệp vụ, TK Nợ và TK Có không được để trống." });
        return await Save(() => repo.UpsertRuleAsync(taxCode.Trim(), req with { FailIfExists = isNew }, ct));
    }

    private async Task<IActionResult> Save<T>(Func<Task<T>> save)
    {
        try { return Ok(await save()); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPost("rules/seed-template")]
    public async Task<IActionResult> SeedDefaultRules(string taxCode, CancellationToken ct = default)
    {
        var added = await repo.SeedDefaultRulesAsync(taxCode.Trim(), ct);
        return Ok(new { added });
    }

    [HttpGet("deltas/export")]
    public async Task<IActionResult> ExportPendingDeltas(string taxCode, [FromQuery] string? period = null, [FromQuery] DateTime? before = null, CancellationToken ct = default)
    {
        var (bytes, fileName, _) = await service.ExportPendingDeltaExcelAsync(taxCode.Trim(), period, before, ct);
        return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
    }

    [HttpPost("deltas/confirm-amis")]
    public async Task<IActionResult> ConfirmAmisDelta(string taxCode, [FromBody] ConfirmAmisDeltaRequest? req, CancellationToken ct = default)
    {
        var result = await service.ConfirmAmisDeltaAsync(Scope.OrgId, taxCode.Trim(), Actor, req ?? new ConfirmAmisDeltaRequest(null, null, null), ct);
        return Ok(result);
    }
}
