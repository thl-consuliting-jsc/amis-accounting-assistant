using AmisAssistant.Server.Modules.AccountingFlow.Application;
using AmisAssistant.Server.Modules.AccountingFlow.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace AmisAssistant.Server.Modules.AccountingFlow.Endpoints;

[ApiController]
[Route("api/accounting-flow/{taxCode}/step5")]
public sealed class Step5Controller(Step5ClassificationService service) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> GetPeriod(
        string taxCode,
        [FromQuery] int? month = null,
        [FromQuery] int? year = null,
        CancellationToken ct = default)
    {
        var now = DateTime.Now;
        int m = month is >= 1 and <= 12 ? month.Value : now.Month;
        int y = year is >= 2000 and <= 2100 ? year.Value : now.Year;
        return Ok(await service.GetOrEmptyAsync(taxCode.Trim(), m, y, ct));
    }

    [HttpPost("run")]
    public async Task<IActionResult> RunClassification(
        string taxCode,
        [FromQuery] int? month = null,
        [FromQuery] int? year = null,
        [FromQuery] bool preserveManualEdits = true,
        CancellationToken ct = default)
    {
        var now = DateTime.Now;
        int m = month is >= 1 and <= 12 ? month.Value : now.Month;
        int y = year is >= 2000 and <= 2100 ? year.Value : now.Year;
        return Ok(await service.RunClassificationAsync(taxCode.Trim(), m, y, preserveManualEdits, ct));
    }

    [HttpPut("entries/{entryId}")]
    public async Task<IActionResult> UpdateEntry(
        string taxCode,
        string entryId,
        [FromQuery] int month,
        [FromQuery] int year,
        [FromBody] UpdateStep5EntryRequest req,
        CancellationToken ct = default)
    {
        if (month is < 1 or > 12 || year is < 2000 or > 2100)
            return BadRequest(new { message = "Kỳ kế toán (tháng/năm) không hợp lệ." });
        var updated = await service.UpdateEntryAsync(taxCode.Trim(), month, year, entryId, req, ct);
        if (updated == null) return NotFound(new { message = "Không tìm thấy dòng hạch toán trong kỳ." });
        return Ok(updated);
    }
}
