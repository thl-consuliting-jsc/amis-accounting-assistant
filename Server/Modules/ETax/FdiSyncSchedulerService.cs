using System.Collections.Concurrent;
using System.Threading.Channels;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;

namespace AmisAssistant.Server.Modules.FdiEInvoice;

public sealed record FdiScheduleRunStatus(
    Guid RunId,
    string CompanyTaxCode,
    string Mode, // SCHEDULED | MANUAL_NOW | ONBOARDING | AUTH_RESUME
    string Status, // PENDING | RUNNING | COMPLETED | PARTIAL | FAILED | NEED_REAUTH | SKIPPED | CANCELLED
    string Phase, // FAST_READY | BACKFILL | INCREMENTAL | FINALIZING | DONE
    int TotalChunks,
    int CompletedChunks,
    int SkippedChunks,
    int TotalFetched,
    bool FastReadyCompleted,
    string ProgressMessage,
    DateTime StartedAtUtc,
    DateTime? FinishedAtUtc = null,
    string? Error = null);

public sealed record FdiSchedulerQueueSummary(
    int WorkerCount,
    int RunningCount,
    int QueuedCount,
    List<string> RunningCompanies,
    List<string> QueuedCompanies,
    List<FdiScheduleRunStatus> ActiveRuns);

public sealed class FdiScheduleViewDto
{
    public string Id { get; set; } = "";
    public string CompanyTaxCode { get; set; } = "";
    public string CompanyName { get; set; } = "";
    public string ScheduleName { get; set; } = "";
    public string TargetGroup { get; set; } = "ALL";
    public bool Enabled { get; set; }

    public string Frequency { get; set; } = "DAILY";
    public List<string> TimeSlots { get; set; } = new();
    public List<int> DaysOfWeek { get; set; } = new();
    public bool CatchUpOnStartup { get; set; }
    public bool AutoResumeOnLogin { get; set; }
    public int OverlapDays { get; set; }
    public int ChunkDays { get; set; }

    public string InvoicePreset { get; set; } = FdiInvoicePresetConstants.StandardB2B;
    public bool PurchaseRegular { get; set; }
    public bool PurchaseSco { get; set; }
    public bool SoldRegular { get; set; }
    public bool SoldSco { get; set; }
    public string SyncDepth { get; set; } = FdiSyncDepthConstants.Full;
    public bool AutoVerifySuppliers { get; set; }

    public bool TaxToKhaiDvc { get; set; }
    public bool TaxToKhaiTdt { get; set; }
    public bool TaxGiayNopTien { get; set; }
    public bool TaxSeasonPeakDaily { get; set; }

    public DateTime? AnchorFromDate { get; set; }
    public bool InitialSyncCompleted { get; set; }

    public string ConnectionState { get; set; } = "READY";
    public string LastRunStatus { get; set; } = "IDLE";
    public DateTime? LastRunAt { get; set; }
    public string? LastError { get; set; }
    public int RetryCount { get; set; }
    public DateTime? NextRetryAt { get; set; }
    public DateTime? NextScheduledAt { get; set; }

    public bool IsTaxPeakSeasonNow { get; set; }
    public string NextPlannedRangeText { get; set; } = "";
    public List<StreamCoverageSummaryDto> Streams { get; set; } = new();
    public FdiScheduleRunStatus? ActiveRun { get; set; }
}

public sealed class FdiSyncSchedulerService : BackgroundService, IFdiAuthResumeNotifier
{
    private const int DefaultMaxParallelCompanyWorkers = 4;

    private sealed record SchedulerWorkItem(
        Guid RunId,
        string CompanyTaxCode,
        string Mode,
        string? ScheduleId = null,
        string? ExplicitToken = null,
        string? ExplicitTaxSessionId = null,
        FdiOnboardingSyncRequest? OnboardingRequest = null);

    private readonly Channel<SchedulerWorkItem> _workChannel = Channel.CreateUnbounded<SchedulerWorkItem>();
    private readonly ConcurrentDictionary<string, FdiScheduleRunStatus> _latestRuns = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _runningCompanies = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, int> _queuedCompanies = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _activeRunCts = new(StringComparer.OrdinalIgnoreCase);
    private readonly ISyncScheduleRepository _scheduleRepo;
    private readonly IEInvoiceRepository _einvoiceRepo;
    private readonly TaxPortalSessionStore _taxSessions;
    private readonly FdiCompanySyncGate _companyGate;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<FdiSyncSchedulerService> _logger;
    private readonly int _workerCount;
    private int _pendingQueueCount;
    private long _stopEpoch = 1;

    public FdiSyncSchedulerService(
        ISyncScheduleRepository scheduleRepo,
        IEInvoiceRepository einvoiceRepo,
        TaxPortalSessionStore taxSessions,
        IServiceScopeFactory scopeFactory,
        ILogger<FdiSyncSchedulerService> logger,
        FdiCompanySyncGate? companyGate = null,
        IConfiguration? configuration = null)
    {
        _scheduleRepo = scheduleRepo;
        _einvoiceRepo = einvoiceRepo;
        _taxSessions = taxSessions;
        _scopeFactory = scopeFactory;
        _logger = logger;
        _companyGate = companyGate ?? new FdiCompanySyncGate();
        int configured = int.TryParse(configuration?["FdiEInvoice:MaxParallelScheduleWorkers"], out var parsed)
            ? parsed : DefaultMaxParallelCompanyWorkers;
        _workerCount = Math.Clamp(configured, 2, 8);
    }

    public FdiScheduleRunStatus? GetLatestRun(string taxCode) =>
        _latestRuns.TryGetValue(FdiSuiteService.TaxCode(taxCode), out var run) ? run : null;

    public FdiSchedulerQueueSummary GetQueueSummary(IReadOnlySet<string>? allowedCompanies = null)
    {
        bool Allowed(string code) => allowedCompanies == null || allowedCompanies.Contains(code);
        var running = _runningCompanies.Keys.Where(Allowed).OrderBy(x => x).ToList();
        var queued = _queuedCompanies.Where(kv => kv.Value > 0 && Allowed(kv.Key)).ToList();
        var activeRuns = _latestRuns.Values
            .Where(r => Allowed(r.CompanyTaxCode))
            .Where(r => r.Status is "RUNNING" or "PENDING")
            .OrderByDescending(r => r.Status == "RUNNING")
            .ThenBy(r => r.StartedAtUtc)
            .ToList();
        return new FdiSchedulerQueueSummary(
            WorkerCount: _workerCount,
            RunningCount: running.Count,
            QueuedCount: queued.Sum(kv => kv.Value),
            RunningCompanies: running,
            QueuedCompanies: queued.Select(kv => kv.Key).OrderBy(x => x).ToList(),
            ActiveRuns: activeRuns);
    }

    public async Task<bool> CancelCompanyRunAsync(string taxCode)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        bool cancelled = false;

        if (_activeRunCts.TryRemove(taxCode, out var cts))
        {
            cancelled = true;
            try { cts.Cancel(); } catch { }
        }

        // Xóa khỏi hàng đợi nếu đang chờ
        if (IsCompanyQueued(taxCode))
        {
            var kept = new List<SchedulerWorkItem>();
            while (_workChannel.Reader.TryRead(out var pendingItem))
            {
                Interlocked.Exchange(ref _pendingQueueCount, Math.Max(0, _pendingQueueCount - 1));
                DecrementQueued(pendingItem.CompanyTaxCode);
                if (pendingItem.CompanyTaxCode.Equals(taxCode, StringComparison.OrdinalIgnoreCase))
                {
                    cancelled = true;
                }
                else
                {
                    kept.Add(pendingItem);
                }
            }
            foreach (var item in kept)
            {
                Interlocked.Increment(ref _pendingQueueCount);
                _queuedCompanies.AddOrUpdate(item.CompanyTaxCode, 1, (_, cur) => cur + 1);
                _workChannel.Writer.TryWrite(item);
            }
        }

        if (_latestRuns.TryGetValue(taxCode, out var cur) && cur.Status is "PENDING" or "RUNNING")
        {
            cancelled = true;
            _latestRuns[taxCode] = cur with
            {
                Status = "CANCELLED",
                Phase = "DONE",
                FinishedAtUtc = DateTime.UtcNow,
                Error = "Đã dừng đồng bộ theo yêu cầu người dùng.",
                ProgressMessage = $"[{taxCode}] Đã dừng đồng bộ theo yêu cầu."
            };
        }

        if (cancelled)
            await HealInterruptedScheduleAsync(taxCode, null, "PARTIAL", "Đã dừng đồng bộ theo yêu cầu người dùng.");

