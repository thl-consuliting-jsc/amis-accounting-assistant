using AmisAssistant.Server.Modules.FdiEInvoice;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace AmisAssistant.Server.Controllers.Invoicing;

[ApiController]
[Route("api/etax")]
[Route("api/fdi-einvoice")]
public sealed class FdiSyncScheduleController : ControllerBase
{
    private readonly FdiSyncSchedulerService _scheduler;
    private readonly FdiSyncRetryQueueService? _retryQueue;
    private readonly FdiSyncLeaseService? _leaseService;
    private HashSet<string> Permitted(bool sync) =>
        WorkspaceGate.CombinedCompanies((Workspace)HttpContext.Items[typeof(Workspace)]!, sync);
    private string ActorSub => (HttpContext.Items["actor"] as string) ?? "";
    private string ActorEmail => (HttpContext.Items["actorEmail"] as string) ?? ActorSub;
    private string ActorName => (HttpContext.Items["actorName"] as string) ?? ActorEmail;

    public FdiSyncScheduleController(
        FdiSyncSchedulerService scheduler,
        FdiSyncRetryQueueService? retryQueue = null,
        FdiSyncLeaseService? leaseService = null)
    {
        _scheduler = scheduler;
        _retryQueue = retryQueue;
        _leaseService = leaseService;
    }

    [HttpGet("schedules")]
    public Task<IActionResult> AllSchedules() =>
        Run(async () => Ok(await _scheduler.GetScheduleViewsAsync(allowedCompanies: Permitted(sync: false))));

    [HttpGet("companies/{taxCode}/schedules")]
    public Task<IActionResult> CompanySchedules(string taxCode) =>
        Run(async () => Ok(await _scheduler.GetScheduleViewsAsync(taxCode)));

    [HttpPut("companies/{taxCode}/schedules")]
    public Task<IActionResult> UpsertSchedule(string taxCode, [FromBody] FdiScheduleUpsertRequest request) =>
        Run(async () => Ok(await _scheduler.UpsertScheduleAsync(taxCode, request)));

    [HttpPost("schedules/{id}/toggle")]
    public Task<IActionResult> ToggleSchedule(string id, [FromBody] FdiScheduleToggleRequest request) =>
        RunForSchedules(new[] { id }, async () => await _scheduler.ToggleScheduleAsync(id.Trim(), request.Enabled) is { } updated
            ? Ok(updated)
            : NotFound(new { message = "Không tìm thấy lịch đồng bộ." }));

    [HttpDelete("schedules/{id}")]
    public Task<IActionResult> DeleteSchedule(string id) =>
        RunForSchedules(new[] { id }, async () => await _scheduler.DeleteScheduleAsync(id.Trim())
            ? Ok(new { success = true })
            : NotFound(new { message = "Không tìm thấy lịch đồng bộ." }));

    [HttpPost("schedules/{id}/run-now")]
    public Task<IActionResult> RunNow(string id, [FromBody] FdiRunScheduleNowRequest? request) =>
        RunForSchedules(new[] { id }, async () => Accepted(await _scheduler.TriggerScheduleNowAsync(
            id.Trim(), request?.Token, request?.TaxSessionId)));

    [HttpPost("schedules/batch-upsert")]
    public Task<IActionResult> BatchUpsert([FromBody] FdiBatchScheduleUpsertRequest request) =>
        Run(async () =>
        {
            if (request.TaxCodes is not { Count: > 0 } || request.Config == null)
                return BadRequest(new { message = "Thiếu danh sách MST hoặc cấu hình lịch." });
            var permitted = Permitted(sync: true);
            if (!request.TaxCodes.All(code => !string.IsNullOrWhiteSpace(code) && permitted.Contains(code.Trim())))
                return StatusCode(StatusCodes.Status403Forbidden);
            return Ok(await _scheduler.BatchUpsertSchedulesAsync(request));
        });

    [HttpPost("schedules/batch-run")]
    public Task<IActionResult> BatchRun([FromBody] FdiBatchScheduleIdsRequest request) =>
        RunForSchedules(request.ScheduleIds, async () => Accepted(await _scheduler.BatchRunSchedulesNowAsync(request.ScheduleIds)));

    [HttpPost("schedules/batch-toggle")]
    public Task<IActionResult> BatchToggle([FromBody] FdiBatchScheduleIdsRequest request) =>
        RunForSchedules(request.ScheduleIds, async () => Ok(new { updatedCount = await _scheduler.BatchToggleSchedulesAsync(request.ScheduleIds, request.Enabled ?? true) }));

    [HttpPost("schedules/batch-delete")]
    public Task<IActionResult> BatchDelete([FromBody] FdiBatchScheduleIdsRequest request) =>
        RunForSchedules(request.ScheduleIds, async () => Ok(new { deletedCount = await _scheduler.BatchDeleteSchedulesAsync(request.ScheduleIds) }));

    [HttpGet("companies/{taxCode}/coverage")]
    public Task<IActionResult> Coverage(string taxCode) =>
        Run(async () => Ok(await _scheduler.GetCompanyCoverageAsync(taxCode)));

