using AmisAssistant.Server.Modules.AccountingFlow.Application;
using AmisAssistant.Server.Modules.AccountingFlow.Contracts;
using AmisAssistant.Server.Modules.AccountingFlow.Infrastructure;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace AmisAssistant.Server.Modules.AccountingFlow.Endpoints;

/// <summary>Màn hình tổng quan cho người dùng cuối: tình trạng 12 tháng, ô thả file chung và câu hỏi về khoản tiền.</summary>
[ApiController]
[Route("api/accounting-flow/{taxCode}/overview")]
public sealed class MonthOverviewController(MonthOverviewService service, IMonthSkipRepository skips) : ControllerBase
{
    private const long MaxFileBytes = 25 * 1024 * 1024;

    private Workspace Scope => (Workspace)HttpContext.Items[typeof(Workspace)]!;
    private string Actor => HttpContext.Items["actor"] as string ?? "unknown";
    private string Email => HttpContext.Items["actorEmail"] as string ?? Actor;

    [HttpGet]
    public async Task<IActionResult> GetYear(string taxCode, [FromQuery] int year, CancellationToken ct) =>
        year is < 2000 or > 2100
            ? BadRequest(new { message = "Năm không hợp lệ." })
            : Ok(await service.GetAsync(Scope.OrgId, taxCode, year, ct));

    [HttpPost("inspect"), RequestSizeLimit(100 * 1024 * 1024)]
    public async Task<IActionResult> InspectFiles(string taxCode, [FromForm] List<IFormFile> files, [FromQuery] int year, [FromQuery] int month, CancellationToken ct)
    {
        if (!ValidPeriod(year, month)) return BadRequest(new { message = "Tháng không hợp lệ." });
        if (files is not { Count: > 0 }) return BadRequest(new { message = "Vui lòng chọn ít nhất một file." });
        var results = new List<DocumentIntakeDto>(files.Count);
        foreach (var file in files)
        {
            if (file.Length is <= 0 or > MaxFileBytes)
                return BadRequest(new { message = $"File \"{file.FileName}\" bị rỗng hoặc lớn hơn 25 MB." });
            await using var ms = new MemoryStream();
            await file.CopyToAsync(ms, ct);
            results.Add(DocumentIntakeClassifier.Inspect(taxCode, file.FileName, ms.ToArray(), year, month));
        }
        return Ok(await service.FillKnownBanksAsync(taxCode, results, ct));
    }

    [HttpGet("questions")]
    public async Task<IActionResult> GetQuestions(string taxCode, [FromQuery] int year, [FromQuery] int month, CancellationToken ct) =>
        ValidPeriod(year, month)
            ? Ok(await service.GetQuestionsAsync(taxCode, month, year, ct))
            : BadRequest(new { message = "Tháng không hợp lệ." });

    [HttpPut("answers")]
    public async Task<IActionResult> SaveAnswer(string taxCode, [FromQuery] int year, [FromQuery] int month, [FromBody] List<MoneyAnswerRequest> req, CancellationToken ct)
    {
        if (!ValidPeriod(year, month)) return BadRequest(new { message = "Tháng không hợp lệ." });
        if (req.Count is 0 or > 2000) return BadRequest(new { message = "Chưa chọn khoản tiền nào." });
        try
        {
            var saved = await service.AnswerAsync(taxCode, month, year, req, Email, ct);
            return saved.Count > 0
                ? Ok(saved)
                : NotFound(new { message = "Các khoản tiền này không còn cần trả lời. Hãy tải lại trang." });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPut("skips")]
    public async Task<IActionResult> SaveSkip(string taxCode, [FromQuery] int year, [FromQuery] int month, [FromBody] MonthSkipRequest req, CancellationToken ct)
    {
        if (!ValidPeriod(year, month) || req.Row is not (MonthRow.Bank or MonthRow.Payroll))
            return BadRequest(new { message = "Mục báo không có chưa hợp lệ." });
        await skips.SetAsync(taxCode, year, month, req.Row, req.Skipped, Actor, ct);
        return NoContent();
    }

    private static bool ValidPeriod(int year, int month) => year is >= 2000 and <= 2100 && month is >= 1 and <= 12;
}
