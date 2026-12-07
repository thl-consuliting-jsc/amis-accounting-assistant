using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using FdiEInvoice.Wpf.Dialogs;

namespace FdiEInvoice.Wpf
{
    public sealed class WpfScheduleGridRow : INotifyPropertyChanged
    {
        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value) return;
                _isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }

        public string Id { get; init; } = "";
        public string CompanyTaxCode { get; init; } = "";
        public string CompanyDisplay { get; init; } = "";
        public bool Enabled { get; init; }
        public string ToggleActionLabel => Enabled ? "Tạm dừng" : "Bật lại";
        public string InvoiceStreamsSummary { get; init; } = "";
        public string TaxStreamsSummary { get; init; } = "";
        public string TimingSummary { get; init; } = "";
        public string NextPlannedText { get; init; } = "";
        public string StatusBadgeText { get; init; } = "";
        public Brush StatusBadgeBg { get; init; } = Brushes.LightGray;
        public Brush StatusBadgeFg { get; init; } = Brushes.Black;
        public string LastRunText { get; init; } = "";
        public string LastError { get; init; } = "";
        public SyncScheduleEntity RawSchedule { get; init; } = new();

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public sealed class WpfCoverageCardItem
    {
        public string Stream { get; init; } = "";
        public string StreamLabel { get; init; } = "";
        public string StatusBadgeText { get; init; } = "";
        public Brush StatusBadgeBg { get; init; } = Brushes.LightGray;
        public Brush StatusBadgeFg { get; init; } = Brushes.Black;
        public Brush CardBorderBrush { get; init; } = Brushes.LightGray;
        public double CardOpacity { get; init; } = 1.0;
        public string VolumeText { get; init; } = "";
        public string WatermarkText { get; init; } = "";
        public string PlannedText { get; init; } = "";
    }

    public sealed class WpfSyncSchedulerEngine : IDisposable
    {
        private sealed record WorkItem(
            string CompanyTaxCode,
            string Mode, // SCHEDULED | MANUAL_NOW | ONBOARDING | AUTH_RESUME | ADHOC_RANGE | ADHOC_TAX
            string? ScheduleId = null,
            string? ExplicitToken = null,
            string? OnboardingScope = null,
            DateTime? OnboardingCustomFrom = null,
            DateTime? AdhocTo = null,
            GdtStreamSelection? OnboardingSelection = null,
            int OnboardingChunkDays = 7,
            bool OnboardingAutoSchedule = true,
            bool OnboardingAutoVerify = true,
            bool ForceRefresh = false,
            string? TaxSharedUser = null,
            string? TaxAccountType = null,
            bool TaxRunDvc = false,
            bool TaxRunTdtTk = false,
            bool TaxRunGnt = false);

        private int _pendingQueueCount;

        private readonly Dispatcher _dispatcher;
        private readonly Func<IEInvoiceRepository?> _repoProvider;
        private readonly TaxPortalSessionStore _taxSessions;
        private readonly DichVuCongPortalClient _dvcClient = new();
        private readonly ThueDienTuPortalClient _tdtClient = new();
        private const int MaxParallelCompanyWorkers = 4;
        private readonly Channel<WorkItem> _channel = Channel.CreateUnbounded<WorkItem>();
        private readonly ConcurrentDictionary<string, byte> _runningCompanies = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, int> _queuedCompanies = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _activeJobCts = new();
        private readonly CancellationTokenSource _lifetimeCts = new();
        private bool _started;
        private string _latestProgressMessage = "";

        public event Action<bool, string>? ProgressChanged;
        public event Action<string>? DataUpdated;

        public bool IsRunningJob => !_activeJobCts.IsEmpty || Volatile.Read(ref _pendingQueueCount) > 0;
        public string LatestProgressMessage => _latestProgressMessage;

        public WpfSyncSchedulerEngine(
            Dispatcher dispatcher,
            Func<IEInvoiceRepository?> repoProvider,
            TaxPortalSessionStore taxSessions)
        {
            _dispatcher = dispatcher;
            _repoProvider = repoProvider;
            _taxSessions = taxSessions;
        }

        public void Start()
        {
            if (_started) return;
            _started = true;
            for (int i = 0; i < MaxParallelCompanyWorkers; i++)
            {
                _ = Task.Run(() => WorkerLoopAsync(_lifetimeCts.Token));
            }
            _ = Task.Run(() => TimerLoopAsync(_lifetimeCts.Token));
        }

        public void StopCurrentRun()
        {
            // Xả sạch hàng đợi đang chờ nếu người dùng chủ động bấm Dừng đồng bộ
            var affectedCompanies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (_channel.Reader.TryRead(out var dropped))
            {
                Interlocked.Exchange(ref _pendingQueueCount, Math.Max(0, _pendingQueueCount - 1));
                DecrementQueued(dropped.CompanyTaxCode);
                affectedCompanies.Add(dropped.CompanyTaxCode);
            }
            _queuedCompanies.Clear();
            bool hadActive = false;
            foreach (var kv in _activeJobCts)
            {
                hadActive = true;
                try { kv.Value.Cancel(); }
                catch { }
            }

            foreach (string mst in affectedCompanies)
                NotifyDataUpdated(mst);

            if (!hadActive)
                ReportProgress(false, "Đã dừng hàng đợi đồng bộ.");
        }

        private bool EnqueueWorkItem(WorkItem item, bool allowDuplicateForSameCompany = false)
        {
            if (!allowDuplicateForSameCompany &&
                (_runningCompanies.ContainsKey(item.CompanyTaxCode) || IsCompanyQueued(item.CompanyTaxCode)))
            {
                return false;
            }

            Interlocked.Increment(ref _pendingQueueCount);
            _queuedCompanies.AddOrUpdate(item.CompanyTaxCode, 1, (_, cur) => cur + 1);
            if (!_channel.Writer.TryWrite(item))
            {
                Interlocked.Decrement(ref _pendingQueueCount);
                DecrementQueued(item.CompanyTaxCode);
                return false;
            }

            NotifyDataUpdated(item.CompanyTaxCode);
            return true;
        }

        private bool IsCompanyQueued(string taxCode) =>
            _queuedCompanies.TryGetValue(taxCode, out int cnt) && cnt > 0;

        private void DecrementQueued(string taxCode)
        {
            while (true)
            {
                if (!_queuedCompanies.TryGetValue(taxCode, out int cur) || cur <= 0)
                    return;
                if (cur == 1)
                {
                    if (_queuedCompanies.TryRemove(new KeyValuePair<string, int>(taxCode, 1)))
                        return;
                }
                else if (_queuedCompanies.TryUpdate(taxCode, cur - 1, cur))
                {
                    return;
                }
            }
        }

        public void TriggerScheduleNow(SyncScheduleEntity schedule, string? explicitToken = null)
        {
            if (EnqueueWorkItem(new WorkItem(
                CompanyTaxCode: schedule.CompanyTaxCode,
                Mode: "MANUAL_NOW",
                ScheduleId: schedule.Id,
                ExplicitToken: explicitToken)))
            {
                ReportProgress(true, $"[{schedule.CompanyTaxCode}] Đã đưa vào hàng đợi đồng bộ nền — có thể chuyển tab thoải mái...");
            }
        }

        public int TriggerSchedulesBatchNow(IEnumerable<(SyncScheduleEntity Schedule, string? Token)> batch)
        {
            int count = 0;
            foreach (var (schedule, token) in batch)
            {
                if (EnqueueWorkItem(new WorkItem(
                    CompanyTaxCode: schedule.CompanyTaxCode,
                    Mode: "MANUAL_NOW",
                    ScheduleId: schedule.Id,
                    ExplicitToken: token)))
                {
                    count++;
                }
            }
            if (count > 0)
                ReportProgress(true, $"Đã xếp hàng đợi đồng bộ liên tiếp cho {count} doanh nghiệp...");
            return count;
        }

        public bool TriggerSingleInvoiceRange(
            string taxCode,
            string token,
            DateTime fromDate,
            DateTime toDate,
            GdtStreamSelection selection,
            bool autoVerifySuppliers,
            bool forceRefresh)
        {
            bool queued = EnqueueWorkItem(new WorkItem(
                CompanyTaxCode: taxCode,
                Mode: "ADHOC_SINGLE",
                ExplicitToken: token,
                OnboardingCustomFrom: fromDate.Date,
                AdhocTo: toDate.Date,
                OnboardingSelection: selection,
                OnboardingAutoVerify: autoVerifySuppliers,
                ForceRefresh: forceRefresh), allowDuplicateForSameCompany: true);

            if (queued)
                ReportProgress(true, $"[{taxCode}] Đang khởi chạy đồng bộ Hóa đơn ({fromDate:dd/MM/yyyy} → {toDate:dd/MM/yyyy}) ở chế độ nền...");
            return queued;
        }

        public int TriggerAdhocBatchRange(
            IEnumerable<CompanyAccountEntity> companies,
            DateTime fromDate,
            DateTime toDate,
            GdtStreamSelection selection,
            bool autoVerifySuppliers,
            bool forceRefresh)
        {
            int count = 0;
            foreach (var comp in companies)
            {
                if (string.IsNullOrWhiteSpace(comp.SavedToken)) continue;
                if (EnqueueWorkItem(new WorkItem(
                    CompanyTaxCode: comp.TaxCode,
                    Mode: "ADHOC_RANGE",
                    ExplicitToken: comp.SavedToken,
                    OnboardingCustomFrom: fromDate.Date,
                    AdhocTo: toDate.Date,
                    OnboardingSelection: selection,
                    OnboardingAutoVerify: autoVerifySuppliers,
                    ForceRefresh: forceRefresh)))
                {
                    count++;
                }
            }
            if (count > 0)
                ReportProgress(true, $"Đã đưa {count} doanh nghiệp vào hàng đợi đồng bộ ({fromDate:dd/MM/yyyy} → {toDate:dd/MM/yyyy})...");
            return count;
        }

        public bool TriggerTaxPortalSync(
            string companyTaxCode,
            string sharedUser,
            string accountType,
            DateTime fromDate,
            DateTime toDate,
            bool runDvc,
            bool runTdtTk,
            bool runGnt)
        {
            bool queued = EnqueueWorkItem(new WorkItem(
                CompanyTaxCode: companyTaxCode,
                Mode: "ADHOC_TAX",
                OnboardingCustomFrom: fromDate.Date,
                AdhocTo: toDate.Date,
                TaxSharedUser: sharedUser,
                TaxAccountType: accountType,
                TaxRunDvc: runDvc,
                TaxRunTdtTk: runTdtTk,
                TaxRunGnt: runGnt), allowDuplicateForSameCompany: true);

            if (queued)
                ReportProgress(true, $"[{companyTaxCode}] Đang chạy nền đồng bộ Thuế điện tử / DVC ({fromDate:dd/MM/yyyy} → {toDate:dd/MM/yyyy})...");
            return queued;
        }

        public void TriggerOnboarding(
            string taxCode,
            string token,
            string scope,
            DateTime? customFrom,
            GdtStreamSelection selection,
            int chunkDays,
            bool autoEnableSchedule,
            bool autoVerifySuppliers)
        {
            if (_runningCompanies.ContainsKey(taxCode) || IsCompanyQueued(taxCode))
                throw new InvalidOperationException($"Công ty {taxCode} đang có tác vụ đồng bộ đang chạy hoặc chờ trong hàng đợi.");

            EnqueueWorkItem(new WorkItem(
                CompanyTaxCode: taxCode,
                Mode: "ONBOARDING",
                ExplicitToken: token,
                OnboardingScope: scope,
                OnboardingCustomFrom: customFrom,
                OnboardingSelection: selection,
                OnboardingChunkDays: chunkDays,
                OnboardingAutoSchedule: autoEnableSchedule,
                OnboardingAutoVerify: autoVerifySuppliers));
            ReportProgress(true, $"[{taxCode}] Đã bắt đầu khởi tạo dữ liệu công ty mới ở chế độ nền...");
        }

        public async Task NotifyAuthRefreshedAsync(string taxCode, string? gdtToken = null)
        {
            if (_repoProvider() is not ISyncScheduleRepository schedRepo) return;
            var schedules = await schedRepo.GetSchedulesAsync(taxCode);
            foreach (var s in schedules.Where(x => x.Enabled))
            {
                bool wasNeedReauth = s.ConnectionState.Equals("NEED_REAUTH", StringComparison.OrdinalIgnoreCase);
                s.ConnectionState = "READY";
                s.RetryCount = 0;
                s.NextRetryAt = null;
                await schedRepo.UpsertScheduleAsync(s);

                if (s.AutoResumeOnLogin && (wasNeedReauth || !s.InitialSyncCompleted))
                {
                    EnqueueWorkItem(new WorkItem(
                        CompanyTaxCode: taxCode,
                        Mode: "AUTH_RESUME",
                        ScheduleId: s.Id,
                        ExplicitToken: gdtToken));
                }
            }
            NotifyDataUpdated(taxCode);
        }

        public async Task<(List<WpfScheduleGridRow> ScheduleRows, List<WpfCoverageCardItem> CurrentCoverage)> BuildDashboardModelsAsync(
            string? selectedCompanyTaxCode)
        {
            var repo = _repoProvider();
            if (repo is not ISyncScheduleRepository schedRepo)
                return (new List<WpfScheduleGridRow>(), new List<WpfCoverageCardItem>());

            var companies = (await repo.GetCompaniesAsync())
                .ToDictionary(c => c.TaxCode, c => c, StringComparer.OrdinalIgnoreCase);
            var schedules = await schedRepo.GetSchedulesAsync();
            DateTime todayLocal = GetLocalToday();
            bool isPeak = FdiSyncPlanner.IsTaxPeakSeason(todayLocal);

            var rows = new List<WpfScheduleGridRow>(schedules.Count);
            foreach (var s in schedules)
            {
                var cov = await schedRepo.GetCoverageAsync(s.CompanyTaxCode);
                DateTime anchor = (s.AnchorFromDate ?? new DateTime(todayLocal.Year, todayLocal.Month, 1)).Date;
                var summaries = BuildSummaries(s, anchor, todayLocal, cov);

                var planned = summaries.Where(x => x.Enabled && x.PlannedFrom.HasValue).ToList();
                string nextText = planned.Count > 0
                    ? $"{planned.Min(x => x.PlannedFrom!.Value):dd/MM/yyyy} → {todayLocal:dd/MM/yyyy} (gối {s.OverlapDays} ngày)"
                    : "Chưa chọn luồng";
                if (s.NextRetryAt.HasValue && s.Enabled)
                {
                    DateTime retryLocal = TimeZoneInfo.ConvertTimeFromUtc(
                        DateTime.SpecifyKind(s.NextRetryAt.Value, DateTimeKind.Utc), FdiSyncPlanner.VietnamTimeZone);
                    nextText += $" · Thử lại lúc {retryLocal:HH:mm}";
                }

                companies.TryGetValue(s.CompanyTaxCode, out var comp);
                string compName = !string.IsNullOrWhiteSpace(s.ScheduleName)
                    ? s.ScheduleName
                    : (comp?.CompanyName ?? s.CompanyTaxCode);

                var invParts = new List<string>(4);
                if (s.PurchaseRegular) invParts.Add("Mua thường");
                if (s.PurchaseSco) invParts.Add("Mua MTT");
                if (s.SoldRegular) invParts.Add("Bán thường");
                if (s.SoldSco) invParts.Add("Bán MTT");

                var taxParts = new List<string>(4);
                if (s.TaxToKhaiDvc) taxParts.Add("TK DVC");
                if (s.TaxToKhaiTdt) taxParts.Add("TK TĐT");
                if (s.TaxGiayNopTien) taxParts.Add("GNT");
                if (isPeak && s.TaxSeasonPeakDaily && taxParts.Count > 0) taxParts.Add("🔥Cao điểm");

                var (badgeText, bgHex, fgHex) = ResolveScheduleBadge(
                    s,
                    _runningCompanies.ContainsKey(s.CompanyTaxCode),
                    IsCompanyQueued(s.CompanyTaxCode));

                DateTime? lastLocal = s.LastRunAt.HasValue
                    ? TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(s.LastRunAt.Value, DateTimeKind.Utc), FdiSyncPlanner.VietnamTimeZone)
                    : null;

                rows.Add(new WpfScheduleGridRow
                {
                    Id = s.Id,
                    CompanyTaxCode = s.CompanyTaxCode,
                    CompanyDisplay = $"{compName} ({s.CompanyTaxCode})",
                    Enabled = s.Enabled,
                    InvoiceStreamsSummary = invParts.Count > 0 ? $"{string.Join(", ", invParts)} [{s.SyncDepth}]" : "Tắt",
                    TaxStreamsSummary = taxParts.Count > 0 ? string.Join(", ", taxParts) : "Tắt",
                    TimingSummary = FormatTimingSummary(s),
                    NextPlannedText = nextText,
                    StatusBadgeText = badgeText,
                    StatusBadgeBg = MakeBrush(bgHex),
                    StatusBadgeFg = MakeBrush(fgHex),
                    LastRunText = lastLocal.HasValue ? lastLocal.Value.ToString("dd/MM/yyyy HH:mm") : "Chưa chạy",
                    LastError = s.LastError ?? "",
                    RawSchedule = s
                });
            }

            var cards = new List<WpfCoverageCardItem>();
            if (!string.IsNullOrWhiteSpace(selectedCompanyTaxCode))
            {
                CompanyDataOverviewDto? curOverview = null;
                if (repo is IDataOverviewRepository ovRepo)
                {
                    var allOv = await ovRepo.GetCompaniesDataOverviewAsync(todayLocal.Year);
                    curOverview = allOv.FirstOrDefault(x => x.CompanyTaxCode.Equals(selectedCompanyTaxCode, StringComparison.OrdinalIgnoreCase));
                }

                var cov = await schedRepo.GetCoverageAsync(selectedCompanyTaxCode);
                var primary = schedules.FirstOrDefault(x => x.CompanyTaxCode.Equals(selectedCompanyTaxCode, StringComparison.OrdinalIgnoreCase))
                    ?? new SyncScheduleEntity
                    {
                        CompanyTaxCode = selectedCompanyTaxCode,
                        AnchorFromDate = new DateTime(todayLocal.Year, todayLocal.Month, 1)
                    };
                companies.TryGetValue(selectedCompanyTaxCode, out var selectedComp);
                bool hasInvAcc = selectedComp != null && CompanyCredentialStore.HasEInvoiceAccount(selectedComp);
                bool hasTaxAcc = selectedComp != null && CompanyCredentialStore.HasTaxPortalAccount(selectedComp);

                DateTime anchor = (primary.AnchorFromDate ?? new DateTime(todayLocal.Year, todayLocal.Month, 1)).Date;
                foreach (var sum in BuildSummaries(primary, anchor, todayLocal, cov))
                {
                    bool isInv = FdiSyncStreamConstants.IsInvoiceStream(sum.Stream);
                    bool missingAccountForStream = isInv ? !hasInvAcc : !hasTaxAcc;

                    string statusTxt = !sum.Enabled
                        ? "Đang tắt"
                        : missingAccountForStream
                            ? (isInv ? "Chưa có TK HĐ" : "Chưa có TK Thuế")
                            : (sum.MissingDaysCount == 0 ? "Đã đủ 100%" : $"Thiếu {sum.MissingDaysCount} ngày");
                    string bg = (!sum.Enabled || missingAccountForStream) ? "#F1F5F9" : (sum.MissingDaysCount == 0 ? "#DCFCE7" : "#FEF3C7");
                    string fg = (!sum.Enabled || missingAccountForStream) ? "#64748B" : (sum.MissingDaysCount == 0 ? "#166534" : "#92400E");
                    string border = (!sum.Enabled || missingAccountForStream) ? "#E2E8F0" : (sum.MissingDaysCount == 0 ? "#BBF7D0" : "#FDE68A");

                    string volumeTxt = curOverview == null ? "" : sum.Stream switch
                    {
                        FdiSyncStreamConstants.PurchaseRegular => $"Đã lưu {todayLocal.Year}: {curOverview.PurchaseRegularCount:N0} HĐ",
                        FdiSyncStreamConstants.PurchaseSco => $"Đã lưu {todayLocal.Year}: {curOverview.PurchaseScoCount:N0} HĐ MTT",
                        FdiSyncStreamConstants.SoldRegular => $"Đã lưu {todayLocal.Year}: {curOverview.SoldRegularCount:N0} HĐ",
                        FdiSyncStreamConstants.SoldSco => $"Đã lưu {todayLocal.Year}: {curOverview.SoldScoCount:N0} HĐ MTT",
                        FdiSyncStreamConstants.ToKhaiDichVuCong => $"Đã lưu {todayLocal.Year}: {curOverview.ToKhaiDvcCount:N0} tờ khai",
                        FdiSyncStreamConstants.ToKhaiThueDienTu => $"Đã lưu {todayLocal.Year}: {curOverview.ToKhaiTdtCount:N0} tờ khai",
                        FdiSyncStreamConstants.GiayNopTien => $"Đã lưu {todayLocal.Year}: {curOverview.GiayNopTienCount:N0} chứng từ",
                        _ => ""
                    };

                    string wmTxt = missingAccountForStream
                        ? "Tự bỏ qua & ghi log (chưa cài tài khoản)"
                        : sum.ConfirmedWatermark.HasValue
                            ? $"Đã quét liền mạch đến: {sum.ConfirmedWatermark.Value:dd/MM/yyyy}"
                            : $"Chưa quét từ mốc đầu kỳ ({anchor:dd/MM/yyyy})";

                    string planTxt = !sum.Enabled
                        ? "Không chạy trong lịch"
                        : missingAccountForStream
                            ? "Sẽ tự động chạy khi bổ sung tài khoản"
                            : sum.PlannedFrom.HasValue
                                ? $"Lượt tới: {sum.PlannedFrom.Value:dd/MM} → {sum.PlannedTo:dd/MM/yyyy}"
                                : "";

                    cards.Add(new WpfCoverageCardItem
                    {
                        Stream = sum.Stream,
                        StreamLabel = sum.StreamLabel,
                        StatusBadgeText = statusTxt,
                        StatusBadgeBg = MakeBrush(bg),
                        StatusBadgeFg = MakeBrush(fg),
                        CardBorderBrush = MakeBrush(border),
                        CardOpacity = (sum.Enabled && !missingAccountForStream) ? 1.0 : 0.72,
                        VolumeText = volumeTxt,
                        WatermarkText = wmTxt,
                        PlannedText = planTxt
                    });
                }
            }

            return (rows, cards);
        }

        private async Task TimerLoopAsync(CancellationToken ct)
        {
            try
            {
                await CleanupStaleRunningSchedulesAsync();
                // Chạy bù lỡ lịch ngay sau khi mở phần mềm 6 giây
                await Task.Delay(TimeSpan.FromSeconds(6), ct);
                await CheckDueSchedulesAsync(ct);

                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
                while (await timer.WaitForNextTickAsync(ct))
                {
                    await CheckDueSchedulesAsync(ct);
                }
            }
            catch (OperationCanceledException) { }
        }

        private async Task CleanupStaleRunningSchedulesAsync()
        {
            try
            {
                if (_repoProvider() is not ISyncScheduleRepository schedRepo) return;
                var schedules = await schedRepo.GetSchedulesAsync();
                foreach (var s in schedules.Where(x => string.Equals(x.LastRunStatus, "RUNNING", StringComparison.OrdinalIgnoreCase)))
                {
                    if (_runningCompanies.ContainsKey(s.CompanyTaxCode)) continue;
                    s.LastRunStatus = s.InitialSyncCompleted ? "COMPLETED" : "PARTIAL";
                    await schedRepo.UpsertScheduleAsync(s);
                    NotifyDataUpdated(s.CompanyTaxCode);
                }
            }
            catch { }
        }

        private async Task HealInterruptedScheduleAsync(string taxCode, string? scheduleId, string fallbackStatus, string? errorNote)
        {
            try
            {
                if (_repoProvider() is not ISyncScheduleRepository schedRepo) return;
                var target = scheduleId != null
                    ? await schedRepo.GetScheduleByIdAsync(scheduleId)
                    : (await schedRepo.GetSchedulesAsync(taxCode)).FirstOrDefault();
                if (target != null && string.Equals(target.LastRunStatus, "RUNNING", StringComparison.OrdinalIgnoreCase))
                {
                    target.LastRunStatus = fallbackStatus;
                    if (!string.IsNullOrWhiteSpace(errorNote))
                        target.LastError = errorNote;
                    await schedRepo.UpsertScheduleAsync(target);
                }
            }
            catch { }
        }

        private async Task CheckDueSchedulesAsync(CancellationToken ct)
        {
            try
            {
                var repo = _repoProvider();
                if (repo is not ISyncScheduleRepository schedRepo) return;
                DateTime nowUtc = DateTime.UtcNow;
                var schedules = await schedRepo.GetSchedulesAsync();
                var companies = (await repo.GetCompaniesAsync())
                    .ToDictionary(c => c.TaxCode, StringComparer.OrdinalIgnoreCase);
                foreach (var s in schedules)
                {
                    if (ct.IsCancellationRequested) break;
                    if (!s.Enabled) continue;
                    bool needsReauth = s.ConnectionState.Equals("NEED_REAUTH", StringComparison.OrdinalIgnoreCase);
                    companies.TryGetValue(s.CompanyTaxCode, out var company);
                    bool canAutoLogin = needsReauth && s.GetEnabledInvoiceStreams().Count > 0 &&
                        !string.IsNullOrWhiteSpace(GetGdtPassword(s.CompanyTaxCode, company));
                    // Planner giữ NEED_REAUTH ngoài hàng đợi; chỉ mở lại lượt đến hạn khi có mật khẩu để lấy token mới.
                    if (canAutoLogin) s.ConnectionState = "READY";
                    bool isDue = FdiSyncPlanner.IsScheduleDueOrMissedOnStartup(s, nowUtc);
                    if (canAutoLogin) s.ConnectionState = "NEED_REAUTH";
                    if (!isDue) continue;
                    EnqueueWorkItem(new WorkItem(s.CompanyTaxCode, "SCHEDULED", ScheduleId: s.Id));
                }
            }
            catch { }
        }

        private async Task WorkerLoopAsync(CancellationToken ct)
        {
            await foreach (var item in _channel.Reader.ReadAllAsync(ct))
            {
                int remaining = Math.Max(0, Interlocked.Decrement(ref _pendingQueueCount));
                DecrementQueued(item.CompanyTaxCode);

                if (!_runningCompanies.TryAdd(item.CompanyTaxCode, 1))
                {
                    NotifyDataUpdated(item.CompanyTaxCode);
                    continue;
                }

                var jobId = Guid.NewGuid();
                using var jobCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                _activeJobCts[jobId] = jobCts;
                NotifyDataUpdated(item.CompanyTaxCode);

                try
                {
                    if (item.Mode == "ONBOARDING" && item.OnboardingSelection != null)
                        await ExecuteOnboardingAsync(item, jobCts.Token);
                    else if ((item.Mode == "ADHOC_RANGE" || item.Mode == "ADHOC_SINGLE") &&
                             item.OnboardingSelection != null &&
                             item.OnboardingCustomFrom.HasValue && item.AdhocTo.HasValue)
                        await ExecuteAdhocRangeAsync(item, remaining, jobCts.Token);
                    else if (item.Mode == "ADHOC_TAX" &&
                             item.OnboardingCustomFrom.HasValue && item.AdhocTo.HasValue)
                        await ExecuteTaxPortalSyncAsync(item, remaining, jobCts.Token);
                    else
                        await ExecuteScheduledItemAsync(item, jobCts.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    await HealInterruptedScheduleAsync(item.CompanyTaxCode, item.ScheduleId, "PARTIAL", "Đã dừng đồng bộ theo yêu cầu người dùng.");
                    bool hasMore = _activeJobCts.Count > 1 || Volatile.Read(ref _pendingQueueCount) > 0;
                    ReportProgress(hasMore, $"Đã dừng đồng bộ theo yêu cầu cho MST {item.CompanyTaxCode}. Các lát đã tải vẫn được bảo toàn.");
                }
                catch (OperationCanceledException)
                {
                    await HealInterruptedScheduleAsync(item.CompanyTaxCode, item.ScheduleId, "PARTIAL", null);
                    break;
                }
                catch (Exception ex)
                {
                    await HealInterruptedScheduleAsync(item.CompanyTaxCode, item.ScheduleId, "FAILED", ex.Message);
                    bool hasMore = _activeJobCts.Count > 1 || Volatile.Read(ref _pendingQueueCount) > 0;
                    ReportProgress(hasMore, $"Lỗi đồng bộ nền [{item.CompanyTaxCode}]: {ex.Message}");
                }
                finally
                {
                    _activeJobCts.TryRemove(jobId, out _);
                    _runningCompanies.TryRemove(item.CompanyTaxCode, out _);
                    NotifyDataUpdated(item.CompanyTaxCode);
                }

                if (Volatile.Read(ref _pendingQueueCount) > 0 && !ct.IsCancellationRequested)
                {
                    try { await Task.Delay(350, ct); }
                    catch (OperationCanceledException) { break; }
                }
            }
        }

        private async Task ExecuteAdhocRangeAsync(WorkItem item, int remainingQueue, CancellationToken jobCt)
        {
            var repo = _repoProvider();
            if (repo == null) return;

            string taxCode = item.CompanyTaxCode;
            DateTime from = item.OnboardingCustomFrom!.Value.Date;
            DateTime to = item.AdhocTo!.Value.Date;
            var selection = item.OnboardingSelection!;
            bool isSingle = item.Mode == "ADHOC_SINGLE";
            string queueNote = remainingQueue > 0 ? $" (Còn {remainingQueue} tác vụ chờ)" : "";

            ReportProgress(true, $"[{taxCode}] Đang đồng bộ Hóa đơn {from:dd/MM/yyyy} → {to:dd/MM/yyyy}{queueNote}...");

            var gdt = CreateWpfGdtClient();
            string storageDir = Path.Combine(AppContext.BaseDirectory, "XmlStorage", taxCode);
            var alreadyComplete = item.ForceRefresh
                ? null
                : await BuildAlreadyCompleteInvoiceKeysAsync(repo, taxCode, selection, from, to);

            var liveProgress = new Progress<string>(detail =>
                ReportProgress(true, $"[{taxCode}] HĐĐT ({from:dd/MM}→{to:dd/MM/yyyy}): {detail}{queueNote}"));

            bool wantFull = selection.SyncDepth == FdiSyncDepthConstants.Full;
            var detailed = await gdt.FetchInvoicesByStreamsAsync(
                item.ExplicitToken!, taxCode, from, to, selection, wantFull, wantFull, storageDir, alreadyComplete, liveProgress);

            jobCt.ThrowIfCancellationRequested();
            var (inserted, updated) = await repo.UpsertInvoicesAsync(taxCode, detailed.Invoices);

            if (repo is ISyncScheduleRepository schedRepo && detailed.StreamOutcomes.Count > 0)
            {
                var covBatch = detailed.StreamOutcomes
                    .Where(o => !(selection.SyncDepth == FdiSyncDepthConstants.StatusOnly && o.Succeeded))
                    .Select(o => new SyncCoverageEntry
                    {
                        CompanyTaxCode = taxCode,
                        Stream = o.Stream,
                        DateFrom = from,
                        DateTo = to,
                        SyncDepth = selection.SyncDepth,
                        Status = o.Succeeded ? "COMPLETED" : (o.FetchedCount > 0 ? "PARTIAL" : "FAILED"),
                        FetchedCount = o.FetchedCount,
                        ErrorMessage = o.ErrorMessage
                    }).ToList();
                if (covBatch.Count > 0)
                    await schedRepo.UpsertCoverageBatchAsync(covBatch);
            }

            if (item.OnboardingAutoVerify && (selection.PurchaseRegular || selection.PurchaseSco) && detailed.Invoices.Count > 0)
                await repo.ExtractSuppliersFromInvoicesAsync(taxCode, from, to);

            bool hasErr = detailed.Warnings.Any(w => !w.StartsWith("OK ", StringComparison.OrdinalIgnoreCase));
            string streamNames = string.Join(", ", selection.EnabledStreams().Select(FdiSyncStreamConstants.DisplayName));
            string modeLabel = isSingle ? streamNames : "Đồng bộ hàng loạt";
            await repo.AddSyncHistoryAsync(new SyncHistoryEntity
            {
                CompanyTaxCode = taxCode,
                Type = "HDDT",
                DocumentTye = selection.SoldRegular || selection.SoldSco ? "SOLD_INVOICE" : "PURCHASE_INVOICE",
                DateFrom = from,
                DateTo = to,
                TotalDocument = detailed.Invoices.Count,
                SyncedDocument = inserted + updated,
                Status = hasErr ? "ERROR" : "COMPLETED",
                Description = $"[{modeLabel}] {(hasErr ? "chưa đầy đủ" : "hoàn tất")}: {detailed.Invoices.Count} HĐ ({inserted} mới, {updated} cập nhật). {string.Join(" | ", detailed.Warnings)}"
            });

            bool stillQueued = HasOtherActiveOrQueuedWork(taxCode);
            string errTail = hasErr ? $" — Cảnh báo: {string.Join(" | ", detailed.Warnings.Where(w => !w.StartsWith("OK ", StringComparison.OrdinalIgnoreCase)).Take(2))}" : "";
            ReportProgress(stillQueued, $"[{taxCode}] Hoàn tất HĐĐT ({from:dd/MM}→{to:dd/MM/yyyy}): {detailed.Invoices.Count} HĐ ({inserted} mới, {updated} cập nhật){errTail}{queueNote}.");
            NotifyDataUpdated(taxCode);
        }

        private async Task ExecuteTaxPortalSyncAsync(WorkItem item, int remainingQueue, CancellationToken jobCt)
        {
            var repo = _repoProvider();
            if (repo is not ITaxDocumentRepository taxRepo) return;

            string taxCode = item.CompanyTaxCode;
            string sharedUser = !string.IsNullOrWhiteSpace(item.TaxSharedUser) ? item.TaxSharedUser! : taxCode;
            string accType = string.Equals(item.TaxAccountType, "CN", StringComparison.OrdinalIgnoreCase) ? "CN" : "DN";
            DateTime from = item.OnboardingCustomFrom!.Value.Date;
            DateTime to = item.AdhocTo!.Value.Date;
            string queueNote = remainingQueue > 0 ? $" (Còn {remainingQueue} tác vụ chờ)" : "";
            string storageDir = Path.Combine(
                AppContext.BaseDirectory, "Data", "ThueDienTu",
                DichVuCongPortalClient.SanitizeFileName(taxCode.Trim()));

            string tdtPortal = accType == "CN" && !item.TaxRunGnt && item.TaxRunTdtTk
                ? TaxPortalKindConstants.CaNhan
                : TaxPortalKindConstants.ThueDienTu;

            var dvcSession = item.TaxRunDvc ? _taxSessions.FindLatestAuthenticated(taxCode, TaxPortalKindConstants.DichVuCong) : null;
            var tdtSession = (item.TaxRunTdtTk || item.TaxRunGnt)
                ? (_taxSessions.FindLatestAuthenticated(taxCode, tdtPortal)
                   ?? _taxSessions.FindLatestAuthenticated(taxCode, TaxPortalKindConstants.ThueDienTu)
                   ?? _taxSessions.FindLatestAuthenticated(taxCode, TaxPortalKindConstants.CaNhan))
                : null;

            ReportProgress(true, $"[{taxCode}] Đang đồng bộ nền Thuế điện tử / DVC ({from:dd/MM/yyyy} → {to:dd/MM/yyyy}){queueNote}...");

            var summaryBag = new ConcurrentQueue<(int Order, string Label, int Fetched, int Inserted, int Updated, bool Ok)>();
            var warningBag = new ConcurrentQueue<string>();

            async Task RunDvcAsync()
            {
                if (!item.TaxRunDvc) return;
                if (dvcSession == null || !dvcSession.IsAuthenticated)
                {
                    warningBag.Enqueue("Phiên Dịch vụ công chưa kết nối.");
                    return;
                }

                const string desc = "Đồng bộ tờ khai (Dịch vụ công)";
                var hist = new SyncHistoryEntity
                {
                    Id = Guid.NewGuid().ToString(),
                    CompanyTaxCode = sharedUser,
                    Type = "TDT",
                    DocumentTye = "TO_KHAI",
                    DateFrom = from,
                    DateTo = to,
                    Status = "IN_PROGRESS",
                    Description = desc
                };
                await repo.AddSyncHistoryAsync(hist);

                dvcSession.Touch();
                var (items, w, err) = await _dvcClient.FetchDeclarationsAsync(
                    dvcSession, sharedUser, accType, from, to, storageDir,
                    info => ReportProgress(true, $"[{taxCode}] Tờ khai DVC: {info.Message}{queueNote}"),
                    null, jobCt);
                dvcSession.Touch();

                int ins = 0, upd = 0;
                if (items.Count > 0)
                    (ins, upd) = await taxRepo.UpsertToKhaiAsync(sharedUser, items);

                string st = err && (ins + upd == 0) ? "ERROR" : "COMPLETED";
                string finalDesc = w.Count > 0 ? $"{desc} | {string.Join(" | ", w.Take(3))}" : desc;
                await taxRepo.UpdateSyncHistoryAsync(hist.Id, st, items.Count, ins + upd, finalDesc);
                if (repo is ISyncScheduleRepository schedRepoDvc)
                {
                    await schedRepoDvc.UpsertCoverageAsync(new SyncCoverageEntry
                    {
                        CompanyTaxCode = taxCode,
                        Stream = FdiSyncStreamConstants.ToKhaiDichVuCong,
                        DateFrom = from,
                        DateTo = to,
                        SyncDepth = FdiSyncDepthConstants.Full,
                        Status = !err ? "COMPLETED" : (items.Count > 0 ? "PARTIAL" : "FAILED"),
                        FetchedCount = items.Count,
                        ErrorMessage = err ? string.Join(" | ", w.Take(2)) : null
                    });
                }

                foreach (var warn in w) warningBag.Enqueue(warn);
                summaryBag.Enqueue((1, $"DVC: {items.Count:N0}", items.Count, ins, upd, st == "COMPLETED"));
                NotifyDataUpdated(taxCode);
            }

            async Task RunTdtAndGntAsync()
            {
                if (!item.TaxRunTdtTk && !item.TaxRunGnt) return;
                if (tdtSession == null || !tdtSession.IsAuthenticated)
                {
                    warningBag.Enqueue("Phiên Thuế điện tử chưa kết nối.");
                    return;
                }

                if (item.TaxRunTdtTk)
                {
                    const string desc = "Đồng bộ tờ khai (Thuế điện tử)";
                    var hist = new SyncHistoryEntity
                    {
                        Id = Guid.NewGuid().ToString(),
                        CompanyTaxCode = sharedUser,
                        Type = "TDT",
                        DocumentTye = "TO_KHAI",
                        DateFrom = from,
                        DateTo = to,
                        Status = "IN_PROGRESS",
                        Description = desc
                    };
                    await repo.AddSyncHistoryAsync(hist);

                    tdtSession.Touch();
                    var (items, w, err) = accType == "CN"
                        ? await _tdtClient.FetchPersonalDeclarationsAsync(
                            tdtSession, sharedUser, from, to, storageDir,
                            info => ReportProgress(true, $"[{taxCode}] Tờ khai TĐT: Đã tải {info.ProcessedItems} hồ sơ...{queueNote}"),
                            null, jobCt)
                        : await _tdtClient.FetchEnterpriseDeclarationsAsync(
                            tdtSession, sharedUser, from, to, storageDir,
                            info => ReportProgress(true, $"[{taxCode}] Tờ khai TĐT: {info.Message}{queueNote}"),
                            null, jobCt);
                    tdtSession.Touch();

                    int ins = 0, upd = 0;
                    if (items.Count > 0)
                        (ins, upd) = await taxRepo.UpsertToKhaiAsync(sharedUser, items);

                    string st = err && (ins + upd == 0) ? "ERROR" : "COMPLETED";
                    string finalDesc = w.Count > 0 ? $"{desc} | {string.Join(" | ", w.Take(3))}" : desc;
                    await taxRepo.UpdateSyncHistoryAsync(hist.Id, st, items.Count, ins + upd, finalDesc);
                    if (repo is ISyncScheduleRepository schedRepoTdt)
                    {
                        await schedRepoTdt.UpsertCoverageAsync(new SyncCoverageEntry
                        {
                            CompanyTaxCode = taxCode,
                            Stream = FdiSyncStreamConstants.ToKhaiThueDienTu,
                            DateFrom = from,
                            DateTo = to,
                            SyncDepth = FdiSyncDepthConstants.Full,
                            Status = !err ? "COMPLETED" : (items.Count > 0 ? "PARTIAL" : "FAILED"),
                            FetchedCount = items.Count,
                            ErrorMessage = err ? string.Join(" | ", w.Take(2)) : null
                        });
                    }

                    foreach (var warn in w) warningBag.Enqueue(warn);
                    summaryBag.Enqueue((2, $"TK TĐT: {items.Count:N0}", items.Count, ins, upd, st == "COMPLETED"));
                    NotifyDataUpdated(taxCode);
                }

                if (item.TaxRunGnt)
                {
                    jobCt.ThrowIfCancellationRequested();
                    const string desc = "Đồng bộ giấy nộp tiền";
                    var hist = new SyncHistoryEntity
                    {
                        Id = Guid.NewGuid().ToString(),
                        CompanyTaxCode = sharedUser,
                        Type = "TDT",
                        DocumentTye = "GIAY_NOP_TIEN",
                        DateFrom = from,
                        DateTo = to,
                        Status = "IN_PROGRESS",
                        Description = desc
                    };
                    await repo.AddSyncHistoryAsync(hist);

                    tdtSession.Touch();
                    var (items, w, err) = await _tdtClient.FetchPaymentVouchersAsync(
                        tdtSession, sharedUser, from, to, storageDir,
                        info => ReportProgress(true, $"[{taxCode}] Giấy nộp tiền: {info.Message}{queueNote}"),
                        null, jobCt);
                    tdtSession.Touch();

                    int ins = 0, upd = 0;
                    if (items.Count > 0)
                        (ins, upd) = await taxRepo.UpsertGiayNopTienAsync(sharedUser, items);

                    string st = err && (ins + upd == 0) ? "ERROR" : "COMPLETED";
                    string finalDesc = w.Count > 0 ? $"{desc} | {string.Join(" | ", w.Take(3))}" : desc;
                    await taxRepo.UpdateSyncHistoryAsync(hist.Id, st, items.Count, ins + upd, finalDesc);
                    if (repo is ISyncScheduleRepository schedRepoGnt)
                    {
                        await schedRepoGnt.UpsertCoverageAsync(new SyncCoverageEntry
                        {
                            CompanyTaxCode = taxCode,
                            Stream = FdiSyncStreamConstants.GiayNopTien,
                            DateFrom = from,
                            DateTo = to,
                            SyncDepth = FdiSyncDepthConstants.Full,
                            Status = !err ? "COMPLETED" : (items.Count > 0 ? "PARTIAL" : "FAILED"),
                            FetchedCount = items.Count,
                            ErrorMessage = err ? string.Join(" | ", w.Take(2)) : null
                        });
                    }

                    foreach (var warn in w) warningBag.Enqueue(warn);
                    summaryBag.Enqueue((3, $"GNT: {items.Count:N0}", items.Count, ins, upd, st == "COMPLETED"));
                    NotifyDataUpdated(taxCode);
                }
            }

            await Task.WhenAll(RunDvcAsync(), RunTdtAndGntAsync());

            var ordered = summaryBag.OrderBy(x => x.Order).ToList();
            int totalFetched = ordered.Sum(x => x.Fetched);
            int totalInserted = ordered.Sum(x => x.Inserted);
            int totalUpdated = ordered.Sum(x => x.Updated);
            bool stillQueued = HasOtherActiveOrQueuedWork(taxCode);
            string parts = ordered.Count > 0 ? string.Join(" · ", ordered.Select(x => x.Label)) : "0 hồ sơ";
            string warns = warningBag.IsEmpty ? "" : $" — Lưu ý: {string.Join(" | ", warningBag.Distinct().Take(2))}";

            ReportProgress(stillQueued, $"[{taxCode}] Hoàn tất Thuế điện tử ({parts}) — Tổng {totalFetched:N0} hồ sơ ({totalInserted:N0} mới, {totalUpdated:N0} cập nhật){warns}{queueNote}.");
            NotifyDataUpdated(taxCode);
        }

        private async Task ExecuteOnboardingAsync(WorkItem item, CancellationToken jobCt)
        {
            var repo = _repoProvider();
            if (repo is not ISyncScheduleRepository schedRepo) return;

            string taxCode = item.CompanyTaxCode;
            DateTime todayLocal = GetLocalToday();
            DateTime fromDate = FdiSyncPlanner.ResolveOnboardingStartDate(item.OnboardingScope, todayLocal, item.OnboardingCustomFrom);
            var selection = item.OnboardingSelection!;

            var existingCoverage = await schedRepo.GetCoverageAsync(taxCode);
            var plan = FdiSyncPlanner.PlanOnboardingBackfill(
                selection.EnabledStreams(), fromDate, todayLocal, item.OnboardingChunkDays, selection.SyncDepth, existingCoverage);

            var pending = plan.Where(x => !x.Skipped).ToList();
            var groupedSlices = pending.GroupBy(c => (c.DateFrom, c.DateTo, c.SyncDepth, c.Reason)).ToList();

            var gdt = CreateWpfGdtClient();
            string storageDir = Path.Combine(AppContext.BaseDirectory, "XmlStorage", taxCode);
            int totalFetched = 0;
            bool anyError = false;
            bool anyAuthError = false;
            string? lastErr = null;
            bool fastRefreshed = false;

            int sliceIdx = 0;
            foreach (var slice in groupedSlices)
            {
                jobCt.ThrowIfCancellationRequested();
                sliceIdx++;
                bool isFast = slice.Key.Reason == "ONBOARDING_FAST";

                if (!isFast && !fastRefreshed)
                {
                    fastRefreshed = true;
                    NotifyDataUpdated(taxCode);
                }

                string phaseText = isFast ? "Pha 1 - Mở nhanh kỳ hiện tại" : "Pha 2 - Tải lùi lịch sử";
                ReportProgress(true, $"[{taxCode}] {phaseText} ({sliceIdx}/{groupedSlices.Count}): {slice.Key.DateFrom:dd/MM/yyyy} → {slice.Key.DateTo:dd/MM/yyyy}...");

                var sliceSel = new GdtStreamSelection
                {
                    PurchaseRegular = slice.Any(x => x.Stream == FdiSyncStreamConstants.PurchaseRegular),
                    PurchaseSco = slice.Any(x => x.Stream == FdiSyncStreamConstants.PurchaseSco),
                    SoldRegular = slice.Any(x => x.Stream == FdiSyncStreamConstants.SoldRegular),
                    SoldSco = slice.Any(x => x.Stream == FdiSyncStreamConstants.SoldSco),
                    SyncDepth = slice.Key.SyncDepth
                };

                var alreadyComplete = await BuildAlreadyCompleteInvoiceKeysAsync(repo, taxCode, sliceSel, slice.Key.DateFrom, slice.Key.DateTo);
                bool wantFull = sliceSel.SyncDepth == FdiSyncDepthConstants.Full;
                var sliceProgress = new Progress<string>(detail =>
                    ReportProgress(true, $"[{taxCode}] {phaseText} ({sliceIdx}/{groupedSlices.Count} · {slice.Key.DateFrom:dd/MM}→{slice.Key.DateTo:dd/MM/yyyy}): {detail}"));

                var detailed = await gdt.FetchInvoicesByStreamsAsync(
                    item.ExplicitToken!, taxCode, slice.Key.DateFrom, slice.Key.DateTo,
                    sliceSel, wantFull, wantFull, storageDir, alreadyComplete, sliceProgress);

                var (inserted, updated) = await repo.UpsertInvoicesAsync(taxCode, detailed.Invoices);
                totalFetched += detailed.Invoices.Count;

                var coverageBatch = detailed.StreamOutcomes.Select(o => new SyncCoverageEntry
                {
                    CompanyTaxCode = taxCode,
                    Stream = o.Stream,
                    DateFrom = slice.Key.DateFrom,
                    DateTo = slice.Key.DateTo,
                    SyncDepth = sliceSel.SyncDepth,
                    Status = o.Succeeded ? "COMPLETED" : (o.FetchedCount > 0 ? "PARTIAL" : "FAILED"),
                    FetchedCount = o.FetchedCount,
                    ErrorMessage = o.ErrorMessage
                }).ToList();
                await schedRepo.UpsertCoverageBatchAsync(coverageBatch);

                await repo.AddSyncHistoryAsync(new SyncHistoryEntity
                {
                    CompanyTaxCode = taxCode,
                    Type = "HDDT",
                    DocumentTye = sliceSel.SoldRegular || sliceSel.SoldSco ? "SOLD_INVOICE" : "PURCHASE_INVOICE",
                    DateFrom = slice.Key.DateFrom,
                    DateTo = slice.Key.DateTo,
                    TotalDocument = detailed.Invoices.Count,
                    SyncedDocument = inserted + updated,
                    Status = detailed.StreamOutcomes.All(o => o.Succeeded) ? "COMPLETED" : "ERROR",
                    Description = $"[Khởi tạo lần đầu] {slice.Key.DateFrom:dd/MM}→{slice.Key.DateTo:dd/MM/yyyy}: {detailed.Invoices.Count} HĐ"
                });

                if (detailed.AnyAuthFailure)
                {
                    anyAuthError = true;
                    anyError = true;
                    lastErr = "HTTP 401 - Token GDT đã hết hạn.";
                    break;
                }

                var errs = detailed.Warnings.Where(w => !w.StartsWith("OK ", StringComparison.OrdinalIgnoreCase)).ToList();
                if (errs.Count > 0)
                {
                    anyError = true;
                    lastErr = string.Join(" | ", errs.Take(2));
                }

                if (!isFast)
                    await Task.Delay(400, jobCt);
            }

            await repo.ExtractSuppliersFromInvoicesAsync(taxCode, fromDate, todayLocal);
            if (item.OnboardingAutoVerify && !anyAuthError)
            {
                try
                {
                    using var supHttp = SupplierRiskService.CreateDefaultHttpClient();
                    var supSvc = new SupplierRiskService(supHttp);
                    await supSvc.BatchLookupTaxCodesAsync(repo, taxCode, SupplierSyncMode.Missing, fromDate, todayLocal, ct: jobCt);
                    await repo.ApplySupplierStatusToInvoicesAsync(taxCode, fromDate, todayLocal);
                }
                catch { }
            }

            if (item.OnboardingAutoSchedule)
            {
                var existing = (await schedRepo.GetSchedulesAsync(taxCode)).FirstOrDefault()
                    ?? new SyncScheduleEntity { CompanyTaxCode = taxCode };
                existing.Enabled = true;
                existing.PurchaseRegular = selection.PurchaseRegular;
                existing.PurchaseSco = selection.PurchaseSco;
                existing.SoldRegular = selection.SoldRegular;
                existing.SoldSco = selection.SoldSco;
                existing.InvoicePreset = FdiInvoicePresetConstants.DetectPreset(
                    selection.PurchaseRegular, selection.PurchaseSco, selection.SoldRegular, selection.SoldSco);
                existing.SyncDepth = selection.SyncDepth;
                existing.AnchorFromDate = fromDate;
                existing.InitialSyncCompleted = !anyError;
                existing.ConnectionState = anyAuthError ? "NEED_REAUTH" : "READY";
                existing.LastRunAt = DateTime.UtcNow;
                existing.LastRunStatus = anyAuthError ? "NEED_REAUTH" : (anyError ? "PARTIAL" : "COMPLETED");
                existing.LastError = lastErr;
                existing.NextScheduledAt = FdiSyncPlanner.ComputeNextScheduledAtUtc(existing, DateTime.UtcNow);
                await schedRepo.UpsertScheduleAsync(existing);
            }

            bool hasMoreQueued = HasOtherActiveOrQueuedWork(taxCode);
            ReportProgress(hasMoreQueued, !anyError
                ? $"[{taxCode}] Hoàn tất khởi tạo lần đầu ({totalFetched:N0} hóa đơn). Đã bật lịch đồng bộ tự động!"
                : $"[{taxCode}] Đã lưu an toàn {totalFetched:N0} hóa đơn; các lát dở dang đã đánh dấu để chạy bù tiếp.");
            NotifyDataUpdated(taxCode);
        }

        private async Task ExecuteScheduledItemAsync(WorkItem item, CancellationToken jobCt)
        {
            var repo = _repoProvider();
            if (repo is not ISyncScheduleRepository schedRepo) return;

            var schedule = item.ScheduleId != null
                ? await schedRepo.GetScheduleByIdAsync(item.ScheduleId)
                : (await schedRepo.GetSchedulesAsync(item.CompanyTaxCode)).FirstOrDefault();
            if (schedule == null) return;

            string taxCode = schedule.CompanyTaxCode;
            DateTime todayLocal = GetLocalToday();
            DateTime anchor = (schedule.AnchorFromDate ?? new DateTime(todayLocal.Year, todayLocal.Month, 1)).Date;
            var coverage = await schedRepo.GetCoverageAsync(taxCode);

            var invStreams = schedule.GetEnabledInvoiceStreams();
            var taxStreams = schedule.GetEnabledTaxStreams();

            var invChunks = FdiSyncPlanner.PlanIncrementalRun(
                invStreams, anchor, todayLocal, schedule.OverlapDays, schedule.ChunkDays, schedule.SyncDepth, coverage);
            var taxChunks = FdiSyncPlanner.PlanIncrementalRun(
                taxStreams, anchor, todayLocal, schedule.OverlapDays, 30, FdiSyncDepthConstants.Full, coverage);

            schedule.LastRunStatus = "RUNNING";
            await schedRepo.UpsertScheduleAsync(schedule);
            NotifyDataUpdated(taxCode);

            var companies = await repo.GetCompaniesAsync();
            var comp = companies.FirstOrDefault(c => c.TaxCode.Equals(taxCode, StringComparison.OrdinalIgnoreCase));

            bool hasInvAccount = CompanyCredentialStore.HasEInvoiceAccount(comp) || !string.IsNullOrWhiteSpace(item.ExplicitToken);
            bool hasTaxAccount = CompanyCredentialStore.HasTaxPortalAccount(comp);
            bool wantInv = invStreams.Count > 0;
            bool wantTax = taxStreams.Count > 0;

            // Nếu công ty chưa khai báo tài khoản cho bất kỳ luồng nào đang bật -> bỏ qua ngay và chỉ ghi log
            if ((!wantInv || !hasInvAccount) && (!wantTax || !hasTaxAccount))
            {
                DateTime skipUtc = DateTime.UtcNow;
                string compLabel = comp?.DisplayLabel ?? taxCode;
                await repo.AddSyncHistoryAsync(new SyncHistoryEntity
                {
                    CompanyTaxCode = taxCode,
                    Type = wantInv ? "HDDT" : "TDT",
                    DocumentTye = "AUTO_SCHEDULE",
                    DateFrom = anchor,
                    DateTo = todayLocal,
                    TotalDocument = 0,
                    SyncedDocument = 0,
                    Status = "SKIPPED",
                    Description = $"[Lịch tự động] Bỏ qua {compLabel}: Chưa khai báo tài khoản đồng bộ."
                });

                schedule.ConnectionState = "SKIPPED_NO_ACCOUNT";
                schedule.LastRunStatus = "SKIPPED";
                schedule.LastRunAt = skipUtc;
                schedule.LastError = "Bỏ qua: Công ty chưa khai báo tài khoản đồng bộ.";
                schedule.RetryCount = 0;
                schedule.NextRetryAt = null;
                schedule.NextScheduledAt = FdiSyncPlanner.ComputeNextScheduledAtUtc(schedule, skipUtc);
                await schedRepo.UpsertScheduleAsync(schedule);

                bool moreInQueue = HasOtherActiveOrQueuedWork(taxCode);
                ReportProgress(moreInQueue, $"[{taxCode}] Bỏ qua công ty chưa có tài khoản (đã ghi log).");
                NotifyDataUpdated(taxCode);
                return;
            }

            int totalFetched = 0;
            int completedSlices = 0;
            bool anyAuthError = false;
            var skipNotes = new List<string>();
            var errors = new List<string>();

            // 1. Đồng bộ Hóa đơn điện tử
            if (invChunks.Count > 0)
            {
                var gdt = CreateWpfGdtClient();
                string? token = null;
                string loginError = "";
                if (!hasInvAccount)
                {
                    skipNotes.Add("Bỏ qua HĐĐT (chưa có TK GDT)");
                    await repo.AddSyncHistoryAsync(new SyncHistoryEntity
                    {
                        CompanyTaxCode = taxCode,
                        Type = "HDDT",
                        DocumentTye = "AUTO_SCHEDULE",
                        DateFrom = anchor,
                        DateTo = todayLocal,
                        TotalDocument = 0,
                        SyncedDocument = 0,
                        Status = "SKIPPED",
                        Description = "[Lịch tự động] Bỏ qua Hóa đơn điện tử: Công ty chưa khai báo tài khoản GDT."
                    });
                }
                else
                {
                    (token, loginError) = await AcquireFreshGdtTokenAsync(gdt, repo, comp, taxCode, jobCt);
                }

                if (hasInvAccount && string.IsNullOrWhiteSpace(token))
                {
                    skipNotes.Add("Bỏ qua HĐĐT (không lấy được Token GDT mới)");
                    errors.Add(loginError);
                    anyAuthError = true;
                    await repo.AddSyncHistoryAsync(new SyncHistoryEntity
                    {
                        CompanyTaxCode = taxCode,
                        Type = "HDDT",
                        DocumentTye = "AUTO_SCHEDULE",
                        DateFrom = anchor,
                        DateTo = todayLocal,
                        TotalDocument = 0,
                        SyncedDocument = 0,
                        Status = "ERROR",
                        Description = $"[Lịch tự động] Không lấy được Token GDT mới: {loginError}"
                    });
                }
                else if (!string.IsNullOrWhiteSpace(token))
                {
                    string storageDir = Path.Combine(AppContext.BaseDirectory, "XmlStorage", taxCode);
                    var grouped = invChunks.GroupBy(c => (c.DateFrom, c.DateTo, c.SyncDepth)).ToList();
                    int idx = 0;
                    foreach (var g in grouped)
                    {
                        jobCt.ThrowIfCancellationRequested();
                        idx++;
                        ReportProgress(true, $"[{taxCode}] Đang đồng bộ Hóa đơn ({idx}/{grouped.Count}): {g.Key.DateFrom:dd/MM} → {g.Key.DateTo:dd/MM/yyyy}...");

                        var sel = new GdtStreamSelection
                        {
                            PurchaseRegular = g.Any(x => x.Stream == FdiSyncStreamConstants.PurchaseRegular),
                            PurchaseSco = g.Any(x => x.Stream == FdiSyncStreamConstants.PurchaseSco),
                            SoldRegular = g.Any(x => x.Stream == FdiSyncStreamConstants.SoldRegular),
                            SoldSco = g.Any(x => x.Stream == FdiSyncStreamConstants.SoldSco),
                            SyncDepth = g.Key.SyncDepth
                        };

                        var alreadyComplete = await BuildAlreadyCompleteInvoiceKeysAsync(repo, taxCode, sel, g.Key.DateFrom, g.Key.DateTo);
                        bool wantFull = sel.SyncDepth == FdiSyncDepthConstants.Full;
                        var sliceProgress = new Progress<string>(detail =>
                            ReportProgress(true, $"[{taxCode}] Hóa đơn ({idx}/{grouped.Count} · {g.Key.DateFrom:dd/MM}→{g.Key.DateTo:dd/MM/yyyy}): {detail}"));

                        var detailed = await gdt.FetchInvoicesByStreamsAsync(
                            token, taxCode, g.Key.DateFrom, g.Key.DateTo, sel, wantFull, wantFull, storageDir, alreadyComplete, sliceProgress);

                        var (inserted, updated) = await repo.UpsertInvoicesAsync(taxCode, detailed.Invoices);
                        totalFetched += detailed.Invoices.Count;
                        completedSlices += detailed.StreamOutcomes.Count(o => o.Succeeded);

                        var covBatch = detailed.StreamOutcomes
                            .Where(o => !(sel.SyncDepth == FdiSyncDepthConstants.StatusOnly && o.Succeeded))
                            .Select(o => new SyncCoverageEntry
                            {
                                CompanyTaxCode = taxCode,
                                Stream = o.Stream,
                                DateFrom = g.Key.DateFrom,
                                DateTo = g.Key.DateTo,
                                SyncDepth = sel.SyncDepth,
                                Status = o.Succeeded ? "COMPLETED" : (o.FetchedCount > 0 ? "PARTIAL" : "FAILED"),
                                FetchedCount = o.FetchedCount,
                                ErrorMessage = o.ErrorMessage
                            }).ToList();
                        if (covBatch.Count > 0)
                            await schedRepo.UpsertCoverageBatchAsync(covBatch);

                        await repo.AddSyncHistoryAsync(new SyncHistoryEntity
                        {
                            CompanyTaxCode = taxCode,
                            Type = "HDDT",
                            DocumentTye = sel.SoldRegular || sel.SoldSco ? "SOLD_INVOICE" : "PURCHASE_INVOICE",
                            DateFrom = g.Key.DateFrom,
                            DateTo = g.Key.DateTo,
                            TotalDocument = detailed.Invoices.Count,
                            SyncedDocument = inserted + updated,
                            Status = detailed.StreamOutcomes.All(o => o.Succeeded) ? "COMPLETED" : "ERROR",
                            Description = $"[Lịch tự động - {string.Join(", ", sel.EnabledStreams().Select(FdiSyncStreamConstants.DisplayName))}] {detailed.Invoices.Count} HĐ"
                        });

                        if (detailed.AnyAuthFailure)
                        {
                            anyAuthError = true;
                            errors.Add("HTTP 401 - Cổng TCT từ chối Token GDT vừa cấp; cần kiểm tra tài khoản GDT.");
                            break;
                        }

                        foreach (var w in detailed.Warnings.Where(w => !w.StartsWith("OK ", StringComparison.OrdinalIgnoreCase)))
                            errors.Add(w);
                    }

                    if (schedule.AutoVerifySuppliers && (schedule.PurchaseRegular || schedule.PurchaseSco))
                        await repo.ExtractSuppliersFromInvoicesAsync(taxCode, anchor, todayLocal);
                }
            }

            // 2. Đồng bộ Tờ khai & Giấy nộp tiền (bỏ qua và chỉ ghi log nếu chưa có tài khoản Thuế hoặc chưa mở phiên)
            if (taxChunks.Count > 0 && !hasTaxAccount)
            {
                skipNotes.Add("Bỏ qua Tờ khai/GNT (chưa có TK Thuế điện tử)");
                await repo.AddSyncHistoryAsync(new SyncHistoryEntity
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
            else if (taxChunks.Count > 0 && repo is ITaxDocumentRepository taxRepo)
            {
                string taxUser = !string.IsNullOrWhiteSpace(comp?.TdtUsername) ? comp.TdtUsername! : $"{taxCode}-QL";
                string accType = string.Equals(comp?.CompanyType, "CN", StringComparison.OrdinalIgnoreCase) ? "CN" : "DN";
                string taxStorageDir = Path.Combine(AppContext.BaseDirectory, "Data", "ThueDienTu",
                    DichVuCongPortalClient.SanitizeFileName(taxCode.Trim()));
                bool loggedMissingTaxSession = false;

                foreach (var tc in taxChunks)
                {
                    jobCt.ThrowIfCancellationRequested();
                    string portal = tc.Stream == FdiSyncStreamConstants.ToKhaiDichVuCong
                        ? TaxPortalKindConstants.DichVuCong
                        : (accType == "CN" && tc.Stream != FdiSyncStreamConstants.GiayNopTien ? TaxPortalKindConstants.CaNhan : TaxPortalKindConstants.ThueDienTu);

                    var session = _taxSessions.FindLatestAuthenticated(taxCode, portal);
                    if (session == null || !session.IsAuthenticated)
                    {
                        if (!loggedMissingTaxSession)
                        {
                            loggedMissingTaxSession = true;
                            skipNotes.Add($"Chờ phiên Captcha cổng {portal}");
                            await repo.AddSyncHistoryAsync(new SyncHistoryEntity
                            {
                                CompanyTaxCode = taxCode,
                                Type = "TDT",
                                DocumentTye = "AUTO_SCHEDULE",
                                DateFrom = tc.DateFrom,
                                DateTo = tc.DateTo,
                                TotalDocument = 0,
                                SyncedDocument = 0,
                                Status = "SKIPPED",
                                Description = $"[Lịch tự động] Tạm bỏ qua Tờ khai/GNT: Cổng {portal} chưa mở phiên Captcha (tự lấy bù khi đăng nhập)."
                            });
                        }
                        continue;
                    }

                    ReportProgress(true, $"[{taxCode}] Đang đồng bộ {FdiSyncStreamConstants.DisplayName(tc.Stream)} ({tc.DateFrom:dd/MM} → {tc.DateTo:dd/MM/yyyy})...");
                    bool err = false;
                    int fetched = 0;
                    List<string> warns;

                    if (tc.Stream == FdiSyncStreamConstants.ToKhaiDichVuCong)
                    {
                        var (items, w, e) = await _dvcClient.FetchDeclarationsAsync(session, taxUser, accType, tc.DateFrom, tc.DateTo, taxStorageDir, null, null, jobCt);
                        warns = w; err = e; fetched = items.Count;
                        if (items.Count > 0) await taxRepo.UpsertToKhaiAsync(taxUser, items);
                    }
                    else if (tc.Stream == FdiSyncStreamConstants.ToKhaiThueDienTu)
                    {
                        var (items, w, e) = accType == "CN"
                            ? await _tdtClient.FetchPersonalDeclarationsAsync(session, taxUser, tc.DateFrom, tc.DateTo, taxStorageDir, null, null, jobCt)
                            : await _tdtClient.FetchEnterpriseDeclarationsAsync(session, taxUser, tc.DateFrom, tc.DateTo, taxStorageDir, null, null, jobCt);
                        warns = w; err = e; fetched = items.Count;
                        if (items.Count > 0) await taxRepo.UpsertToKhaiAsync(taxUser, items);
                    }
                    else
                    {
                        var (items, w, e) = await _tdtClient.FetchPaymentVouchersAsync(session, taxUser, tc.DateFrom, tc.DateTo, taxStorageDir, null, null, jobCt);
                        warns = w; err = e; fetched = items.Count;
                        if (items.Count > 0) await taxRepo.UpsertGiayNopTienAsync(taxUser, items);
                    }

                    totalFetched += fetched;
                    await schedRepo.UpsertCoverageAsync(new SyncCoverageEntry
                    {
                        CompanyTaxCode = taxCode,
                        Stream = tc.Stream,
                        DateFrom = tc.DateFrom,
                        DateTo = tc.DateTo,
                        SyncDepth = FdiSyncDepthConstants.Full,
                        Status = !err ? "COMPLETED" : (fetched > 0 ? "PARTIAL" : "FAILED"),
                        FetchedCount = fetched,
                        ErrorMessage = err ? string.Join(" | ", warns.Take(2)) : null
                    });

                    if (!err) completedSlices++;
                    else errors.AddRange(warns.Take(2));
                }
            }

            // 3. Phân loại lỗi Retry Backoff vs NEED_REAUTH
            DateTime nowUtc = DateTime.UtcNow;
            schedule.LastRunAt = nowUtc;

            bool stillHasQueue = HasOtherActiveOrQueuedWork(taxCode);
            if (errors.Count == 0)
            {
                if (completedSlices == 0 && skipNotes.Count > 0)
                {
                    schedule.ConnectionState = anyAuthError ? "NEED_REAUTH" : "SKIPPED_NO_ACCOUNT";
                    schedule.LastRunStatus = anyAuthError ? "NEED_REAUTH" : "SKIPPED";
                    schedule.LastError = string.Join(" · ", skipNotes.Distinct());
                    schedule.RetryCount = 0;
                    schedule.NextRetryAt = null;
                    schedule.NextScheduledAt = FdiSyncPlanner.ComputeNextScheduledAtUtc(schedule, nowUtc);
                    ReportProgress(stillHasQueue, $"[{taxCode}] {schedule.LastError} (đã ghi log).");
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
                    string skipSuffix = skipNotes.Count > 0 ? $" ({string.Join(", ", skipNotes.Distinct())})" : "";
                    ReportProgress(stillHasQueue, $"[{taxCode}] Đồng bộ lịch hoàn tất ({totalFetched:N0} chứng từ){skipSuffix}.");
                }
            }
            else
            {
                string errSummary = string.Join(" | ", errors.Distinct().Take(3));
                var decision = FdiSyncPlanner.ClassifyErrorAndComputeRetry(
                    anyAuthError ? "HTTP 401 " + errSummary : errSummary,
                    schedule.RetryCount,
                    nowUtc);

                if (decision.Category == "NEED_REAUTH")
                {
                    schedule.ConnectionState = "NEED_REAUTH";
                    schedule.LastRunStatus = completedSlices > 0 ? "PARTIAL" : "NEED_REAUTH";
                    schedule.RetryCount = 0;
                    schedule.NextRetryAt = null;
                    schedule.LastError = $"{errSummary} — {decision.UserMessage}";
                    schedule.NextScheduledAt = FdiSyncPlanner.ComputeNextScheduledAtUtc(schedule, nowUtc);
                }
                else
                {
                    schedule.ConnectionState = "READY";
                    schedule.LastRunStatus = completedSlices > 0 ? "PARTIAL" : "FAILED";
                    schedule.RetryCount = decision.NextRetryCount;
                    schedule.NextRetryAt = decision.NextRetryAtUtc;
                    schedule.LastError = $"{errSummary} — {decision.UserMessage}";
                    if (!decision.ShouldRetry)
                    {
                        schedule.RetryCount = 0;
                        schedule.NextScheduledAt = FdiSyncPlanner.ComputeNextScheduledAtUtc(schedule, nowUtc);
                    }
                }
                ReportProgress(stillHasQueue, $"[{taxCode}] {schedule.LastError}");
            }

            await schedRepo.UpsertScheduleAsync(schedule);
            NotifyDataUpdated(taxCode);
        }

        private static string GetGdtPassword(string taxCode, CompanyAccountEntity? company)
        {
            try
            {
                string stored = CompanyCredentialStore.GetPassword(taxCode);
                if (!string.IsNullOrWhiteSpace(stored)) return stored;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Có thể dùng mật khẩu trong cấu hình công ty nếu kho DPAPI không đọc được.
            }
            return company?.GdtPassword ?? "";
        }

        private async Task<(string? Token, string Error)> AcquireFreshGdtTokenAsync(
            GdtPortalClient gdt, IEInvoiceRepository repo, CompanyAccountEntity? company,
            string taxCode, CancellationToken ct)
        {
            string password = GetGdtPassword(taxCode, company);
            if (string.IsNullOrWhiteSpace(password))
                return (null, "Chưa lưu mật khẩu GDT; hãy đăng nhập một lần ở tab Hóa đơn điện tử để bật tự đăng nhập.");

            string username = string.IsNullOrWhiteSpace(company?.GdtUsername)
                ? taxCode : company.GdtUsername.Trim();
            const int maxCaptchaAttempts = 3;
            for (int attempt = 1; attempt <= maxCaptchaAttempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                ReportProgress(true, $"[{taxCode}] Đang lấy Captcha và đăng nhập GDT ({attempt}/{maxCaptchaAttempts})...");
                try
                {
                    var (ok, key, svg, _) = await gdt.GetCaptchaAsync(ct);
                    if (!ok || string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(svg))
                        continue;

                    byte[] image = await _dispatcher.InvokeAsync(() =>
                    {
                        var canvas = new Canvas();
                        CaptchaSvgRenderer.Render(svg, canvas);
                        return CaptchaRecognitionService.CapturePng(canvas);
                    });
                    ct.ThrowIfCancellationRequested();

                    string answer = await CaptchaRecognitionService.PredictAsync(image);
                    ct.ThrowIfCancellationRequested();
                    if (!CaptchaRecognitionService.IsValidLabel(answer))
                        continue;

                    var (success, freshToken, message) = await gdt.AuthenticateAsync(username, password, key, answer);
                    ct.ThrowIfCancellationRequested();
                    if (success && !string.IsNullOrWhiteSpace(freshToken))
                    {
                        await repo.SaveCompanyTokenAsync(taxCode, freshToken);
                        if (company != null)
                        {
                            company.SavedToken = freshToken;
                            company.TokenUpdatedAt = DateTime.UtcNow;
                        }
                        ReportProgress(true, $"[{taxCode}] Đã đăng nhập GDT bằng Captcha mới; bắt đầu tải hóa đơn...");
                        return (freshToken, "");
                    }

                    bool wrongCaptcha = message.Contains("captcha", StringComparison.OrdinalIgnoreCase) ||
                        message.Contains("mã xác thực", StringComparison.OrdinalIgnoreCase);
                    if (!wrongCaptcha)
                        return (null, "Cổng GDT từ chối đăng nhập; hãy kiểm tra tài khoản hoặc mật khẩu đã lưu.");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    return (null, $"Không tự đăng nhập được GDT: {ex.Message}");
                }
            }

            return (null, "Không nhận diện hoặc xác thực được Captcha GDT sau 3 lần; hãy kiểm tra model Captcha.");
        }

        public GdtPortalClient CreateWpfGdtClient()
        {
            var handler = new HttpClientHandler
            {
                UseCookies = true,
                AutomaticDecompression = DecompressionMethods.All
            };
            return new GdtPortalClient(
                new HttpClient(handler),
                new XmlInvoiceParser(),
                async svg =>
                {
                    byte[] image = await _dispatcher.InvokeAsync(() =>
                    {
                        var canvas = new Canvas();
                        CaptchaSvgRenderer.Render(svg, canvas);
                        return CaptchaRecognitionService.CapturePng(canvas);
                    });
                    return await CaptchaRecognitionService.PredictScoAsync(image);
                },
                new HttpClient(new HttpClientHandler
                {
                    UseCookies = false,
                    AutomaticDecompression = DecompressionMethods.All
                }));
        }

        public static async Task<HashSet<string>> BuildAlreadyCompleteInvoiceKeysAsync(
            IEInvoiceRepository repo,
            string taxCode,
            GdtStreamSelection selection,
            DateTime from,
            DateTime to)
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var types = new List<string>(2);
            if (selection.SoldRegular || selection.SoldSco) types.Add("SOLD");
            if (selection.PurchaseRegular || selection.PurchaseSco) types.Add("PURCHASE");

            foreach (string t in types)
            {
                var (items, _) = await repo.QueryInvoicesAsync(new InvoiceFilter
                {
                    CompanyTaxCode = taxCode,
                    InvoiceType = t,
                    DateFrom = from.Date,
                    DateTo = to.Date,
                    Limit = 5000
                }, includeLines: false);

                foreach (var inv in items)
                {
                    if (!string.IsNullOrWhiteSpace(inv.FolderUrl) &&
                        !string.IsNullOrWhiteSpace(inv.FileName) &&
                        File.Exists(Path.Combine(inv.FolderUrl, inv.FileName)))
                    {
                        keys.Add(GdtPortalClient.InvoiceKey(inv));
                    }
                }
            }
            return keys;
        }

        private static List<StreamCoverageSummaryDto> BuildSummaries(
            SyncScheduleEntity s,
            DateTime anchor,
            DateTime todayLocal,
            IReadOnlyCollection<SyncCoverageEntry> cov)
        {
            return new List<StreamCoverageSummaryDto>
            {
                FdiSyncPlanner.ComputeStreamSummary(FdiSyncStreamConstants.PurchaseRegular, s.PurchaseRegular, anchor, todayLocal, s.OverlapDays, s.SyncDepth, cov),
                FdiSyncPlanner.ComputeStreamSummary(FdiSyncStreamConstants.PurchaseSco, s.PurchaseSco, anchor, todayLocal, s.OverlapDays, s.SyncDepth, cov),
                FdiSyncPlanner.ComputeStreamSummary(FdiSyncStreamConstants.SoldRegular, s.SoldRegular, anchor, todayLocal, s.OverlapDays, s.SyncDepth, cov),
                FdiSyncPlanner.ComputeStreamSummary(FdiSyncStreamConstants.SoldSco, s.SoldSco, anchor, todayLocal, s.OverlapDays, s.SyncDepth, cov),
                FdiSyncPlanner.ComputeStreamSummary(FdiSyncStreamConstants.ToKhaiDichVuCong, s.TaxToKhaiDvc, anchor, todayLocal, s.OverlapDays, FdiSyncDepthConstants.Full, cov),
                FdiSyncPlanner.ComputeStreamSummary(FdiSyncStreamConstants.ToKhaiThueDienTu, s.TaxToKhaiTdt, anchor, todayLocal, s.OverlapDays, FdiSyncDepthConstants.Full, cov),
                FdiSyncPlanner.ComputeStreamSummary(FdiSyncStreamConstants.GiayNopTien, s.TaxGiayNopTien, anchor, todayLocal, s.OverlapDays, FdiSyncDepthConstants.Full, cov)
            };
        }

        private static (string Text, string Bg, string Fg) ResolveScheduleBadge(SyncScheduleEntity s, bool isRunning, bool isQueued)
        {
            if (isRunning) return ("Đang đồng bộ...", "#DBEAFE", "#1D4ED8");
            if (isQueued) return ("Đang chờ hàng đợi...", "#E0F2FE", "#0369A1");
            if (!s.Enabled) return ("Tạm dừng", "#F1F5F9", "#64748B");
            if (s.ConnectionState.Equals("SKIPPED_NO_ACCOUNT", StringComparison.OrdinalIgnoreCase) ||
                s.LastRunStatus.Equals("SKIPPED", StringComparison.OrdinalIgnoreCase))
                return ("Bỏ qua (Chưa có TK)", "#F1F5F9", "#475569");
            if (s.ConnectionState.Equals("NEED_REAUTH", StringComparison.OrdinalIgnoreCase))
                return ("Cần kết nối lại (0 retry)", "#FFEDD5", "#C2410C");
            if (s.RetryCount > 0 && s.NextRetryAt.HasValue)
                return ($"Chờ thử lại ({s.RetryCount}/4)", "#FEF3C7", "#92400E");
            if (s.LastRunStatus == "PARTIAL")
                return ("Đủ một phần (Chờ lấy bù)", "#FEF3C7", "#92400E");
            return ("Đang hoạt động", "#DCFCE7", "#166534");
        }

        private static string FormatTimingSummary(SyncScheduleEntity s)
        {
            string slots = s.TimeSlots is { Count: > 0 } ? string.Join(", ", s.TimeSlots) : "12:00";
            string freq = (s.Frequency ?? "DAILY").Trim().ToUpperInvariant();
            return freq switch
            {
                "ONCE" => $"Một lần · {slots}",
                "MONTHLY" => $"Hàng tháng · {slots}",
                "WEEKLY" => $"Hàng tuần ({FormatDays(s.DaysOfWeek)}) · {slots}",
                _ => $"Hàng ngày · {slots}"
            };
        }

        private static string FormatDays(List<int> days)
        {
            if (days == null || days.Count == 0) return "T2–T6";
            if (days.Count == 7) return "T2–CN";
            if (days.Count == 5 && new[] { 1, 2, 3, 4, 5 }.All(days.Contains)) return "T2–T6";
            string[] names = { "CN", "T2", "T3", "T4", "T5", "T6", "T7" };
            return string.Join(", ", days.Where(d => d is >= 0 and <= 6).Select(d => names[d]));
        }

        private static SolidColorBrush MakeBrush(string hex)
        {
            var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
            brush.Freeze();
            return brush;
        }

        private bool HasOtherActiveOrQueuedWork(string finishingTaxCode) =>
            Volatile.Read(ref _pendingQueueCount) > 0 ||
            _runningCompanies.Keys.Any(k => !k.Equals(finishingTaxCode, StringComparison.OrdinalIgnoreCase));

        private void ReportProgress(bool running, string message)
        {
            _latestProgressMessage = message;
            _dispatcher.BeginInvoke(() => ProgressChanged?.Invoke(running, message));
        }

        private void NotifyDataUpdated(string taxCode) =>
            _dispatcher.BeginInvoke(() => DataUpdated?.Invoke(taxCode));

        private static DateTime GetLocalToday() =>
            TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, FdiSyncPlanner.VietnamTimeZone).Date;

        public void Dispose()
        {
            _lifetimeCts.Cancel();
            _lifetimeCts.Dispose();
        }
    }
}
