using AmisAssistant.Server.Modules.FdiEInvoice;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Server.Tests;

public sealed class FdiSyncScheduleAndPlannerTests
{
    [Fact]
    public void IncrementalPlan_PreservesIndependentStreamWatermarks_WhenYesterdayFailedOrNewStreamEnabled()
    {
        var anchor = new DateTime(2026, 12, 1);
        var today = new DateTime(2026, 12, 5);

        // Giả sử:
        // - PURCHASE_REGULAR đã chạy xong 01/12 -> 04/12 (COMPLETED)
        // - PURCHASE_SCO chạy xong 01/12 -> 03/12, nhưng ngày 04/12 bị lỗi (FAILED)
        // - SOLD_REGULAR hôm nay (05/12) mới được người dùng tích bật lên (chưa có lịch sử coverage)
        var coverage = new[]
        {
            new SyncCoverageEntry
            {
                CompanyTaxCode = "0101234567", Stream = FdiSyncStreamConstants.PurchaseRegular,
                DateFrom = new DateTime(2026, 12, 1), DateTo = new DateTime(2026, 12, 4),
                SyncDepth = FdiSyncDepthConstants.Full, Status = "COMPLETED"
            },
            new SyncCoverageEntry
            {
                CompanyTaxCode = "0101234567", Stream = FdiSyncStreamConstants.PurchaseSco,
                DateFrom = new DateTime(2026, 12, 1), DateTo = new DateTime(2026, 12, 3),
                SyncDepth = FdiSyncDepthConstants.Full, Status = "COMPLETED"
            },
            new SyncCoverageEntry
            {
                CompanyTaxCode = "0101234567", Stream = FdiSyncStreamConstants.PurchaseSco,
                DateFrom = new DateTime(2026, 12, 4), DateTo = new DateTime(2026, 12, 4),
                SyncDepth = FdiSyncDepthConstants.Full, Status = "FAILED", ErrorMessage = "Timeout"
            }
        };

        var sumPurchaseReg = FdiSyncPlanner.ComputeStreamSummary(
            FdiSyncStreamConstants.PurchaseRegular, true, anchor, today, 2, FdiSyncDepthConstants.Full, coverage);
        var sumPurchaseSco = FdiSyncPlanner.ComputeStreamSummary(
            FdiSyncStreamConstants.PurchaseSco, true, anchor, today, 2, FdiSyncDepthConstants.Full, coverage);
        var sumSoldReg = FdiSyncPlanner.ComputeStreamSummary(
            FdiSyncStreamConstants.SoldRegular, true, anchor, today, 2, FdiSyncDepthConstants.Full, coverage);

        Assert.Equal(new DateTime(2026, 12, 4), sumPurchaseReg.ConfirmedWatermark);
        Assert.Equal(1, sumPurchaseReg.MissingDaysCount); // Chỉ thiếu ngày mới 05/12

        Assert.Equal(new DateTime(2026, 12, 3), sumPurchaseSco.ConfirmedWatermark); // Không dời qua ngày 04/12 bị lỗi!
        Assert.Equal(2, sumPurchaseSco.MissingDaysCount); // Thiếu 04/12 + 05/12

        Assert.Null(sumSoldReg.ConfirmedWatermark);
        Assert.Equal(5, sumSoldReg.MissingDaysCount); // Thiếu trọn vẹn 01/12 -> 05/12

        var chunks = FdiSyncPlanner.PlanIncrementalRun(
            new[] { FdiSyncStreamConstants.PurchaseRegular, FdiSyncStreamConstants.PurchaseSco, FdiSyncStreamConstants.SoldRegular },
            anchor, today, overlapDays: 2, chunkDays: 7, FdiSyncDepthConstants.Full, coverage);

        // PURCHASE_REGULAR: 03/12-04/12 chỉ quét STATUS_ONLY (gối đầu), 05/12 kéo FULL
        var prGap = Assert.Single(chunks, c => c.Stream == FdiSyncStreamConstants.PurchaseRegular && c.Reason == "MISSING_GAP");
        Assert.Equal((new DateTime(2026, 12, 5), new DateTime(2026, 12, 5)), (prGap.DateFrom, prGap.DateTo));
        Assert.Equal(FdiSyncDepthConstants.Full, prGap.SyncDepth);

        var prOverlap = Assert.Single(chunks, c => c.Stream == FdiSyncStreamConstants.PurchaseRegular && c.Reason == "OVERLAP_STATUS");
        Assert.Equal((new DateTime(2026, 12, 3), new DateTime(2026, 12, 4)), (prOverlap.DateFrom, prOverlap.DateTo));
        Assert.Equal(FdiSyncDepthConstants.StatusOnly, prOverlap.SyncDepth);

        // PURCHASE_SCO: tự động gộp lấy bù cả ngày lỗi hôm qua 04/12 -> 05/12 ở mức FULL
        var psGap = Assert.Single(chunks, c => c.Stream == FdiSyncStreamConstants.PurchaseSco && c.Reason == "MISSING_GAP");
        Assert.Equal((new DateTime(2026, 12, 4), new DateTime(2026, 12, 5)), (psGap.DateFrom, psGap.DateTo));

        // SOLD_REGULAR: tự động lấy bù từ đầu mốc 01/12 -> 05/12, không bị mất dữ liệu chéo kênh!
        var srGap = Assert.Single(chunks, c => c.Stream == FdiSyncStreamConstants.SoldRegular && c.Reason == "MISSING_GAP");
        Assert.Equal((new DateTime(2026, 12, 1), new DateTime(2026, 12, 5)), (srGap.DateFrom, srGap.DateTo));
    }

