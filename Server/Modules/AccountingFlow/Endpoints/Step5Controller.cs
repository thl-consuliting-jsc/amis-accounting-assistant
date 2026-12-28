using AmisAssistant.Server.Modules.AccountingFlow.Application;
using AmisAssistant.Server.Modules.AccountingFlow.Contracts;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace AmisAssistant.Server.Modules.AccountingFlow.Endpoints;

[ApiController]
[Route("api/accounting-flow/{taxCode}/step5")]
public sealed class Step5Controller(
    Step5ClassificationService service,
    PayrollReader payrollReader,
    Step6ExportService exportService) : ControllerBase
{
    private Workspace Scope => (Workspace)HttpContext.Items[typeof(Workspace)]!;
    private string Actor => (HttpContext.Items["actorEmail"] as string)
        ?? (HttpContext.Items["actor"] as string)
        ?? "unknown";

    [HttpGet]
    public async Task<IActionResult> GetPeriod(
        string taxCode,
        [FromQuery] int? month = null,
        [FromQuery] int? year = null,
        CancellationToken ct = default)
    {
        var (m, y) = ResolvePeriod(month, year);
        return Ok(await service.GetCurrentAsync(taxCode.Trim(), m, y, ct));
    }

    [HttpPost("run")]
    public async Task<IActionResult> RunClassification(
        string taxCode,
        [FromQuery] int? month = null,
        [FromQuery] int? year = null,
        [FromQuery] bool preserveManualEdits = true,
        CancellationToken ct = default)
    {
        var (m, y) = ResolvePeriod(month, year);
        var payroll = new PayrollInput(await payrollReader.ReadAsync(Scope.OrgId, taxCode.Trim(), m, y, ct));
        return Ok(await service.RunClassificationAsync(taxCode.Trim(), m, y, preserveManualEdits, ct, payroll));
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

    [HttpPost("entries/{entryId}/confirm")]
    public async Task<IActionResult> ConfirmEntry(string taxCode, string entryId, [FromQuery] int month, [FromQuery] int year, CancellationToken ct = default)
    {
        if (month is < 1 or > 12 || year is < 2000 or > 2100)
            return BadRequest(new { message = "Kỳ kế toán (tháng/năm) không hợp lệ." });
        var updated = await service.ConfirmEntryAsync(taxCode.Trim(), month, year, entryId, Actor, ct);
        return updated == null ? NotFound(new { message = "Không tìm thấy dòng hạch toán trong kỳ." }) : Ok(updated);
    }

    [HttpGet("checks")]
    public async Task<IActionResult> GetGate2Checks(
        string taxCode,
        [FromQuery] int? month = null,
        [FromQuery] int? year = null,
        CancellationToken ct = default)
    {
        var (m, y) = ResolvePeriod(month, year);
        return Ok(await service.EvaluateGate2Async(taxCode.Trim(), m, y, ct));
    }

    [HttpPost("submit")]
    public async Task<IActionResult> SubmitForApproval(
        string taxCode,
        [FromQuery] int? month = null,
        [FromQuery] int? year = null,
        CancellationToken ct = default)
    {
        var (m, y) = ResolvePeriod(month, year);
        try
        {
            return Ok(await service.SubmitForApprovalAsync(taxCode.Trim(), m, y, Actor, ct));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost("approve")]
    public async Task<IActionResult> ApprovePeriod(
        string taxCode,
        [FromQuery] int? month = null,
        [FromQuery] int? year = null,
        [FromBody] Gate3ActionRequest? req = null,
        CancellationToken ct = default)
    {
        var (m, y) = ResolvePeriod(month, year);
        try
        {
            return Ok(await service.ApprovePeriodAsync(taxCode.Trim(), m, y, Actor, req?.Note, ct));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost("reject")]
    public async Task<IActionResult> RejectPeriod(
        string taxCode,
        [FromQuery] int? month = null,
        [FromQuery] int? year = null,
        [FromBody] Gate3ActionRequest? req = null,
        CancellationToken ct = default)
    {
        var (m, y) = ResolvePeriod(month, year);
        try
        {
            return Ok(await service.RejectPeriodAsync(taxCode.Trim(), m, y, Actor, req?.Note, ct));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    private static int[]? ParseMonthsQuery(string? months)
    {
        if (string.IsNullOrWhiteSpace(months)) return null;
        var parsed = months
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => int.TryParse(s, out var v) ? v : 0)
            .Where(v => v is >= 1 and <= 12)
            .Distinct()
            .OrderBy(v => v)
            .ToArray();
        return parsed.Length > 0 ? parsed : null;
    }

    [HttpGet("export-vat")]
    public async Task<IActionResult> ExportVatWorkbook(
        string taxCode,
        [FromQuery] int? month = null,
        [FromQuery] int? year = null,
        [FromQuery] string? months = null,
        CancellationToken ct = default)
    {
        var (m, y) = ResolvePeriod(month, year);
        var selectedMonths = ParseMonthsQuery(months);
        try
        {
            var (bytes, fileName) = await exportService.BuildVatWorkbookAsync(taxCode.Trim(), m, y, ct, selectedMonths);
            return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("export-amis-zip")]
    public async Task<IActionResult> ExportAmisZip(
        string taxCode,
        [FromQuery] int? month = null,
        [FromQuery] int? year = null,
        [FromQuery] string? months = null,
        [FromQuery] bool allowBlocked = false,
        CancellationToken ct = default)
    {
        var (m, y) = ResolvePeriod(month, year);
        var selectedMonths = ParseMonthsQuery(months);
        if (!allowBlocked && await BlockedAsync(taxCode, y, selectedMonths ?? [m], ct) is { } blocked) return blocked;
        try
        {
            var (zipBytes, zipName, _) = await exportService.BuildAmisPackageZipAsync(taxCode.Trim(), m, y, ct, selectedMonths);
            return File(zipBytes, "application/zip", zipName);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost("publish-drive")]
    public async Task<IActionResult> PublishToDrive(
        string taxCode,
        [FromQuery] int? month = null,
        [FromQuery] int? year = null,
        [FromQuery] bool allowBlocked = false,
        CancellationToken ct = default)
    {
        var (m, y) = ResolvePeriod(month, year);
        if (!allowBlocked && await BlockedAsync(taxCode, y, [m], ct) is { } blocked) return blocked;
        try
        {
            return Ok(await exportService.PublishToDriveAsync(Scope.OrgId, taxCode.Trim(), m, y, ct));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>409 để màn hình hỏi lại người dùng trước khi xuất kỳ còn lỗi chặn.</summary>
    private async Task<IActionResult?> BlockedAsync(string taxCode, int year, int[] months, CancellationToken ct)
    {
        var blocked = await service.BlockedMonthsAsync(taxCode, year, months, ct);
        return blocked.Count == 0 ? null : Conflict(new { message = $"Còn lỗi chặn ở {string.Join(", ", blocked)}. Nhập AMIS lúc này có thể sai sổ." });
    }

    private static (int Month, int Year) ResolvePeriod(int? month, int? year)
    {
        var now = DateTime.Now;
        int m = month is >= 1 and <= 12 ? month.Value : now.Month;
        int y = year is >= 2000 and <= 2100 ? year.Value : now.Year;
        return (m, y);
    }
}