        return cancelled;
    }

    public async Task<int> StopCompanyRunsAsync(IReadOnlySet<string> allowedCompanies)
    {
        // A workspace request must never reset the global worker epoch or clear other companies' jobs.
        var active = _activeRunCts.Keys.Concat(_queuedCompanies.Keys)
            .Concat(_latestRuns.Values.Where(r => r.Status is "PENDING" or "RUNNING").Select(r => r.CompanyTaxCode))
            .Where(allowedCompanies.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        int stopped = 0;
        foreach (var code in active)
            if (await CancelCompanyRunAsync(code)) stopped++;
        await AdvanceAllDueSchedulesAfterManualStopAsync(allowedCompanies);
        return stopped;
    }

    public async Task<int> StopAllRunsAsync()
    {
        Interlocked.Increment(ref _stopEpoch);
        var affected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        while (_workChannel.Reader.TryRead(out var dropped))
        {
            Interlocked.Exchange(ref _pendingQueueCount, Math.Max(0, _pendingQueueCount - 1));
            DecrementQueued(dropped.CompanyTaxCode);
            affected.Add(dropped.CompanyTaxCode);
        }
        Interlocked.Exchange(ref _pendingQueueCount, 0);
        _queuedCompanies.Clear();

        foreach (var kv in _activeRunCts.ToArray())
        {
            affected.Add(kv.Key);
            try { kv.Value.Cancel(); } catch { }
        }

        DateTime nowUtc = DateTime.UtcNow;
        foreach (var kv in _latestRuns.ToArray())
        {
            if (kv.Value.Status is "PENDING" or "RUNNING")
            {
                affected.Add(kv.Key);
                _latestRuns[kv.Key] = kv.Value with
                {
                    Status = "CANCELLED",
                    Phase = "DONE",
                    FinishedAtUtc = nowUtc,
                    Error = "Đã dừng toàn bộ hàng đợi đồng bộ.",
                    ProgressMessage = $"[{kv.Key}] Đã dừng đồng bộ."
                };
            }
        }

        await AdvanceAllDueSchedulesAfterManualStopAsync();
        return affected.Count;
    }

    private async Task AdvanceAllDueSchedulesAfterManualStopAsync(IReadOnlySet<string>? allowedCompanies = null)
    {
        try
        {
            DateTime nowUtc = DateTime.UtcNow;
            var allSchedules = await _scheduleRepo.GetSchedulesAsync();
            foreach (var s in allSchedules)
            {
                if (allowedCompanies != null && !allowedCompanies.Contains(s.CompanyTaxCode)) continue;
                bool wasRunning = string.Equals(s.LastRunStatus, "RUNNING", StringComparison.OrdinalIgnoreCase);
                bool wasDue = FdiSyncPlanner.IsScheduleDueOrMissedOnStartup(s, nowUtc);
                if (!wasRunning && !wasDue) continue;

                if (wasRunning)
                {
                    s.LastRunStatus = "PARTIAL";
                    s.LastError = "Đã dừng đồng bộ theo yêu cầu người dùng.";
                }
                s.RetryCount = 0;
                s.NextRetryAt = null;
                s.NextScheduledAt = FdiSyncPlanner.ComputeNextScheduledAtUtc(s, nowUtc);
                await _scheduleRepo.UpsertScheduleAsync(s);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not advance schedules after manual stop");
        }
    }

    public async Task<bool> CanManageSchedulesAsync(IEnumerable<string> ids, IReadOnlySet<string> allowedCompanies)
    {
        foreach (var id in ids.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(id)) return false;
            var schedule = await _scheduleRepo.GetScheduleByIdAsync(id.Trim());
            if (schedule == null || !allowedCompanies.Contains(schedule.CompanyTaxCode)) return false;
        }
        return true;
    }

    public async Task<List<FdiScheduleViewDto>> GetScheduleViewsAsync(string? companyTaxCode = null,
        IReadOnlySet<string>? allowedCompanies = null)
    {
        string? normTax = string.IsNullOrWhiteSpace(companyTaxCode) ? null : FdiSuiteService.TaxCode(companyTaxCode);
        var companies = (await _einvoiceRepo.GetCompaniesAsync())
            .ToDictionary(c => c.TaxCode, c => c, StringComparer.OrdinalIgnoreCase);
        var schedules = await _scheduleRepo.GetSchedulesAsync(normTax);

        DateTime todayLocal = GetLocalToday();
        bool isTaxPeak = FdiSyncPlanner.IsTaxPeakSeason(todayLocal);
        var views = new List<FdiScheduleViewDto>(schedules.Count);

        foreach (var s in schedules)
        {
            if (allowedCompanies != null && !allowedCompanies.Contains(s.CompanyTaxCode)) continue;
            var coverage = await _scheduleRepo.GetCoverageAsync(s.CompanyTaxCode);
            DateTime anchor = (s.AnchorFromDate ?? new DateTime(todayLocal.Year, todayLocal.Month, 1)).Date;
            var summaries = BuildStreamSummaries(s, anchor, todayLocal, coverage);

            var enabledPlanned = summaries.Where(x => x.Enabled && x.PlannedFrom.HasValue).ToList();
            string nextRangeText = enabledPlanned.Count > 0
                ? $"Dự kiến lấy {enabledPlanned.Min(x => x.PlannedFrom!.Value):dd/MM/yyyy} → {todayLocal:dd/MM/yyyy} (gối đầu {s.OverlapDays} ngày)"
                : "Chưa bật luồng dữ liệu nào";

            companies.TryGetValue(s.CompanyTaxCode, out var comp);
            _latestRuns.TryGetValue(s.CompanyTaxCode, out var activeRun);

            views.Add(new FdiScheduleViewDto
            {
                Id = s.Id,
                CompanyTaxCode = s.CompanyTaxCode,
                CompanyName = comp?.CompanyName ?? $"MST {s.CompanyTaxCode}",
                ScheduleName = string.IsNullOrWhiteSpace(s.ScheduleName) ? (comp?.CompanyName ?? s.CompanyTaxCode) : s.ScheduleName,
                TargetGroup = s.TargetGroup,
                Enabled = s.Enabled,
                Frequency = s.Frequency,
                TimeSlots = s.TimeSlots,
                DaysOfWeek = s.DaysOfWeek,
                CatchUpOnStartup = s.CatchUpOnStartup,
                AutoResumeOnLogin = s.AutoResumeOnLogin,
                OverlapDays = s.OverlapDays,
                ChunkDays = s.ChunkDays,
                InvoicePreset = s.InvoicePreset,
                PurchaseRegular = s.PurchaseRegular,
                PurchaseSco = s.PurchaseSco,
                SoldRegular = s.SoldRegular,
                SoldSco = s.SoldSco,
                SyncDepth = s.SyncDepth,
                AutoVerifySuppliers = s.AutoVerifySuppliers,
                TaxToKhaiDvc = s.TaxToKhaiDvc,
                TaxToKhaiTdt = s.TaxToKhaiTdt,
                TaxGiayNopTien = s.TaxGiayNopTien,
                TaxSeasonPeakDaily = s.TaxSeasonPeakDaily,
                AnchorFromDate = anchor,
                InitialSyncCompleted = s.InitialSyncCompleted,
                ConnectionState = s.ConnectionState,
                LastRunStatus = s.LastRunStatus,
                LastRunAt = s.LastRunAt,
                LastError = s.LastError,
                RetryCount = s.RetryCount,
                NextRetryAt = s.NextRetryAt,
                NextScheduledAt = s.NextScheduledAt,
                IsTaxPeakSeasonNow = isTaxPeak,
                NextPlannedRangeText = nextRangeText,
                Streams = summaries,
                ActiveRun = activeRun
            });
        }

        return views;
    }

    public async Task<List<StreamCoverageSummaryDto>> GetCompanyCoverageAsync(string taxCode)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        var schedules = await _scheduleRepo.GetSchedulesAsync(taxCode);
        var coverage = await _scheduleRepo.GetCoverageAsync(taxCode);
        DateTime todayLocal = GetLocalToday();
        var primary = schedules.FirstOrDefault() ?? new SyncScheduleEntity
        {
            CompanyTaxCode = taxCode,
            AnchorFromDate = new DateTime(todayLocal.Year, todayLocal.Month, 1)
        };
        DateTime anchor = (primary.AnchorFromDate ?? new DateTime(todayLocal.Year, todayLocal.Month, 1)).Date;
        return BuildStreamSummaries(primary, anchor, todayLocal, coverage);
    }

    public async Task<FdiScheduleViewDto> UpsertScheduleAsync(string taxCode, FdiScheduleUpsertRequest req)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        SyncScheduleEntity? existing;
        if (!string.IsNullOrWhiteSpace(req.Id))
        {
            existing = await _scheduleRepo.GetScheduleByIdAsync(req.Id.Trim());
            if (existing == null || !existing.CompanyTaxCode.Equals(taxCode, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Không tìm thấy lịch đồng bộ của MST này.");
        }
        else
        {
            existing = (await _scheduleRepo.GetSchedulesAsync(taxCode)).FirstOrDefault(x =>
                x.TargetGroup.Equals(req.TargetGroup, StringComparison.OrdinalIgnoreCase));
        }
        var companies = await _einvoiceRepo.GetCompaniesAsync();
        var company = companies.FirstOrDefault(c => c.TaxCode.Equals(taxCode, StringComparison.OrdinalIgnoreCase));
        if (company == null)
        {
            company = await _einvoiceRepo.UpsertCompanyAsync(new CompanyAccountEntity
            {
                TaxCode = taxCode,
                CompanyName = string.IsNullOrWhiteSpace(req.ScheduleName) ? $"MST {taxCode}" : req.ScheduleName.Trim()
            });
        }

        var entity = existing ?? new SyncScheduleEntity { CompanyTaxCode = taxCode };
        entity.CompanyTaxCode = taxCode;
        entity.ScheduleName = string.IsNullOrWhiteSpace(req.ScheduleName) ? company.CompanyName : req.ScheduleName.Trim();
        entity.TargetGroup = NormalizeTargetGroup(req.TargetGroup);
        entity.Enabled = req.Enabled;
        entity.Frequency = string.IsNullOrWhiteSpace(req.Frequency) ? "DAILY" : req.Frequency.Trim().ToUpperInvariant();
        entity.TimeSlots = NormalizeTimeSlots(req.TimeSlots);
        entity.DaysOfWeek = req.DaysOfWeek is { Count: > 0 }
            ? req.DaysOfWeek.Select(d => ((d % 7) + 7) % 7).Distinct().OrderBy(d => d).ToList()
            : new List<int> { 1, 2, 3, 4, 5 };
        entity.CatchUpOnStartup = req.CatchUpOnStartup;
        entity.AutoResumeOnLogin = req.AutoResumeOnLogin;
        entity.OverlapDays = Math.Clamp(req.OverlapDays, 0, 60);
        entity.ChunkDays = Math.Clamp(req.ChunkDays, 3, 30);

        entity.PurchaseRegular = req.PurchaseRegular;
        entity.PurchaseSco = req.PurchaseSco;
        entity.SoldRegular = req.SoldRegular;
        entity.SoldSco = req.SoldSco;
        entity.InvoicePreset = FdiInvoicePresetConstants.DetectPreset(
            req.PurchaseRegular, req.PurchaseSco, req.SoldRegular, req.SoldSco);
        entity.SyncDepth = FdiSyncDepthConstants.Normalize(req.SyncDepth);
        entity.AutoVerifySuppliers = req.AutoVerifySuppliers;

        entity.TaxToKhaiDvc = req.TaxToKhaiDvc;
        entity.TaxToKhaiTdt = req.TaxToKhaiTdt;
        entity.TaxGiayNopTien = req.TaxGiayNopTien;
        entity.TaxSeasonPeakDaily = req.TaxSeasonPeakDaily;

        if (req.AnchorFromDate.HasValue)
            entity.AnchorFromDate = req.AnchorFromDate.Value.Date;
        else if (!entity.AnchorFromDate.HasValue)
            entity.AnchorFromDate = new DateTime(GetLocalToday().Year, GetLocalToday().Month, 1);

        if (entity.GetEnabledInvoiceStreams().Count == 0 && entity.GetEnabledTaxStreams().Count == 0)
            throw new ArgumentException("Vui lòng bật ít nhất một luồng Hóa đơn hoặc Tờ khai/Giấy nộp tiền trong lịch đồng bộ.");

        entity.NextScheduledAt = FdiSyncPlanner.ComputeNextScheduledAtUtc(entity, DateTime.UtcNow);
        var saved = await _scheduleRepo.UpsertScheduleAsync(entity);

        return (await GetScheduleViewsAsync(taxCode)).First(x => x.Id == saved.Id);
    }

    public async Task<FdiScheduleViewDto?> ToggleScheduleAsync(string id, bool enabled)
    {
        var schedule = await _scheduleRepo.GetScheduleByIdAsync(id);
        if (schedule == null) return null;

        schedule.Enabled = enabled;
        schedule.NextScheduledAt = enabled
            ? FdiSyncPlanner.ComputeNextScheduledAtUtc(schedule, DateTime.UtcNow)
            : null;
        if (!enabled) schedule.NextRetryAt = null;
        await _scheduleRepo.UpsertScheduleAsync(schedule);

        return (await GetScheduleViewsAsync(schedule.CompanyTaxCode)).FirstOrDefault(x => x.Id == schedule.Id);
    }

    public Task<bool> DeleteScheduleAsync(string id) => _scheduleRepo.DeleteScheduleAsync(id);

    public async Task<List<FdiScheduleViewDto>> BatchUpsertSchedulesAsync(FdiBatchScheduleUpsertRequest req)
    {
        var distinctTaxCodes = (req.TaxCodes ?? new List<string>())
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(FdiSuiteService.TaxCode)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (distinctTaxCodes.Count == 0)
            throw new ArgumentException("Vui lòng chọn ít nhất một doanh nghiệp để áp dụng lịch đồng bộ.");

        var results = new List<FdiScheduleViewDto>(distinctTaxCodes.Count);
        foreach (var taxCode in distinctTaxCodes)
        {
            var perCompanyReq = new FdiScheduleUpsertRequest
            {
                Id = null,
                ScheduleName = distinctTaxCodes.Count == 1 ? req.Config.ScheduleName : null,
                TargetGroup = req.Config.TargetGroup,
                Enabled = req.Config.Enabled,
                Frequency = req.Config.Frequency,
                TimeSlots = req.Config.TimeSlots,
                DaysOfWeek = req.Config.DaysOfWeek,
                CatchUpOnStartup = req.Config.CatchUpOnStartup,
                AutoResumeOnLogin = req.Config.AutoResumeOnLogin,
                OverlapDays = req.Config.OverlapDays,
                ChunkDays = req.Config.ChunkDays,
                InvoicePreset = req.Config.InvoicePreset,
                PurchaseRegular = req.Config.PurchaseRegular,
                PurchaseSco = req.Config.PurchaseSco,
                SoldRegular = req.Config.SoldRegular,
                SoldSco = req.Config.SoldSco,
                SyncDepth = req.Config.SyncDepth,
                AutoVerifySuppliers = req.Config.AutoVerifySuppliers,
                TaxToKhaiDvc = req.Config.TaxToKhaiDvc,
                TaxToKhaiTdt = req.Config.TaxToKhaiTdt,
                TaxGiayNopTien = req.Config.TaxGiayNopTien,
                TaxSeasonPeakDaily = req.Config.TaxSeasonPeakDaily,
                AnchorFromDate = req.Config.AnchorFromDate
            };

            var saved = await UpsertScheduleAsync(taxCode, perCompanyReq);
            results.Add(saved);

            if (req.RunNow)
            {
                TryEnqueueSilent(new SchedulerWorkItem(
                    Guid.NewGuid(), saved.CompanyTaxCode, "MANUAL_NOW", ScheduleId: saved.Id));
            }
        }

        return results;
    }

    public async Task<List<FdiScheduleRunStatus>> BatchRunSchedulesNowAsync(IEnumerable<string> ids)
    {
        var distinctIds = (ids ?? Array.Empty<string>())
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (distinctIds.Count == 0)
            throw new ArgumentException("Vui lòng chọn ít nhất một lịch công ty để chạy đồng bộ.");

        var companies = (await _einvoiceRepo.GetCompaniesAsync())
            .ToDictionary(c => c.TaxCode, c => c, StringComparer.OrdinalIgnoreCase);

        // Ưu tiên xếp các công ty đã có sẵn Token hoặc mật khẩu lên đầu hàng đợi đa luồng để chạy ra dữ liệu ngay
        var schedules = new List<SyncScheduleEntity>(distinctIds.Count);
        foreach (var id in distinctIds)
        {
            var schedule = await _scheduleRepo.GetScheduleByIdAsync(id);
            if (schedule != null) schedules.Add(schedule);
        }

        var orderedSchedules = schedules
            .OrderByDescending(s =>
            {
                companies.TryGetValue(s.CompanyTaxCode, out var c);
                if (!string.IsNullOrWhiteSpace(c?.SavedToken)) return 2;
                if (!string.IsNullOrWhiteSpace(c?.GdtPassword) || !string.IsNullOrWhiteSpace(c?.TdtPassword)) return 1;
                return 0;
            })
            .ThenBy(s => s.CompanyTaxCode)
            .ToList();

        var queued = new List<FdiScheduleRunStatus>(orderedSchedules.Count);
        foreach (var schedule in orderedSchedules)
        {
            if (_runningCompanies.ContainsKey(schedule.CompanyTaxCode) || IsCompanyQueued(schedule.CompanyTaxCode))
            {
                if (_latestRuns.TryGetValue(schedule.CompanyTaxCode, out var active))
                    queued.Add(active);
                continue;
            }

            var status = EnqueueWork(new SchedulerWorkItem(
                RunId: Guid.NewGuid(),
                CompanyTaxCode: schedule.CompanyTaxCode,
                Mode: "MANUAL_NOW",
                ScheduleId: schedule.Id));
            queued.Add(status);
        }

        return queued;
    }

    public async Task<int> BatchToggleSchedulesAsync(IEnumerable<string> ids, bool enabled)
    {
        int count = 0;
        foreach (var id in (ids ?? Array.Empty<string>()).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (await ToggleScheduleAsync(id.Trim(), enabled) != null)
                count++;
        }
        return count;
    }

    public async Task<int> BatchDeleteSchedulesAsync(IEnumerable<string> ids)
    {
        int count = 0;
        foreach (var id in (ids ?? Array.Empty<string>()).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (await DeleteScheduleAsync(id.Trim()))
                count++;
        }
        return count;
    }

    public async Task<FdiScheduleRunStatus?> TriggerCatchUpIfMissingAsync(string taxCode)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);

        // Nếu MST này đang chạy hoặc đã nằm trong hàng đợi thì trả về tiến trình hiện tại.
        if (_runningCompanies.ContainsKey(taxCode) || IsCompanyQueued(taxCode))
        {
            if (_latestRuns.TryGetValue(taxCode, out var existing) && existing.Status is "RUNNING" or "PENDING")
                return existing;
            return null;
        }

        if (_companyGate.IsBusy(taxCode))
            return null;

        // Tránh tự kích hoạt lặp lại liên tục khi người dùng vừa F5 hoặc mới chạy gần đây (cooldown 15 phút).
        if (_latestRuns.TryGetValue(taxCode, out var recent))
        {
            DateTime refTime = recent.FinishedAtUtc ?? recent.StartedAtUtc;
            if ((DateTime.UtcNow - refTime) < TimeSpan.FromMinutes(15) &&
                recent.Status is "COMPLETED" or "PARTIAL" or "NEED_REAUTH" or "CANCELLED")
            {
                return null;
            }
        }

        var schedules = await _scheduleRepo.GetSchedulesAsync(taxCode);
        var schedule = schedules.FirstOrDefault(s => s.Enabled);
        if (schedule == null)
            return null;

        if (schedule.ConnectionState.Equals("NEED_REAUTH", StringComparison.OrdinalIgnoreCase))
        {
            var company = (await _einvoiceRepo.GetCompaniesAsync())
                .FirstOrDefault(c => c.TaxCode.Equals(taxCode, StringComparison.OrdinalIgnoreCase));
            bool canAutoLogin = schedule.GetEnabledInvoiceStreams().Count > 0 &&
                                !string.IsNullOrWhiteSpace(company?.GdtPassword);
            if (!canAutoLogin)
                return null;
        }

        var coverage = await _scheduleRepo.GetCoverageAsync(taxCode);
        DateTime todayLocal = GetLocalToday();
        DateTime anchor = (schedule.AnchorFromDate ?? new DateTime(todayLocal.Year, todayLocal.Month, 1)).Date;
        var summaries = BuildStreamSummaries(schedule, anchor, todayLocal, coverage);

        bool hasMissingData = summaries.Any(s => s.Enabled && s.MissingDaysCount > 0);
        if (!hasMissingData)
            return null;

        return EnqueueWork(new SchedulerWorkItem(
            RunId: Guid.NewGuid(),
            CompanyTaxCode: taxCode,
            Mode: "LOGIN_CATCHUP",
            ScheduleId: schedule.Id));
    }

    public async Task<FdiScheduleRunStatus> TriggerScheduleNowAsync(
        string id, string? explicitToken = null, string? explicitTaxSessionId = null)
    {
        var schedule = await _scheduleRepo.GetScheduleByIdAsync(id)
            ?? throw new ArgumentException("Không tìm thấy lịch đồng bộ.");

        if (!string.IsNullOrWhiteSpace(explicitToken))
            await _einvoiceRepo.SaveCompanyTokenAsync(schedule.CompanyTaxCode, explicitToken.Trim());

        return EnqueueWork(new SchedulerWorkItem(
            RunId: Guid.NewGuid(),
            CompanyTaxCode: schedule.CompanyTaxCode,
            Mode: "MANUAL_NOW",
            ScheduleId: schedule.Id,
            ExplicitToken: explicitToken?.Trim(),
            ExplicitTaxSessionId: explicitTaxSessionId?.Trim()));
    }

    public async Task<FdiScheduleRunStatus> StartOnboardingAsync(string taxCode, FdiOnboardingSyncRequest req)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        if (!string.IsNullOrWhiteSpace(req.Token))
        {
            await _einvoiceRepo.UpsertCompanyAsync(new CompanyAccountEntity
            {
                TaxCode = taxCode,
                CompanyName = $"MST {taxCode}",
                SavedToken = req.Token.Trim(),
                TokenUpdatedAt = DateTime.UtcNow
            });
            await _einvoiceRepo.SaveCompanyTokenAsync(taxCode, req.Token.Trim());
        }

        return EnqueueWork(new SchedulerWorkItem(
            RunId: Guid.NewGuid(),
            CompanyTaxCode: taxCode,
            Mode: "ONBOARDING",
            ExplicitToken: req.Token?.Trim(),
            OnboardingRequest: req));
    }

    public void NotifyGdtTokenReady(string taxCode, string token)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                // Tránh kích hoạt chạy đè AUTH_RESUME nếu MST này đang chuẩn bị/đang chạy đồng bộ thủ công
                await Task.Delay(1200);
                if (_companyGate.IsBusy(taxCode) || _runningCompanies.ContainsKey(taxCode) || IsCompanyQueued(taxCode))
                    return;

                var schedules = await _scheduleRepo.GetSchedulesAsync(taxCode);
                foreach (var s in schedules.Where(x => x.Enabled))
                {
                    bool wasNeedReauth = s.ConnectionState.Equals("NEED_REAUTH", StringComparison.OrdinalIgnoreCase);
                    s.ConnectionState = "READY";
                    s.RetryCount = 0;
                    s.NextRetryAt = null;
                    await _scheduleRepo.UpsertScheduleAsync(s);

                    if (s.AutoResumeOnLogin && (wasNeedReauth || !s.InitialSyncCompleted))
                    {
                        if (!_companyGate.IsBusy(taxCode))
                        {
                            TryEnqueueSilent(new SchedulerWorkItem(
                                Guid.NewGuid(), taxCode, "AUTH_RESUME", ScheduleId: s.Id, ExplicitToken: token));
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not auto-resume GDT schedule for {TaxCode}", taxCode);
            }
        });
    }

    public void NotifyTaxPortalSessionReady(string taxCode, string portal, string sessionId)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(800);
                if (_companyGate.IsBusy(taxCode) || _runningCompanies.ContainsKey(taxCode) || IsCompanyQueued(taxCode))
                    return;

                var schedules = await _scheduleRepo.GetSchedulesAsync(taxCode);
                foreach (var s in schedules.Where(x => x.Enabled && x.GetEnabledTaxStreams().Count > 0))
                {
                    s.ConnectionState = "READY";
                    s.RetryCount = 0;
                    s.NextRetryAt = null;
                    await _scheduleRepo.UpsertScheduleAsync(s);

                    if (s.AutoResumeOnLogin)
                    {
                        TryEnqueueSilent(new SchedulerWorkItem(
                            Guid.NewGuid(), taxCode, "AUTH_RESUME", ScheduleId: s.Id, ExplicitTaxSessionId: sessionId));
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not auto-resume Tax schedule for {TaxCode}", taxCode);
            }
        });
    }

    private bool IsCompanyQueued(string taxCode) =>
        _queuedCompanies.TryGetValue(taxCode, out int cnt) && cnt > 0;

    private void DecrementQueued(string taxCode)
    {
        while (true)
        {
            if (!_queuedCompanies.TryGetValue(taxCode, out int cur) || cur <= 0) return;
            if (cur == 1)
            {
                if (_queuedCompanies.TryRemove(new KeyValuePair<string, int>(taxCode, 1))) return;
            }
            else if (_queuedCompanies.TryUpdate(taxCode, cur - 1, cur))
            {
                return;
            }
        }
    }

    private FdiScheduleRunStatus EnqueueWork(SchedulerWorkItem item)
    {
        if (_runningCompanies.ContainsKey(item.CompanyTaxCode) || IsCompanyQueued(item.CompanyTaxCode))
        {
            if (_latestRuns.TryGetValue(item.CompanyTaxCode, out var existing) && existing.Status is "RUNNING" or "PENDING")
                return existing;
            throw new InvalidOperationException($"Công ty {item.CompanyTaxCode} đang có tác vụ đồng bộ đang chạy.");
        }

        int pos = Interlocked.Increment(ref _pendingQueueCount);
        _queuedCompanies.AddOrUpdate(item.CompanyTaxCode, 1, (_, cur) => cur + 1);

        var status = new FdiScheduleRunStatus(
            RunId: item.RunId,
            CompanyTaxCode: item.CompanyTaxCode,
            Mode: item.Mode,
            Status: "PENDING",
            Phase: item.Mode == "ONBOARDING" ? "FAST_READY" : "INCREMENTAL",
            TotalChunks: 0,
            CompletedChunks: 0,
            SkippedChunks: 0,
            TotalFetched: 0,
            FastReadyCompleted: false,
            ProgressMessage: $"Đã xếp vào luồng đồng bộ song song ({_workerCount} luồng · vị trí chờ #{pos})...",
            StartedAtUtc: DateTime.UtcNow);

        _latestRuns[item.CompanyTaxCode] = status;
        if (!_workChannel.Writer.TryWrite(item))
        {
            Interlocked.Decrement(ref _pendingQueueCount);
            DecrementQueued(item.CompanyTaxCode);
            throw new InvalidOperationException("Không đưa được vào hàng đợi lịch đồng bộ.");
        }
        return status;
    }

    private void TryEnqueueSilent(SchedulerWorkItem item)
    {
        if (_runningCompanies.ContainsKey(item.CompanyTaxCode) || IsCompanyQueued(item.CompanyTaxCode) || _companyGate.IsBusy(item.CompanyTaxCode))
            return;

        int pos = Interlocked.Increment(ref _pendingQueueCount);
        _queuedCompanies.AddOrUpdate(item.CompanyTaxCode, 1, (_, cur) => cur + 1);

        var status = new FdiScheduleRunStatus(
            item.RunId, item.CompanyTaxCode, item.Mode, "PENDING", "INCREMENTAL",
            0, 0, 0, 0, false, $"Đang chờ luồng xử lý song song (#{pos} / {_workerCount} worker)...", DateTime.UtcNow);
        _latestRuns[item.CompanyTaxCode] = status;
        if (!_workChannel.Writer.TryWrite(item))
        {
            Interlocked.Decrement(ref _pendingQueueCount);
            DecrementQueued(item.CompanyTaxCode);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await CleanupStaleRunningSchedulesAsync();

        var workerTasks = Enumerable.Range(0, _workerCount)
            .Select(workerIdx => Task.Run(() => WorkerLoopAsync(workerIdx + 1, stoppingToken), stoppingToken))
            .ToArray();

        using var ticker = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(6), stoppingToken);
            await CheckAndDispatchDueSchedulesAsync(stoppingToken);

            while (await ticker.WaitForNextTickAsync(stoppingToken))
            {
                await CheckAndDispatchDueSchedulesAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) { }

        try
        {
            await Task.WhenAll(workerTasks);
        }
        catch (OperationCanceledException) { }
    }

    private async Task CleanupStaleRunningSchedulesAsync()
    {
        try
        {
            var schedules = await _scheduleRepo.GetSchedulesAsync();
            foreach (var s in schedules.Where(x => string.Equals(x.LastRunStatus, "RUNNING", StringComparison.OrdinalIgnoreCase)))
            {
                if (_runningCompanies.ContainsKey(s.CompanyTaxCode)) continue;
                s.LastRunStatus = s.InitialSyncCompleted ? "COMPLETED" : "PARTIAL";
                await _scheduleRepo.UpsertScheduleAsync(s);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not clean up stale RUNNING schedules on startup");
        }
    }

    private async Task HealInterruptedScheduleAsync(string taxCode, string? scheduleId, string fallbackStatus, string? errorNote)
    {
        try
        {
            var target = scheduleId != null
                ? await _scheduleRepo.GetScheduleByIdAsync(scheduleId)
                : (await _scheduleRepo.GetSchedulesAsync(taxCode)).FirstOrDefault();
            if (target == null) return;

            DateTime nowUtc = DateTime.UtcNow;
            if (string.Equals(target.LastRunStatus, "RUNNING", StringComparison.OrdinalIgnoreCase))
                target.LastRunStatus = fallbackStatus;
            if (!string.IsNullOrWhiteSpace(errorNote))
                target.LastError = errorNote;
            target.RetryCount = 0;
            target.NextRetryAt = null;
            target.NextScheduledAt = FdiSyncPlanner.ComputeNextScheduledAtUtc(target, nowUtc);
            await _scheduleRepo.UpsertScheduleAsync(target);
        }
        catch { }
    }

    private async Task CheckAndDispatchDueSchedulesAsync(CancellationToken ct)
    {
        try
        {
            DateTime nowUtc = DateTime.UtcNow;
            var schedules = await _scheduleRepo.GetSchedulesAsync();
            var companies = (await _einvoiceRepo.GetCompaniesAsync())
                .ToDictionary(c => c.TaxCode, StringComparer.OrdinalIgnoreCase);

            foreach (var s in schedules)
            {
                if (ct.IsCancellationRequested) break;
                if (!s.Enabled) continue;
                if (_runningCompanies.ContainsKey(s.CompanyTaxCode) || IsCompanyQueued(s.CompanyTaxCode) || _companyGate.IsBusy(s.CompanyTaxCode))
                    continue;

                companies.TryGetValue(s.CompanyTaxCode, out var comp);
                bool needsReauth = s.ConnectionState.Equals("NEED_REAUTH", StringComparison.OrdinalIgnoreCase);
                bool canAutoLogin = needsReauth && s.GetEnabledInvoiceStreams().Count > 0 &&
                                    !string.IsNullOrWhiteSpace(comp?.GdtPassword);

                if (canAutoLogin) s.ConnectionState = "READY";
                bool isDue = FdiSyncPlanner.IsScheduleDueOrMissedOnStartup(s, nowUtc);
                if (canAutoLogin) s.ConnectionState = "NEED_REAUTH";
                if (!isDue) continue;

                TryEnqueueSilent(new SchedulerWorkItem(
                    Guid.NewGuid(), s.CompanyTaxCode, "SCHEDULED", ScheduleId: s.Id));
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error checking due FDI schedules");
        }
    }

    private async Task WorkerLoopAsync(int workerIndex, CancellationToken stoppingToken)
    {
        await foreach (var item in _workChannel.Reader.ReadAllAsync(stoppingToken))
        {
            Interlocked.Exchange(ref _pendingQueueCount, Math.Max(0, _pendingQueueCount - 1));
            DecrementQueued(item.CompanyTaxCode);

            if (!_runningCompanies.TryAdd(item.CompanyTaxCode, 1))
                continue;

            long myEpoch = Volatile.Read(ref _stopEpoch);
            using var runCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            _activeRunCts[item.CompanyTaxCode] = runCts;

            try
            {
                if (myEpoch < Volatile.Read(ref _stopEpoch))
                    runCts.Cancel();

                runCts.Token.ThrowIfCancellationRequested();

                if (_companyGate.IsBusy(item.CompanyTaxCode))
                {
                    UpdateRun(item.CompanyTaxCode, r => r with
                    {
                        Status = "RUNNING",
                        ProgressMessage = $"[Luồng #{workerIndex}] Đang chờ tác vụ GDT thủ công của MST {item.CompanyTaxCode} hoàn tất để tránh trùng HTTP 429..."
                    });
                }

                using var companyLease = await _companyGate.AcquireAsync(item.CompanyTaxCode, $"SCHEDULER_W{workerIndex}", runCts.Token);

                if (item.Mode == "ONBOARDING" && item.OnboardingRequest != null)
                    await ExecuteOnboardingAsync(item, workerIndex, runCts.Token);
                else
                    await ExecuteScheduledOrManualAsync(item, workerIndex, runCts.Token);
            }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
            {
                await HealInterruptedScheduleAsync(item.CompanyTaxCode, item.ScheduleId, "PARTIAL", "Đã dừng đồng bộ theo yêu cầu người dùng.");
                UpdateRun(item.CompanyTaxCode, r => r with
                {
                    Status = "CANCELLED",
                    Phase = "DONE",
                    FinishedAtUtc = DateTime.UtcNow,
                    Error = "Đã dừng đồng bộ theo yêu cầu người dùng.",
                    ProgressMessage = $"[{item.CompanyTaxCode}] Đã dừng đồng bộ theo yêu cầu."
                });
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                await HealInterruptedScheduleAsync(item.CompanyTaxCode, item.ScheduleId, "PARTIAL", null);
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Scheduler worker #{Worker} failed for {TaxCode}", workerIndex, item.CompanyTaxCode);
                await HealInterruptedScheduleAsync(item.CompanyTaxCode, item.ScheduleId, "FAILED", ex.Message);
                UpdateRun(item.CompanyTaxCode, r => r with
                {
                    Status = "FAILED",
                    Phase = "DONE",
                    FinishedAtUtc = DateTime.UtcNow,
                    Error = ex.Message,
                    ProgressMessage = $"Lỗi: {ex.Message}"
                });
            }
            finally
            {
                _activeRunCts.TryRemove(item.CompanyTaxCode, out _);
                _runningCompanies.TryRemove(item.CompanyTaxCode, out _);
            }

            if (Volatile.Read(ref _pendingQueueCount) > 0 && !stoppingToken.IsCancellationRequested)
            {
                try { await Task.Delay(350, stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task ExecuteOnboardingAsync(SchedulerWorkItem item, int workerIndex, CancellationToken ct)
    {
        string taxCode = item.CompanyTaxCode;
        var req = item.OnboardingRequest!;
        DateTime todayLocal = GetLocalToday();
        DateTime fromDate = FdiSyncPlanner.ResolveOnboardingStartDate(req.Scope, todayLocal, req.CustomFrom);

        GdtStreamSelection invSelection;
        if (req.PurchaseRegular.HasValue || req.PurchaseSco.HasValue || req.SoldRegular.HasValue || req.SoldSco.HasValue)
        {
            invSelection = new GdtStreamSelection
            {
                PurchaseRegular = req.PurchaseRegular ?? true,
                PurchaseSco = req.PurchaseSco ?? true,
                SoldRegular = req.SoldRegular ?? true,
                SoldSco = req.SoldSco ?? false,
                SyncDepth = FdiSyncDepthConstants.Normalize(req.SyncDepth)
            };
        }
        else
        {
            invSelection = FdiInvoicePresetConstants.ToSelection(req.InvoicePreset);
            invSelection.SyncDepth = FdiSyncDepthConstants.Normalize(req.SyncDepth);
        }

        var streams = invSelection.EnabledStreams();
        var existingCoverage = await _scheduleRepo.GetCoverageAsync(taxCode);
        var plan = FdiSyncPlanner.PlanOnboardingBackfill(
            streams, fromDate, todayLocal, req.ChunkDays, invSelection.SyncDepth, existingCoverage);

        int skipped = plan.Count(x => x.Skipped);
        var pending = plan.Where(x => !x.Skipped).ToList();

        UpdateRun(taxCode, r => r with
        {
            Status = "RUNNING",
            Phase = "FAST_READY",
            TotalChunks = plan.Count,
            CompletedChunks = 0,
            SkippedChunks = skipped,
            ProgressMessage = $"[Luồng #{workerIndex}] Khởi tạo lần đầu ({fromDate:dd/MM/yyyy} → {todayLocal:dd/MM/yyyy}): ưu tiên kỳ hiện tại trước..."
        });

        using var scope = _scopeFactory.CreateScope();
        var invoiceSuite = scope.ServiceProvider.GetRequiredService<FdiSuiteService>();

        var comp = (await _einvoiceRepo.GetCompaniesAsync())
            .FirstOrDefault(c => c.TaxCode.Equals(taxCode, StringComparison.OrdinalIgnoreCase));
        string? token = !string.IsNullOrWhiteSpace(item.ExplicitToken) ? item.ExplicitToken : comp?.SavedToken;

        if (string.IsNullOrWhiteSpace(token) && pending.Count > 0 && !string.IsNullOrWhiteSpace(comp?.GdtPassword))
        {
            var (freshToken, loginErr) = await invoiceSuite.TryAutoAcquireGdtTokenAsync(
                taxCode, comp,
                msg => UpdateRun(taxCode, r => r with { ProgressMessage = $"[Luồng #{workerIndex}] {msg}" }),
                ct);
            if (!string.IsNullOrWhiteSpace(freshToken))
                token = freshToken;
            else if (!string.IsNullOrWhiteSpace(loginErr))
                throw new InvalidOperationException(loginErr);
        }

        if (string.IsNullOrWhiteSpace(token) && pending.Count > 0)
            throw new InvalidOperationException("Chưa có Token hoặc mật khẩu GDT cho công ty mới. Vui lòng đăng nhập cổng Hóa đơn điện tử trước.");

        int completed = 0;
        int totalFetched = 0;
        bool anyError = false;
        bool anyAuthError = false;
        string? lastErr = null;
        bool retriedFreshLogin = false;

        var groupedSlices = pending
            .GroupBy(c => (c.DateFrom, c.DateTo, c.SyncDepth, c.Reason))
            .ToList();

        for (int idx = 0; idx < groupedSlices.Count; idx++)
        {
            ct.ThrowIfCancellationRequested();
            var slice = groupedSlices[idx];
            bool isFast = slice.Key.Reason == "ONBOARDING_FAST";

            var sliceSelection = new GdtStreamSelection
            {
                PurchaseRegular = slice.Any(x => x.Stream == FdiSyncStreamConstants.PurchaseRegular),
                PurchaseSco = slice.Any(x => x.Stream == FdiSyncStreamConstants.PurchaseSco),
                SoldRegular = slice.Any(x => x.Stream == FdiSyncStreamConstants.SoldRegular),
                SoldSco = slice.Any(x => x.Stream == FdiSyncStreamConstants.SoldSco),
                SyncDepth = slice.Key.SyncDepth
            };

            string phaseTag = isFast ? "Pha 1 - Mở nhanh kỳ hiện tại" : "Pha 2 - Tải lùi lịch sử";
            string baseHeader = $"[Luồng #{workerIndex} · {phaseTag}] ({idx + 1}/{groupedSlices.Count}) {slice.Key.DateFrom:dd/MM} → {slice.Key.DateTo:dd/MM/yyyy}";
            UpdateRun(taxCode, r => r with
            {
                Phase = isFast ? "FAST_READY" : "BACKFILL",
                FastReadyCompleted = !isFast || r.FastReadyCompleted,
                ProgressMessage = $"{baseHeader}..."
            });

            var sliceProgress = new Progress<string>(detail =>
                UpdateRun(taxCode, r => r with { ProgressMessage = $"{baseHeader}: {detail}" }));

            var (_, _, _, warnings, fetchResult) = await invoiceSuite.SyncDetailedAsync(taxCode, new FdiSyncRequest
            {
                Token = token!,
                From = slice.Key.DateFrom,
                To = slice.Key.DateTo,
                PurchaseRegular = sliceSelection.PurchaseRegular,
                PurchaseSco = sliceSelection.PurchaseSco,
                SoldRegular = sliceSelection.SoldRegular,
                SoldSco = sliceSelection.SoldSco,
                SyncDepth = sliceSelection.SyncDepth,
                IncludeLines = sliceSelection.SyncDepth == FdiSyncDepthConstants.Full,
                DownloadXml = sliceSelection.SyncDepth == FdiSyncDepthConstants.Full
            }, sliceProgress, ct);

            // Nếu Token cũ hết hạn giữa chừng (401) và công ty đã lưu mật khẩu -> tự động đăng nhập lại 1 lần rồi chạy lại lát hiện tại!
            if (fetchResult.AnyAuthFailure && !retriedFreshLogin && !string.IsNullOrWhiteSpace(comp?.GdtPassword))
            {
                retriedFreshLogin = true;
                var (freshToken, _) = await invoiceSuite.TryAutoAcquireGdtTokenAsync(
                    taxCode, comp,
                    msg => UpdateRun(taxCode, r => r with { ProgressMessage = $"[Luồng #{workerIndex}] Token cũ hết hạn — {msg}" }),
                    ct);
                if (!string.IsNullOrWhiteSpace(freshToken))
                {
                    token = freshToken;
                    idx--; // Chạy lại lát vừa bị 401
                    continue;
                }
            }

            totalFetched += fetchResult.Invoices.Count;
            int succeededStreamsInSlice = fetchResult.StreamOutcomes.Count(x => x.Succeeded);
            completed += succeededStreamsInSlice;

            UpdateRun(taxCode, r => r with
            {
                CompletedChunks = completed,
                TotalFetched = totalFetched
            });

            if (fetchResult.AnyAuthFailure)
            {
                anyAuthError = true;
                anyError = true;
                lastErr = warnings.FirstOrDefault(w => w.Contains("401")) ?? "Token GDT hết hạn giữa chừng.";
                break;
            }

            var errWarn = warnings.Where(w => !w.StartsWith("OK ", StringComparison.OrdinalIgnoreCase)).ToList();
            if (errWarn.Count > 0)
            {
                anyError = true;
                lastErr = string.Join(" | ", errWarn.Take(2));
            }

            if (isFast)
            {
                UpdateRun(taxCode, r => r with { FastReadyCompleted = true });
            }
            else
            {
                await Task.Delay(250, ct);
            }
        }

        UpdateRun(taxCode, r => r with
        {
            Phase = "FINALIZING",
            FastReadyCompleted = true,
            ProgressMessage = $"[Luồng #{workerIndex}] Đang trích xuất danh mục nhà cung cấp và chốt mốc đồng bộ..."
        });

        await invoiceSuite.ExtractSuppliersAsync(taxCode);
        if (req.AutoVerifySuppliers && !anyAuthError)
        {
            try { await invoiceSuite.VerifySuppliersAsync(taxCode); }
            catch (Exception ex) { _logger.LogWarning(ex, "Supplier risk verify skipped during onboarding for {TaxCode}", taxCode); }
        }

        if (req.AutoEnableDailySchedule)
        {
            var existingSchedules = await _scheduleRepo.GetSchedulesAsync(taxCode);
            var sched = existingSchedules.FirstOrDefault() ?? new SyncScheduleEntity { CompanyTaxCode = taxCode };
            sched.Enabled = true;
            sched.PurchaseRegular = invSelection.PurchaseRegular;
            sched.PurchaseSco = invSelection.PurchaseSco;
            sched.SoldRegular = invSelection.SoldRegular;
            sched.SoldSco = invSelection.SoldSco;
            sched.InvoicePreset = FdiInvoicePresetConstants.DetectPreset(
                invSelection.PurchaseRegular, invSelection.PurchaseSco, invSelection.SoldRegular, invSelection.SoldSco);
            sched.SyncDepth = invSelection.SyncDepth;
            sched.AnchorFromDate = fromDate;
            sched.InitialSyncCompleted = !anyError;
            sched.ConnectionState = anyAuthError ? "NEED_REAUTH" : "READY";
            sched.LastRunAt = DateTime.UtcNow;
            sched.LastRunStatus = anyAuthError ? "NEED_REAUTH" : (anyError ? "PARTIAL" : "COMPLETED");
            sched.LastError = lastErr;
            sched.NextScheduledAt = FdiSyncPlanner.ComputeNextScheduledAtUtc(sched, DateTime.UtcNow);
            await _scheduleRepo.UpsertScheduleAsync(sched);
        }

        string finalStatus = anyAuthError ? "NEED_REAUTH" : (anyError ? "PARTIAL" : "COMPLETED");
        UpdateRun(taxCode, r => r with
        {
            Status = finalStatus,
            Phase = "DONE",
            FastReadyCompleted = true,
            FinishedAtUtc = DateTime.UtcNow,
            Error = lastErr,
            ProgressMessage = finalStatus == "COMPLETED"
                ? $"Hoàn tất đồng bộ khởi tạo ({totalFetched} hóa đơn). Đã bật lịch tự động hàng ngày."
                : $"Đã lưu an toàn {completed + skipped}/{plan.Count} lát dữ liệu ({totalFetched} HĐ). Các lát chưa xong đã được đánh dấu để chạy bù tiếp."
        });
    }

    private async Task ExecuteScheduledOrManualAsync(SchedulerWorkItem item, int workerIndex, CancellationToken ct)
    {
        string taxCode = item.CompanyTaxCode;
        SyncScheduleEntity? schedule = item.ScheduleId != null
            ? await _scheduleRepo.GetScheduleByIdAsync(item.ScheduleId)
            : (await _scheduleRepo.GetSchedulesAsync(taxCode)).FirstOrDefault();

        if (schedule == null) return;

        DateTime todayLocal = GetLocalToday();
        DateTime anchor = (schedule.AnchorFromDate ?? new DateTime(todayLocal.Year, todayLocal.Month, 1)).Date;
        var coverage = await _scheduleRepo.GetCoverageAsync(taxCode);

        var invStreams = schedule.GetEnabledInvoiceStreams();
        var taxStreams = schedule.GetEnabledTaxStreams();
        int effectiveOverlapDays = schedule.OverlapDays;

        // Khi đăng nhập & tự đồng bộ bù (LOGIN_CATCHUP), chỉ chạy ĐÚNG các luồng đang báo thiếu ngày
        // để không quét lại những luồng đã đồng bộ đủ.
        if (string.Equals(item.Mode, "LOGIN_CATCHUP", StringComparison.OrdinalIgnoreCase))
        {
            var summaries = BuildStreamSummaries(schedule, anchor, todayLocal, coverage);
            var missingSet = summaries
                .Where(s => s.Enabled && s.MissingDaysCount > 0)
                .Select(s => s.Stream)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            invStreams = invStreams.Where(s => missingSet.Contains(s)).ToList();
            taxStreams = taxStreams.Where(s => missingSet.Contains(s)).ToList();
            effectiveOverlapDays = Math.Min(schedule.OverlapDays, 2);

            if (invStreams.Count == 0 && taxStreams.Count == 0)
            {
                UpdateRun(taxCode, r => r with
                {
                    Status = "COMPLETED",
                    Phase = "DONE",
                    TotalChunks = 0,
                    CompletedChunks = 0,
                    FinishedAtUtc = DateTime.UtcNow,
                    ProgressMessage = $"[{taxCode}] Tất cả luồng dữ liệu đã đồng bộ đủ, không cần chạy bù."
                });
                return;
            }
        }

        var invChunks = FdiSyncPlanner.PlanIncrementalRun(
            invStreams, anchor, todayLocal, effectiveOverlapDays, schedule.ChunkDays, schedule.SyncDepth, coverage);
        var taxChunks = FdiSyncPlanner.PlanIncrementalRun(
            taxStreams, anchor, todayLocal, effectiveOverlapDays, 30, FdiSyncDepthConstants.Full, coverage);

        int totalSlices = invChunks.Count + taxChunks.Count;
        string modeLabel = string.Equals(item.Mode, "LOGIN_CATCHUP", StringComparison.OrdinalIgnoreCase)
            ? $"bù {invStreams.Count + taxStreams.Count} luồng còn thiếu"
            : $"gối đầu {effectiveOverlapDays} ngày";
        UpdateRun(taxCode, r => r with
        {
            Status = "RUNNING",
            Phase = "INCREMENTAL",
            TotalChunks = totalSlices,
            CompletedChunks = 0,
            ProgressMessage = $"[Luồng #{workerIndex}] Đang đồng bộ {totalSlices} lát dữ liệu của MST {taxCode} ({modeLabel})..."
        });

        schedule.LastRunStatus = "RUNNING";
        await _scheduleRepo.UpsertScheduleAsync(schedule);

        using var scope = _scopeFactory.CreateScope();
        var invoiceSuite = scope.ServiceProvider.GetRequiredService<FdiSuiteService>();
        var taxSuite = scope.ServiceProvider.GetRequiredService<FdiTaxSuiteService>();

        int completedSlices = 0;
        int totalFetched = 0;
        var skipNotes = new List<string>();
        var errors = new List<string>();
        bool anyAuthError = false;

        var comp = (await _einvoiceRepo.GetCompaniesAsync())
            .FirstOrDefault(c => c.TaxCode.Equals(taxCode, StringComparison.OrdinalIgnoreCase));
        string? token = !string.IsNullOrWhiteSpace(item.ExplicitToken) ? item.ExplicitToken : comp?.SavedToken;
        bool hasInvAccount = !string.IsNullOrWhiteSpace(token) ||
                             !string.IsNullOrWhiteSpace(comp?.GdtPassword);
        bool hasTaxAccount = !string.IsNullOrWhiteSpace(item.ExplicitTaxSessionId) ||
                             !string.IsNullOrWhiteSpace(comp?.TdtPassword) ||
                             !string.IsNullOrWhiteSpace(comp?.TdtUsername) ||
                             _taxSessions.FindLatestAuthenticated(taxCode, TaxPortalKindConstants.DichVuCong) != null ||
                             _taxSessions.FindLatestAuthenticated(taxCode, TaxPortalKindConstants.ThueDienTu) != null;

        if ((invStreams.Count == 0 || !hasInvAccount) && (taxStreams.Count == 0 || !hasTaxAccount))
        {
            DateTime skipUtc = DateTime.UtcNow;
            await _einvoiceRepo.AddSyncHistoryAsync(new SyncHistoryEntity
            {
                CompanyTaxCode = taxCode,
                Type = invStreams.Count > 0 ? "HDDT" : "TDT",
                DocumentTye = "AUTO_SCHEDULE",
                DateFrom = anchor,
                DateTo = todayLocal,
                TotalDocument = 0,
                SyncedDocument = 0,
                Status = "SKIPPED",
                Description = $"[Lịch tự động] Bỏ qua MST {taxCode}: Chưa lưu Token hoặc mật khẩu đồng bộ."
            });

            schedule.ConnectionState = "SKIPPED_NO_ACCOUNT";
            schedule.LastRunStatus = "SKIPPED";
            schedule.LastRunAt = skipUtc;
            schedule.LastError = "Bỏ qua: Công ty chưa lưu mật khẩu hoặc phiên đồng bộ.";
            schedule.RetryCount = 0;
            schedule.NextRetryAt = null;
            schedule.NextScheduledAt = FdiSyncPlanner.ComputeNextScheduledAtUtc(schedule, skipUtc);
            await _scheduleRepo.UpsertScheduleAsync(schedule);

            UpdateRun(taxCode, r => r with
            {
                Status = "SKIPPED",
                Phase = "DONE",
                FinishedAtUtc = skipUtc,
                ProgressMessage = $"[{taxCode}] Bỏ qua lịch tự động do công ty chưa lưu mật khẩu đồng bộ."
            });
            return;
        }

        // 1. Chạy các lát Hóa đơn điện tử (Tự động lấy Token GDT bằng mật khẩu đã lưu + RapidOCR nếu chưa có hoặc Token cũ bị 401)
        if (invChunks.Count > 0)
        {
            if (string.IsNullOrWhiteSpace(token) && !string.IsNullOrWhiteSpace(comp?.GdtPassword))
            {
                var (freshToken, loginErr) = await invoiceSuite.TryAutoAcquireGdtTokenAsync(
                    taxCode, comp,
                    msg => UpdateRun(taxCode, r => r with { ProgressMessage = $"[Luồng #{workerIndex} · {taxCode}] {msg}" }),
                    ct);
                if (!string.IsNullOrWhiteSpace(freshToken))
                {
                    token = freshToken;
                }
                else
                {
                    errors.Add(loginErr);
                    anyAuthError = true;
                }
            }

            if (string.IsNullOrWhiteSpace(token))
            {
                if (!anyAuthError)
                {
                    skipNotes.Add("Bỏ qua HĐĐT (chưa có Token/mật khẩu GDT)");
                    await _einvoiceRepo.AddSyncHistoryAsync(new SyncHistoryEntity
                    {
                        CompanyTaxCode = taxCode,
                        Type = "HDDT",
                        DocumentTye = "AUTO_SCHEDULE",
                        DateFrom = anchor,
                        DateTo = todayLocal,
                        TotalDocument = 0,
                        SyncedDocument = 0,
                        Status = "SKIPPED",
                        Description = "[Lịch tự động] Bỏ qua Hóa đơn điện tử: Chưa có phiên Token hoặc mật khẩu GDT."
                    });
                }
            }
            else
            {
                var grouped = invChunks.GroupBy(c => (c.DateFrom, c.DateTo, c.SyncDepth)).ToList();
                bool retriedFreshLogin = false;

                for (int idx = 0; idx < grouped.Count; idx++)
                {
                    ct.ThrowIfCancellationRequested();
                    var g = grouped[idx];
                    string sliceHeader = $"[Luồng #{workerIndex}] Hóa đơn ({idx + 1}/{grouped.Count}) {g.Key.DateFrom:dd/MM} → {g.Key.DateTo:dd/MM/yyyy}";
                    UpdateRun(taxCode, r => r with
                    {
                        ProgressMessage = $"{sliceHeader} ({g.Key.SyncDepth})..."
                    });

                    var sliceProgress = new Progress<string>(detail =>
                        UpdateRun(taxCode, r => r with { ProgressMessage = $"{sliceHeader}: {detail}" }));

                    try
                    {
                        var (_, _, _, warnings, fetchResult) = await invoiceSuite.SyncDetailedAsync(taxCode, new FdiSyncRequest
                        {
                            Token = token,
                            From = g.Key.DateFrom,
                            To = g.Key.DateTo,
                            PurchaseRegular = g.Any(x => x.Stream == FdiSyncStreamConstants.PurchaseRegular),
                            PurchaseSco = g.Any(x => x.Stream == FdiSyncStreamConstants.PurchaseSco),
                            SoldRegular = g.Any(x => x.Stream == FdiSyncStreamConstants.SoldRegular),
                            SoldSco = g.Any(x => x.Stream == FdiSyncStreamConstants.SoldSco),
                            SyncDepth = g.Key.SyncDepth,
                            IncludeLines = g.Key.SyncDepth == FdiSyncDepthConstants.Full,
                            DownloadXml = g.Key.SyncDepth == FdiSyncDepthConstants.Full,
                            AutoVerifySuppliers = schedule.AutoVerifySuppliers
                        }, sliceProgress, ct);

                        if (fetchResult.AnyAuthFailure && !retriedFreshLogin && !string.IsNullOrWhiteSpace(comp?.GdtPassword))
                        {
                            retriedFreshLogin = true;
                            var (freshToken, loginErr) = await invoiceSuite.TryAutoAcquireGdtTokenAsync(
                                taxCode, comp,
                                msg => UpdateRun(taxCode, r => r with { ProgressMessage = $"[Luồng #{workerIndex}] Token cũ hết hạn — {msg}" }),
                                ct);
                            if (!string.IsNullOrWhiteSpace(freshToken))
                            {
                                token = freshToken;
                                idx--;
                                continue;
                            }
                            if (!string.IsNullOrWhiteSpace(loginErr))
                                errors.Add(loginErr);
                        }

                        totalFetched += fetchResult.Invoices.Count;
                        completedSlices += fetchResult.StreamOutcomes.Count(o => o.Succeeded);
                        UpdateRun(taxCode, r => r with { CompletedChunks = completedSlices, TotalFetched = totalFetched });

                        if (fetchResult.AnyAuthFailure)
                        {
                            anyAuthError = true;
                            errors.Add("HTTP 401 - Token GDT đã hết hạn.");
                            break;
                        }

                        foreach (var w in warnings.Where(w => !w.StartsWith("OK ", StringComparison.OrdinalIgnoreCase)))
                            errors.Add(w);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        errors.Add(ex.Message);
                        if (ex.Message.Contains("401") || ex.Message.Contains("Thiếu token"))
                        {
                            anyAuthError = true;
                            break;
                        }
                    }
                }
            }
        }

        // 2. Chạy các lát Tờ khai & Giấy nộp tiền (song song DVC và TĐT nếu đã có phiên xác thực)
        if (taxChunks.Count > 0 && !hasTaxAccount)
        {
            skipNotes.Add("Bỏ qua Tờ khai/GNT (chưa có TK Thuế điện tử)");
            await _einvoiceRepo.AddSyncHistoryAsync(new SyncHistoryEntity
            {
                CompanyTaxCode = taxCode,
                Type = "TDT",
                DocumentTye = "AUTO_SCHEDULE",
                DateFrom = anchor,
                DateTo = todayLocal,
                TotalDocument = 0,
                SyncedDocument = 0,
                Status = "SKIPPED",
                Description = "[Lịch tự động] Bỏ qua Tờ khai & Giấy nộp tiền: Công ty chưa khai báo tài khoản Thuế điện tử / Dịch vụ công."
            });
        }
        else if (taxChunks.Count > 0)
        {
            bool loggedMissingSession = false;
            foreach (var tc in taxChunks)
            {
                ct.ThrowIfCancellationRequested();
                string portal = tc.Stream == FdiSyncStreamConstants.ToKhaiDichVuCong
                    ? TaxPortalKindConstants.DichVuCong
                    : TaxPortalKindConstants.ThueDienTu;

                var session = !string.IsNullOrWhiteSpace(item.ExplicitTaxSessionId)
                    ? _taxSessions.Get(item.ExplicitTaxSessionId)
                    : _taxSessions.FindLatestAuthenticated(taxCode, portal);

                if (session == null || !session.IsAuthenticated || !session.Portal.Equals(portal, StringComparison.OrdinalIgnoreCase))
                {
                    if (!loggedMissingSession)
                    {
                        loggedMissingSession = true;
                        skipNotes.Add($"Chờ phiên Captcha cổng {portal}");
                        await _einvoiceRepo.AddSyncHistoryAsync(new SyncHistoryEntity
                        {
                            CompanyTaxCode = taxCode,
                            Type = "TDT",
                            DocumentTye = "AUTO_SCHEDULE",
                            DateFrom = tc.DateFrom,
                            DateTo = tc.DateTo,
                            TotalDocument = 0,
                            SyncedDocument = 0,
                            Status = "SKIPPED",
                            Description = $"[Lịch tự động] Tạm bỏ qua Tờ khai/GNT: Cổng {portal} chưa mở phiên Captcha."
                        });
                    }
                    continue;
                }

                UpdateRun(taxCode, r => r with
                {
                    ProgressMessage = $"[Luồng #{workerIndex}] Đang lấy {FdiSyncStreamConstants.DisplayName(tc.Stream)} ({tc.DateFrom:dd/MM} → {tc.DateTo:dd/MM/yyyy})..."
                });

                try
                {
                    var taxRes = await taxSuite.SyncAsync(taxCode, new FdiTaxSyncRequest
                    {
                        SessionId = session.SessionId,
                        DocumentType = tc.Stream,
                        From = tc.DateFrom,
                        To = tc.DateTo
                    }, info => UpdateRun(taxCode, r => r with
                    {
                        ProgressMessage = $"[Luồng #{workerIndex}] {FdiSyncStreamConstants.DisplayName(tc.Stream)}: {info.Message}"
                    }), ct);

                    totalFetched += taxRes.Fetched;
                    if (taxRes.Success && taxRes.Warnings.Count == 0)
                        completedSlices++;
                    else if (!string.IsNullOrWhiteSpace(taxRes.ErrorMessage))
                        errors.Add(taxRes.ErrorMessage);

                    UpdateRun(taxCode, r => r with { CompletedChunks = completedSlices, TotalFetched = totalFetched });
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (UnauthorizedAccessException ex)
                {
                    if (invStreams.Count == 0) anyAuthError = true;
                    errors.Add(ex.Message);
                }
                catch (Exception ex)
                {
                    errors.Add(ex.Message);
                }
            }
        }

        // 3. Đánh giá kết quả, cập nhật trạng thái Retry Backoff hoặc NEED_REAUTH
        DateTime nowUtc = DateTime.UtcNow;
        schedule.LastRunAt = nowUtc;

        if (errors.Count == 0)
        {
            if (completedSlices == 0 && skipNotes.Count > 0)
            {
                schedule.ConnectionState = "SKIPPED_NO_ACCOUNT";
                schedule.LastRunStatus = "SKIPPED";
                schedule.LastError = string.Join(" · ", skipNotes.Distinct());
                schedule.RetryCount = 0;
                schedule.NextRetryAt = null;
                schedule.NextScheduledAt = FdiSyncPlanner.ComputeNextScheduledAtUtc(schedule, nowUtc);
            }
            else
            {
                schedule.ConnectionState = "READY";
                schedule.LastRunStatus = "COMPLETED";
                schedule.LastError = skipNotes.Count > 0 ? string.Join(" · ", skipNotes.Distinct()) : null;
                schedule.RetryCount = 0;
                schedule.NextRetryAt = null;
                schedule.InitialSyncCompleted = true;
                if (schedule.Frequency.Equals("ONCE", StringComparison.OrdinalIgnoreCase))
                    schedule.Enabled = false;
                schedule.NextScheduledAt = FdiSyncPlanner.ComputeNextScheduledAtUtc(schedule, nowUtc);
            }
        }
        else
        {
            string combinedError = string.Join(" | ", errors.Distinct().Take(3));
            string classifyInput = anyAuthError ? "HTTP 401 " + combinedError : combinedError;
            var decision = FdiSyncPlanner.ClassifyErrorAndComputeRetry(classifyInput, schedule.RetryCount, nowUtc);

            if (decision.Category == "NEED_REAUTH")
            {
                schedule.ConnectionState = "NEED_REAUTH";
                schedule.LastRunStatus = completedSlices > 0 ? "PARTIAL" : "NEED_REAUTH";
                schedule.RetryCount = 0;
                schedule.NextRetryAt = null;
                schedule.LastError = $"{combinedError} — {decision.UserMessage}";
                schedule.NextScheduledAt = FdiSyncPlanner.ComputeNextScheduledAtUtc(schedule, nowUtc);
            }
            else
            {
                schedule.ConnectionState = "READY";
                schedule.LastRunStatus = completedSlices > 0 ? "PARTIAL" : "FAILED";
                schedule.RetryCount = decision.NextRetryCount;
                schedule.NextRetryAt = decision.NextRetryAtUtc;
                schedule.LastError = $"{combinedError} — {decision.UserMessage}";
                if (!decision.ShouldRetry)
                {
                    schedule.RetryCount = 0;
                    schedule.NextScheduledAt = FdiSyncPlanner.ComputeNextScheduledAtUtc(schedule, nowUtc);
                }
            }
        }

        await _scheduleRepo.UpsertScheduleAsync(schedule);

        UpdateRun(taxCode, r => r with
        {
            Status = schedule.LastRunStatus,
            Phase = "DONE",
            FinishedAtUtc = nowUtc,
            Error = schedule.LastError,
            ProgressMessage = schedule.LastRunStatus == "COMPLETED"
                ? $"Đồng bộ hoàn tất ({totalFetched} chứng từ)."
                : (schedule.LastError ?? "Đồng bộ hoàn tất một phần.")
        });
    }

    private void UpdateRun(string taxCode, Func<FdiScheduleRunStatus, FdiScheduleRunStatus> mutator)
    {
        if (_latestRuns.TryGetValue(taxCode, out var cur))
            _latestRuns[taxCode] = mutator(cur);
    }

    private static List<StreamCoverageSummaryDto> BuildStreamSummaries(
        SyncScheduleEntity s,
        DateTime anchor,
        DateTime todayLocal,
        IReadOnlyCollection<SyncCoverageEntry> coverage)
    {
        var list = new List<StreamCoverageSummaryDto>(7);
        bool invGroup = !s.TargetGroup.Equals("TAX", StringComparison.OrdinalIgnoreCase);
        bool taxGroup = !s.TargetGroup.Equals("INVOICE", StringComparison.OrdinalIgnoreCase);

        list.Add(FdiSyncPlanner.ComputeStreamSummary(FdiSyncStreamConstants.PurchaseRegular, invGroup && s.PurchaseRegular, anchor, todayLocal, s.OverlapDays, s.SyncDepth, coverage));
        list.Add(FdiSyncPlanner.ComputeStreamSummary(FdiSyncStreamConstants.PurchaseSco, invGroup && s.PurchaseSco, anchor, todayLocal, s.OverlapDays, s.SyncDepth, coverage));
        list.Add(FdiSyncPlanner.ComputeStreamSummary(FdiSyncStreamConstants.SoldRegular, invGroup && s.SoldRegular, anchor, todayLocal, s.OverlapDays, s.SyncDepth, coverage));
        list.Add(FdiSyncPlanner.ComputeStreamSummary(FdiSyncStreamConstants.SoldSco, invGroup && s.SoldSco, anchor, todayLocal, s.OverlapDays, s.SyncDepth, coverage));

        list.Add(FdiSyncPlanner.ComputeStreamSummary(FdiSyncStreamConstants.ToKhaiDichVuCong, taxGroup && s.TaxToKhaiDvc, anchor, todayLocal, s.OverlapDays, FdiSyncDepthConstants.Full, coverage));
        list.Add(FdiSyncPlanner.ComputeStreamSummary(FdiSyncStreamConstants.ToKhaiThueDienTu, taxGroup && s.TaxToKhaiTdt, anchor, todayLocal, s.OverlapDays, FdiSyncDepthConstants.Full, coverage));
        list.Add(FdiSyncPlanner.ComputeStreamSummary(FdiSyncStreamConstants.GiayNopTien, taxGroup && s.TaxGiayNopTien, anchor, todayLocal, s.OverlapDays, FdiSyncDepthConstants.Full, coverage));
        return list;
    }

    private static string NormalizeTargetGroup(string? raw) =>
        raw?.Trim().ToUpperInvariant() switch
        {
            "INVOICE" or "HDDT" => "INVOICE",
            "TAX" or "TDT" => "TAX",
            _ => "ALL"
        };

    private static List<string> NormalizeTimeSlots(List<string>? slots)
    {
        var valid = (slots ?? new List<string>())
            .Select(FdiSyncPlanner.ParseTimeSlot)
            .Where(x => x.HasValue)
            .Select(x => x!.Value.ToString(@"hh\:mm"))
            .Distinct()
            .OrderBy(x => x)
            .ToList();

        return valid.Count > 0 ? valid : new List<string> { "12:00", "17:30" };
    }

    private static DateTime GetLocalToday() =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, FdiSyncPlanner.VietnamTimeZone).Date;
}
