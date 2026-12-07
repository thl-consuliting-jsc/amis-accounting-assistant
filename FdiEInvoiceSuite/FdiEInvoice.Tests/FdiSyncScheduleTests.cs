using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Xunit;

namespace FdiEInvoice.Tests
{
    public sealed class FdiSyncScheduleTests
    {
        [Fact]
        public async Task LocalScheduleRepository_PersistsSchedulesAndIndependentStreamCoverage()
        {
            string path = Path.Combine(Path.GetTempPath(), $"wpf-sched-test-{Guid.NewGuid():N}.json");
            try
            {
                var repo = new LocalJsonFdiRepository(path);
                var saved = await repo.UpsertScheduleAsync(new SyncScheduleEntity
                {
                    CompanyTaxCode = "0101234567",
                    ScheduleName = "Công ty TNHH Alpha",
                    Enabled = true,
                    PurchaseRegular = true,
                    PurchaseSco = true,
                    SoldRegular = true,
                    SoldSco = false,
                    OverlapDays = 15
                });

                Assert.NotEmpty(saved.Id);
                Assert.Single(await repo.GetSchedulesAsync("0101234567"));

                await repo.UpsertCoverageBatchAsync(new[]
                {
                    new SyncCoverageEntry
                    {
                        CompanyTaxCode = "0101234567",
                        Stream = FdiSyncStreamConstants.PurchaseRegular,
                        DateFrom = new DateTime(2026, 12, 1),
                        DateTo = new DateTime(2026, 12, 4),
                        SyncDepth = FdiSyncDepthConstants.Full,
                        Status = "COMPLETED",
                        FetchedCount = 18
                    },
                    new SyncCoverageEntry
                    {
                        CompanyTaxCode = "0101234567",
                        Stream = FdiSyncStreamConstants.PurchaseSco,
                        DateFrom = new DateTime(2026, 12, 1),
                        DateTo = new DateTime(2026, 12, 4),
                        SyncDepth = FdiSyncDepthConstants.Full,
                        Status = "FAILED",
                        ErrorMessage = "SCO Captcha rejected"
                    }
                });

                var cov = await repo.GetCoverageAsync("0101234567");
                var prSummary = FdiSyncPlanner.ComputeStreamSummary(
                    FdiSyncStreamConstants.PurchaseRegular, true, new DateTime(2026, 12, 1), new DateTime(2026, 12, 5), 2, FdiSyncDepthConstants.Full, cov);
                var psSummary = FdiSyncPlanner.ComputeStreamSummary(
                    FdiSyncStreamConstants.PurchaseSco, true, new DateTime(2026, 12, 1), new DateTime(2026, 12, 5), 2, FdiSyncDepthConstants.Full, cov);

                Assert.Equal(new DateTime(2026, 12, 4), prSummary.ConfirmedWatermark);
                Assert.Null(psSummary.ConfirmedWatermark);
                Assert.Equal(5, psSummary.MissingDaysCount);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }

        [Fact]
        public void Planner_OnboardingRunsNewestFirst_AndAuthErrorsDoNotRetry()
        {
            var plan = FdiSyncPlanner.PlanOnboardingBackfill(
                new[] { FdiSyncStreamConstants.PurchaseRegular, FdiSyncStreamConstants.SoldRegular },
                new DateTime(2026, 1, 1),
                new DateTime(2026, 12, 5),
                chunkDays: 7,
                FdiSyncDepthConstants.Full,
                Array.Empty<SyncCoverageEntry>());

            Assert.Equal(new DateTime(2026, 12, 5), plan.First().DateTo);
            Assert.Equal("ONBOARDING_FAST", plan.First().Reason);
            Assert.Equal(new DateTime(2026, 1, 1), plan.Last().DateFrom);

            var authDecision = FdiSyncPlanner.ClassifyErrorAndComputeRetry("HTTP 401 Unauthorized", 0, DateTime.UtcNow);
            Assert.Equal("NEED_REAUTH", authDecision.Category);
            Assert.False(authDecision.ShouldRetry);

            var netDecision = FdiSyncPlanner.ClassifyErrorAndComputeRetry("HTTP 503", 0, DateTime.UtcNow);
            Assert.Equal("TRANSIENT", netDecision.Category);
            Assert.True(netDecision.ShouldRetry);
        }

        [Fact]
        public async Task LocalRepo_SupportsInvoiceSummaryTotals_AndPagedFlatLines()
        {
            string path = Path.Combine(Path.GetTempPath(), $"fdi_wpf_page_{Guid.NewGuid():N}.json");
            try
            {
                IEInvoiceRepository repo = new LocalJsonFdiRepository(path);
                var sample = new List<FdiInvoiceEntity>();
                for (int i = 1; i <= 45; i++)
                {
                    sample.Add(new FdiInvoiceEntity
                    {
                        InvoiceType = "SOLD",
                        Khmshdon = 1,
                        Khhdon = "C26TMH",
                        Shdon = i,
                        Nbmst = "0100601170",
                        Nmmst = "0109999999",
                        Tdlap = new DateTime(2026, 2, 1).AddDays(i % 20),
                        Tgtcthue = 1_000_000,
                        Tgtthue = 100_000,
                        Tgtttbso = 1_100_000,
                        Lines = new List<HdHhdVuEntity>
                        {
                            new() { Stt = 1, Ten = $"SP {i}-A", Thtien = 600_000, Tthue = 60_000 },
                            new() { Stt = 2, Ten = $"SP {i}-B", Thtien = 400_000, Tthue = 40_000 }
                        }
                    });
                }
                await repo.UpsertInvoicesAsync("0100601170", sample);

                var totals = await repo.QueryInvoiceTotalsAsync(new InvoiceFilter
                {
                    CompanyTaxCode = "0100601170",
                    InvoiceType = "SOLD"
                });
                Assert.Equal(45, totals.TotalCount);
                Assert.Equal(45_000_000, totals.TotalPreTax);
                Assert.Equal(4_500_000, totals.TotalTax);
                Assert.Equal(49_500_000, totals.TotalGrand);

                var (page2, invTotal) = await repo.QueryInvoicesAsync(new InvoiceFilter
                {
                    CompanyTaxCode = "0100601170",
                    InvoiceType = "SOLD",
                    Limit = 20,
                    Offset = 20
                });
                Assert.Equal(45, invTotal);
                Assert.Equal(20, page2.Count);

                var (linePage3, lineTotal) = await repo.QueryFlatLinesPagedAsync(new InvoiceFilter
                {
                    CompanyTaxCode = "0100601170",
                    InvoiceType = "SOLD",
                    Limit = 40,
                    Offset = 80
                });
                Assert.Equal(90, lineTotal);
                Assert.Equal(10, linePage3.Count);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }
    }
}