    [HttpPost("companies/{taxCode}/catch-up-if-missing")]
    public Task<IActionResult> CatchUpIfMissing(string taxCode) =>
        Run(async () =>
        {
            if (_leaseService != null && !string.IsNullOrWhiteSpace(ActorSub))
            {
                var leaseResult = _leaseService.TryAcquire(taxCode, ActorSub, ActorEmail, ActorName);
                if (!leaseResult.Acquired)
                {
                    var currentRun = _scheduler.GetLatestRun(taxCode);
                    return Ok(new
                    {
                        triggered = false,
                        skippedReason = "LEASE_HELD_BY_OTHER",
                        tookOver = false,
                        holderEmail = leaseResult.Lease?.HolderEmail,
                        holderName = leaseResult.Lease?.HolderName,
                        lease = leaseResult.Lease,
                        run = currentRun
                    });
                }

                var run = await _scheduler.TriggerCatchUpIfMissingAsync(taxCode);
                if (run != null)
                {
                    _leaseService.AttachRunId(taxCode, run.RunId);
                }
                else
                {
                    _leaseService.Release(taxCode, ActorSub);
                }

                return Ok(new
                {
                    triggered = run != null,
                    tookOver = leaseResult.TookOver,
                    skippedReason = run == null ? "NO_MISSING_DATA" : (string?)null,
                    holderEmail = run != null ? ActorEmail : null,
                    holderName = run != null ? ActorName : null,
                    lease = run != null ? _leaseService.GetActiveLease(taxCode) : null,
                    run
                });
            }

            var fallbackRun = await _scheduler.TriggerCatchUpIfMissingAsync(taxCode);
            return Ok(new { triggered = fallbackRun != null, tookOver = false, run = fallbackRun });
        });

    [HttpGet("companies/{taxCode}/sync-lease")]
    public IActionResult SyncLeaseStatus(string taxCode)
    {
        var lease = _leaseService?.GetActiveLease(taxCode);
        return Ok(new
        {
            active = lease != null,
            isMine = lease != null && string.Equals(lease.HolderSub, ActorSub, StringComparison.OrdinalIgnoreCase),
            lease
        });
    }

    [HttpPost("companies/{taxCode}/sync-lease/heartbeat")]
    public IActionResult SyncLeaseHeartbeat(string taxCode)
    {
        if (_leaseService == null) return Ok(new { active = false, isMine = false, lease = (FdiSyncLeaseInfo?)null });
        var res = _leaseService.Heartbeat(taxCode, ActorSub, ActorEmail, ActorName);
        return Ok(new { active = res.Lease != null, isMine = res.Acquired, lease = res.Lease });
    }

    [HttpPost("companies/{taxCode}/sync-lease/release")]
    public IActionResult SyncLeaseRelease(string taxCode)
    {
        bool released = _leaseService?.Release(taxCode, ActorSub) ?? false;
        return Ok(new { released });
    }

    [HttpPost("companies/{taxCode}/onboarding-sync")]
    public Task<IActionResult> StartOnboardingSync(string taxCode, [FromBody] FdiOnboardingSyncRequest request) =>
        Run(async () => Accepted(await _scheduler.StartOnboardingAsync(taxCode, request)));

    [HttpGet("companies/{taxCode}/schedule-runs/latest")]
    public Task<IActionResult> LatestScheduleRun(string taxCode) =>
        Run(() => Task.FromResult<IActionResult>(Ok(_scheduler.GetLatestRun(taxCode))));

    [HttpGet("schedules/queue-summary")]
    public Task<IActionResult> QueueSummary() =>
        Run(() => Task.FromResult<IActionResult>(Ok(_scheduler.GetQueueSummary(Permitted(sync: false)))));

    [HttpPost("companies/{taxCode}/schedule-runs/cancel")]
    public Task<IActionResult> CancelCompanyScheduleRun(string taxCode) =>
        Run(async () => Ok(new { cancelled = await _scheduler.CancelCompanyRunAsync(taxCode) }));

    [HttpPost("schedules/stop-all")]
    public Task<IActionResult> StopAllScheduleRuns() =>
        Run(async () => Ok(new { stoppedCount = await _scheduler.StopCompanyRunsAsync(Permitted(sync: true)) }));

    [HttpGet("companies/{taxCode}/retry-queue")]
    public IActionResult CompanyRetryQueue(string taxCode) =>
        Ok(_retryQueue?.ListForCompany(taxCode) ?? Array.Empty<FdiRetryQueueItem>());

    [HttpPost("companies/{taxCode}/retry-queue/run-now")]
    public IActionResult RunRetryQueueNow(string taxCode) =>
        Ok(new { queuedCount = _retryQueue?.TriggerRetryNow(taxCode) ?? 0 });

    [HttpDelete("companies/{taxCode}/retry-queue/{itemId}")]
    public IActionResult DismissRetryQueueItem(string taxCode, string itemId) =>
        Ok(new { removed = _retryQueue?.DismissItem(taxCode, itemId) ?? false });

    private Task<IActionResult> RunForSchedules(IReadOnlyCollection<string>? ids, Func<Task<IActionResult>> action) =>
        Run(async () =>
        {
            if (ids is not { Count: > 0 }) return BadRequest(new { message = "Vui lòng chọn lịch đồng bộ." });
            if (!await _scheduler.CanManageSchedulesAsync(ids, Permitted(sync: true))) return NotFound();
            return await action();
        });

    private async Task<IActionResult> Run(Func<Task<IActionResult>> action)
    {
        try { return await action(); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (UnauthorizedAccessException ex) { return Unauthorized(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }
}