    [Fact]
    public void RetryClassifier_UsesExponentialBackoffForTransient_AndZeroRetryForAuthErrors()
    {
        var now = new DateTime(2026, 12, 5, 5, 0, 0, DateTimeKind.Utc);

        // Lỗi tạm thời: 5p -> 15p -> 45p -> 120p -> dừng trong ca
        var r1 = FdiSyncPlanner.ClassifyErrorAndComputeRetry("HTTP 503 Service Unavailable", 0, now);
        Assert.Equal("TRANSIENT", r1.Category);
        Assert.True(r1.ShouldRetry);
        Assert.Equal(now.AddMinutes(5), r1.NextRetryAtUtc);

        var r2 = FdiSyncPlanner.ClassifyErrorAndComputeRetry("Timeout cổng GDT", 1, now);
        Assert.Equal(now.AddMinutes(15), r2.NextRetryAtUtc);

        var r3 = FdiSyncPlanner.ClassifyErrorAndComputeRetry("Cổng TCT từ chối captcha SCO", 2, now);
        Assert.Equal(now.AddMinutes(45), r3.NextRetryAtUtc);

        var r4 = FdiSyncPlanner.ClassifyErrorAndComputeRetry("HTTP 429 Too Many Requests", 3, now);
        Assert.Equal(now.AddMinutes(120), r4.NextRetryAtUtc);

        var r5 = FdiSyncPlanner.ClassifyErrorAndComputeRetry("HTTP 502 Bad Gateway", 4, now);
        Assert.Equal("EXHAUSTED_SLOT", r5.Category);
        Assert.False(r5.ShouldRetry);
        Assert.Null(r5.NextRetryAtUtc);

        // Lỗi xác thực / Captcha đăng nhập: DỪNG NGAY LẬP TỨC (0 retry) để tránh khóa tài khoản Thuế!
        var authErr = FdiSyncPlanner.ClassifyErrorAndComputeRetry("HTTP 401 - Token hết hạn", 0, now);
        Assert.Equal("NEED_REAUTH", authErr.Category);
        Assert.False(authErr.ShouldRetry);
        Assert.Null(authErr.NextRetryAtUtc);
    }

    [Fact]
    public void OnboardingPlan_RunsNewestFirst_AndSkipsAlreadyCompletedChunksAfterInterruption()
    {
        var from = new DateTime(2026, 10, 1);
        var to = new DateTime(2026, 12, 5);

        // Giả sử lần chạy đầu đã xong toàn bộ tháng 12 (01/12 -> 05/12) rồi bị tắt máy
        var existing = new[]
        {
            new SyncCoverageEntry
            {
                CompanyTaxCode = "0101234567", Stream = FdiSyncStreamConstants.PurchaseRegular,
                DateFrom = new DateTime(2026, 12, 1), DateTo = new DateTime(2026, 12, 5),
                SyncDepth = FdiSyncDepthConstants.Full, Status = "COMPLETED"
            }
        };

        var plan = FdiSyncPlanner.PlanOnboardingBackfill(
            new[] { FdiSyncStreamConstants.PurchaseRegular },
            from, to, chunkDays: 15, FdiSyncDepthConstants.Full, existing);

        Assert.NotEmpty(plan);
        // Lát đầu tiên luôn là kỳ mới nhất (tháng 12 - ONBOARDING_FAST) và đã được đánh dấu Skipped = true!
        Assert.Equal(new DateTime(2026, 12, 5), plan[0].DateTo);
        Assert.Equal("ONBOARDING_FAST", plan[0].Reason);
        Assert.True(plan[0].Skipped);

        // Các lát tiếp theo lùi dần về tháng 11 -> tháng 10 và chưa Skipped
        var pending = plan.Where(x => !x.Skipped).ToList();
        Assert.NotEmpty(pending);
        Assert.Equal(new DateTime(2026, 11, 30), pending[0].DateTo);
        Assert.Equal(new DateTime(2026, 10, 1), pending[^1].DateFrom);
    }

