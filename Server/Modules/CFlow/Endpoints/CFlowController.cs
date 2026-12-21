using System.Text;
using AmisAssistant.Server.Modules.CFlow.Application;
using AmisAssistant.Server.Modules.CFlow.Contracts;
using AmisAssistant.Server.Modules.CFlow.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace AmisAssistant.Server.Modules.CFlow.Endpoints;

[ApiController]
[Route("api/cflow/{taxCode}")]
public sealed class CFlowController(
    CFlowContractService service,
    ICFlowRepository repo) : ControllerBase
{
    private string ActorEmail => (HttpContext.Items["actorEmail"] as string)
        ?? (HttpContext.Items["actor"] as string)
        ?? "unknown";

    [HttpGet("projects")]
    public async Task<IActionResult> ListProjects(string taxCode, CancellationToken ct = default) =>
        Ok(await repo.GetProjectsAsync(taxCode, ct));

    [HttpPost("projects")]
    public async Task<IActionResult> UpsertProject(string taxCode, [FromBody] UpsertProjectRequest req, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.ProjectCode))
            return BadRequest(new { message = "Mã vụ việc (công trình) không được để trống." });

        var now = DateTime.UtcNow;
        var row = new ProjectRowDto(
            ProjectCode: req.ProjectCode.Trim(),
            CompanyTaxCode: taxCode.Trim(),
            ProjectName: string.IsNullOrWhiteSpace(req.ProjectName) ? req.ProjectCode.Trim() : req.ProjectName.Trim(),
            CustomerTaxCode: (req.CustomerTaxCode ?? "").Trim(),
            CustomerName: (req.CustomerName ?? "").Trim(),
            SiteAddress: (req.SiteAddress ?? "").Trim(),
            Year: req.Year is >= 2000 and <= 2100 ? req.Year.Value : now.Year,
            Status: string.IsNullOrWhiteSpace(req.Status) ? "dang thi cong" : req.Status.Trim(),
            OpeningWip154: req.OpeningWip154 ?? 0m,
            Notes: (req.Notes ?? "").Trim(),
            CreatedAtUtc: now,
            UpdatedAtUtc: now);

        await repo.UpsertProjectAsync(row, ct);
        return Ok(row);
    }

    [HttpGet("projects/pnl")]
    public async Task<IActionResult> ProjectPnL(string taxCode, [FromQuery] int? year = null, CancellationToken ct = default) =>
        Ok(await service.BuildProjectPnLAsync(taxCode, year, ct));

    [HttpGet("contracts")]
    public async Task<IActionResult> ListContracts(string taxCode, CancellationToken ct = default) =>
        Ok(await repo.GetContractsAsync(taxCode, ct));

    [HttpGet("milestones")]
    public async Task<IActionResult> ListMilestones(string taxCode, [FromQuery] string? contractId = null, CancellationToken ct = default) =>
        Ok(await repo.GetMilestonesAsync(taxCode, contractId, ct));

    [HttpPost("contracts/extract"), RequestSizeLimit(26 * 1024 * 1024)]
    public async Task<IActionResult> ExtractContract(
        string taxCode,
        IFormFile file,
        [FromForm] string? localOcrText = null,
        [FromForm] bool previewOnly = false,
        CancellationToken ct = default)
    {
        if (file == null || file.Length is <= 0 or > 25 * 1024 * 1024)
            return BadRequest(new { message = "Tệp hợp đồng không hợp lệ (tối đa 25 MB)." });

        await using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ct);
        var (sampleId, sha256, draft) = await service.ExtractDocumentAsync(
            taxCode.Trim(),
            file.FileName,
            file.ContentType ?? "application/octet-stream",
            ms.ToArray(),
            localOcrText,
            ct, previewOnly);

        return Ok(new { sampleId, fileSha256 = sha256, draft });
    }

    [HttpPost("contracts/batch-preview")]
    public async Task<IActionResult> PreviewBatch(string taxCode,[FromBody] BatchDraft[] items,CancellationToken ct)
    {
        try { return Ok(await service.PreviewBatchAsync(taxCode.Trim(),items,ct)); }
        catch (ArgumentException e) { return BadRequest(new {message=e.Message}); }
    }

    [HttpPost("contracts/batch-approve")]
    public async Task<IActionResult> ApproveBatch(string taxCode,[FromBody] ApproveContractRequest[] items,CancellationToken ct)
    {
        try
        {
            await service.ApproveBatchAsync(taxCode.Trim(),ActorEmail,items,ct);
            return Ok(new { count=items.Length });
        }
        catch (ArgumentException e) { return BadRequest(new {message=e.Message}); }
    }

    [HttpPost("contracts/approve")]
    public async Task<IActionResult> ApproveContract(string taxCode, [FromBody] ApproveContractRequest req, CancellationToken ct = default)
    {
        if (req == null) return BadRequest(new { message = "Thiếu dữ liệu duyệt hợp đồng." });
        try
        {
            var (contract, milestone, sample) = await service.ApproveAndSaveAsync(taxCode.Trim(), ActorEmail, req, ct);
            return Ok(new
            {
                contract,
                milestone,
                trainingSample = new
                {
                    sample.SampleId,
                    sample.EngineUsed,
                    sample.CorrectedFields,
                    sample.IsVerified
                }
            });
        }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpGet("training/stats")]
    public async Task<IActionResult> TrainingStats(string taxCode, CancellationToken ct = default) =>
        Ok(await service.GetTrainingStatsAsync(taxCode, ct));

    [HttpGet("training/export.jsonl")]
    public async Task<IActionResult> ExportTrainingJsonl(string taxCode, CancellationToken ct = default)
    {
        var jsonl = await service.ExportTrainingJsonlAsync(taxCode, ct);
        var bytes = Encoding.UTF8.GetBytes(jsonl);
        return File(bytes, "application/x-ndjson", $"THL_TrainingDataset_{taxCode}_{DateTime.UtcNow:yyyyMMdd}.jsonl");
    }
}
