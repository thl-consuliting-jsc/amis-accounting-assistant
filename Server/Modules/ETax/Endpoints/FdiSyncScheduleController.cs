using AmisAssistant.Server.Modules.FdiEInvoice;
using Microsoft.AspNetCore.Mvc;

namespace AmisAssistant.Server.Controllers.Invoicing;

[ApiController]
[Route("api/etax")]
[Route("api/fdi-einvoice")]
public sealed class FdiSyncScheduleController : ControllerBase
{
    private readonly FdiSyncSchedulerService _scheduler;

    public FdiSyncScheduleController(FdiSyncSchedulerService scheduler)
    {
        _scheduler = scheduler;
    }

    [HttpGet("schedules")]
    public Task<IActionResult> AllSchedules() =>
        Run(async () => Ok(await _scheduler.GetScheduleViewsAsync()));

    [HttpGet("companies/{taxCode}/schedules")]
    public Task<IActionResult> CompanySchedules(string taxCode) =>
        Run(async () => Ok(await _scheduler.GetScheduleViewsAsync(taxCode)));

    [HttpPut("companies/{taxCode}/schedules")]
    public Task<IActionResult> UpsertSchedule(string taxCode, [FromBody] FdiScheduleUpsertRequest request) =>
        Run(async () => Ok(await _scheduler.UpsertScheduleAsync(taxCode, request)));

    [HttpPost("schedules/{id}/toggle")]
    public Task<IActionResult> ToggleSchedule(string id, [FromBody] FdiScheduleToggleRequest request) =>
        Run(async () => await _scheduler.ToggleScheduleAsync(id, request.Enabled) is { } updated
            ? Ok(updated)
            : NotFound(new { message = "Không tìm thấy lịch đồng bộ." }));

    [HttpDelete("schedules/{id}")]
    public Task<IActionResult> DeleteSchedule(string id) =>
        Run(async () => await _scheduler.DeleteScheduleAsync(id)
            ? Ok(new { success = true })
            : NotFound(new { message = "Không tìm thấy lịch đồng bộ." }));

    [HttpPost("schedules/{id}/run-now")]
    public Task<IActionResult> RunNow(string id, [FromBody] FdiRunScheduleNowRequest? request) =>
        Run(async () => Accepted(await _scheduler.TriggerScheduleNowAsync(
            id, request?.Token, request?.TaxSessionId)));

    [HttpPost("schedules/batch-upsert")]
    public Task<IActionResult> BatchUpsert([FromBody] FdiBatchScheduleUpsertRequest request) =>
        Run(async () => Ok(await _scheduler.BatchUpsertSchedulesAsync(request)));

    [HttpPost("schedules/batch-run")]
    public Task<IActionResult> BatchRun([FromBody] FdiBatchScheduleIdsRequest request) =>
        Run(async () => Accepted(await _scheduler.BatchRunSchedulesNowAsync(request.ScheduleIds)));

    [HttpPost("schedules/batch-toggle")]
    public Task<IActionResult> BatchToggle([FromBody] FdiBatchScheduleIdsRequest request) =>
        Run(async () => Ok(new { updatedCount = await _scheduler.BatchToggleSchedulesAsync(request.ScheduleIds, request.Enabled ?? true) }));

    [HttpPost("schedules/batch-delete")]
    public Task<IActionResult> BatchDelete([FromBody] FdiBatchScheduleIdsRequest request) =>
        Run(async () => Ok(new { deletedCount = await _scheduler.BatchDeleteSchedulesAsync(request.ScheduleIds) }));

    [HttpGet("companies/{taxCode}/coverage")]
    public Task<IActionResult> Coverage(string taxCode) =>
        Run(async () => Ok(await _scheduler.GetCompanyCoverageAsync(taxCode)));

    [HttpPost("companies/{taxCode}/onboarding-sync")]
    public Task<IActionResult> StartOnboardingSync(string taxCode, [FromBody] FdiOnboardingSyncRequest request) =>
        Run(async () => Accepted(await _scheduler.StartOnboardingAsync(taxCode, request)));

    [HttpGet("companies/{taxCode}/schedule-runs/latest")]
    public Task<IActionResult> LatestScheduleRun(string taxCode) =>
        Run(() => Task.FromResult<IActionResult>(Ok(_scheduler.GetLatestRun(taxCode))));

    [HttpGet("schedules/queue-summary")]
    public Task<IActionResult> QueueSummary() =>
        Run(() => Task.FromResult<IActionResult>(Ok(_scheduler.GetQueueSummary())));

    [HttpPost("companies/{taxCode}/schedule-runs/cancel")]
    public Task<IActionResult> CancelCompanyScheduleRun(string taxCode) =>
        Run(async () => Ok(new { cancelled = await _scheduler.CancelCompanyRunAsync(taxCode) }));

    [HttpPost("schedules/stop-all")]
    public Task<IActionResult> StopAllScheduleRuns() =>
        Run(async () => Ok(new { stoppedCount = await _scheduler.StopAllRunsAsync() }));

    private async Task<IActionResult> Run(Func<Task<IActionResult>> action)
    {
        try { return await action(); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (UnauthorizedAccessException ex) { return Unauthorized(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }
}