    [Fact]
    public async Task ScheduleService_Saves4StreamPresetAndDetectsTaxPeakSeason()
    {
        var path = Path.Combine(Path.GetTempPath(), $"fdi-sched-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FdiEInvoice:LocalJsonPath"] = path
            }).Build();

            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(config);
            services.AddLogging();
            services.AddHttpClient();
            services.AddFdiEInvoiceModule(config);

            using var provider = services.BuildServiceProvider();
            var scheduler = provider.GetRequiredService<FdiSyncSchedulerService>();

            var view = await scheduler.UpsertScheduleAsync("0101234567", new FdiScheduleUpsertRequest
            {
                ScheduleName = "Công ty FDI Alpha",
                Enabled = true,
                TimeSlots = new List<string> { "12:00", "17:30" },
                DaysOfWeek = new List<int> { 1, 2, 3, 4, 5 },
                OverlapDays = 15,
                PurchaseRegular = true,
                PurchaseSco = true,
                SoldRegular = true,
                SoldSco = false
            });

            Assert.Equal(FdiInvoicePresetConstants.Custom, view.InvoicePreset);
            Assert.True(view.PurchaseRegular);
            Assert.True(view.PurchaseSco);
            Assert.True(view.SoldRegular);
            Assert.False(view.SoldSco);
            Assert.Equal(7, view.Streams.Count);

            var toggled = await scheduler.ToggleScheduleAsync(view.Id, false);
            Assert.NotNull(toggled);
            Assert.False(toggled!.Enabled);

            Assert.True(FdiSyncPlanner.IsTaxPeakSeason(new DateTime(2026, 12, 18))); // Cao điểm hạn 20 hàng tháng
            Assert.False(FdiSyncPlanner.IsTaxPeakSeason(new DateTime(2026, 12, 8))); // Ngày thường đầu tháng
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task CompanySyncGate_AllowsDifferentCompaniesInParallel_AndSerializesSameCompany()
    {
        var gate = new FdiCompanySyncGate();
        using var leaseA1 = await gate.AcquireAsync("0111154196", "MANUAL_W1");
        Assert.True(gate.IsBusy("0111154196"));
        Assert.False(gate.IsBusy("0110030367"));

        // Công ty khác MST chạy song song ngay lập tức, không phải chờ nhau
        using var leaseB = gate.TryAcquireImmediate("0110030367", "SCHEDULER_W2");
        Assert.NotNull(leaseB);

        // Cùng MST 0111154196 thì luồng thứ 2 không được chạy đè lên luồng thứ 1
        Assert.Null(gate.TryAcquireImmediate("0111154196", "SCHEDULER_W1"));

        leaseA1.Dispose();
        Assert.False(gate.IsBusy("0111154196"));

        using var leaseA2 = gate.TryAcquireImmediate("0111154196", "SCHEDULER_W1");
        Assert.NotNull(leaseA2);
    }

    [Fact]
    public async Task MultiWorkerScheduler_ProcessesMultipleQueuedCompaniesConcurrently_AndSupportsStopAll()
    {
        var path = Path.Combine(Path.GetTempPath(), $"fdi-multiworker-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FdiEInvoice:LocalJsonPath"] = path,
                ["FdiEInvoice:MaxParallelScheduleWorkers"] = "4"
            }).Build();

            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(config);
            services.AddLogging();
            services.AddHttpClient();
            services.AddFdiEInvoiceModule(config);

            using var provider = services.BuildServiceProvider();
            var scheduler = provider.GetRequiredService<FdiSyncSchedulerService>();

            var summary = scheduler.GetQueueSummary();
            Assert.Equal(4, summary.WorkerCount);

            var s1 = await scheduler.UpsertScheduleAsync("0101234567", new FdiScheduleUpsertRequest { ScheduleName = "Cty 1", Enabled = true });
            var s2 = await scheduler.UpsertScheduleAsync("0108606533", new FdiScheduleUpsertRequest { ScheduleName = "Cty 2", Enabled = true });
            var s3 = await scheduler.UpsertScheduleAsync("0111192804", new FdiScheduleUpsertRequest { ScheduleName = "Cty 3", Enabled = true });

            var runs = await scheduler.BatchRunSchedulesNowAsync(new[] { s1.Id, s2.Id, s3.Id });
            Assert.Equal(3, runs.Count);
            Assert.Equal(3, scheduler.GetQueueSummary().QueuedCount);

            int stopped = await scheduler.StopAllRunsAsync();
            Assert.Equal(3, stopped);
            Assert.Equal(0, scheduler.GetQueueSummary().QueuedCount);
            Assert.Equal("CANCELLED", scheduler.GetLatestRun("0101234567")?.Status);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
