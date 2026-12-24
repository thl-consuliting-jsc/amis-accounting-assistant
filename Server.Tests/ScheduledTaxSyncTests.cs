using System.Net;
using AmisAssistant.Server.Modules.FdiEInvoice;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Server.Tests;

public sealed class ScheduledTaxSyncTests
{
    private const string TaxCode = "0101234567";
    private const string User = TaxCode + "-ql";

    private sealed class FakeReader(bool rejectDvc) : GdtCaptchaOcrService
    {
        public override Task<string> RecognizeAsync(byte[] png, CancellationToken cancellationToken, string profile = "tct")
            => Task.FromResult(profile switch
            {
                "dvc" => rejectDvc ? "" : "abc12",
                "thuedientu" => "ABC12",
                _ => throw new InvalidOperationException()
            });
    }

    private sealed class PortalHandler(bool expired) : HttpMessageHandler
    {
        public int Logins { get; private set; }
        public int Searches { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            static HttpResponseMessage Html(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
            string path = request.RequestUri!.AbsolutePath;
            if (expired)
                return path.StartsWith("/tthc/") ? new(HttpStatusCode.Redirect) : Html("session timeout");
            if (path.EndsWith("getCaptcha") || path.EndsWith("ImageServlet"))
                return Html("test image");
            if (request.Method == HttpMethod.Post)
            {
                string form = await request.Content!.ReadAsStringAsync(ct);
                if (form.Contains("tenDN=") || form.Contains("corpUserLoginProc"))
                {
                    if (!form.Contains(User)) return new(HttpStatusCode.BadRequest);
                    Logins++;
                    return path.StartsWith("/tthc/") ? Html("{}") : new(HttpStatusCode.Redirect);
                }
                Searches++;
                return Html("<table><tbody></tbody></table>");
            }
            if (path.EndsWith("ho-so/search")) return Html("<table><tbody></tbody></table>");
            return Html("<input name='dse_processorId' value='P1' />");
        }
    }

    private sealed class TestStore : TaxPortalSessionStore
    {
        public PortalHandler Dvc { get; } = new(false);
        public PortalHandler Tdt { get; } = new(false);
        public override TaxPortalSession Create(string portal, HttpMessageHandler? customHandler = null)
        {
            var session = base.Create(portal, customHandler ?? (portal == TaxPortalKindConstants.DichVuCong ? Dvc : Tdt));
            session.Cookies.Add(new Uri(ThueDienTuPortalClient.DefaultEnterpriseBaseUrl), new Cookie("JSESSIONID", "0000TEST:1"));
            return session;
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task TaxOnlyCatchUp_FillsTwoMissingDaysAndSharesEnterpriseLogin(bool expired, bool rejectDvc)
    {
        string path = Path.Combine(Path.GetTempPath(), $"scheduled-tax-{Guid.NewGuid():N}.json");
        try
        {
            var repo = new LocalJsonFdiRepository(path);
            var config = new ConfigurationBuilder().Build();
            using var sessions = new TestStore();
            if (expired)
            {
                foreach (string portal in new[] { TaxPortalKindConstants.DichVuCong, TaxPortalKindConstants.ThueDienTu })
                {
                    var stale = sessions.Create(portal, new PortalHandler(true));
                    stale.CompanyTaxCode = TaxCode;
                    stale.Username = User;
                    stale.IsAuthenticated = true;
                }
            }
            await repo.UpsertCompanyAsync(new CompanyAccountEntity
            {
                TaxCode = TaxCode, CompanyName = "Test", TdtUsername = User, TdtPassword = "fixture"
            });
            var today = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, FdiSyncPlanner.VietnamTimeZone).Date;
            var schedule = await repo.UpsertScheduleAsync(new SyncScheduleEntity
            {
                CompanyTaxCode = TaxCode, TargetGroup = "TAX", ConnectionState = "NEED_REAUTH",
                AnchorFromDate = today.AddDays(-5), OverlapDays = 0, CatchUpOnStartup = false
            });
            foreach (string stream in schedule.GetEnabledTaxStreams())
                await repo.UpsertCoverageAsync(new SyncCoverageEntry
                {
                    CompanyTaxCode = TaxCode, Stream = stream, DateFrom = today.AddDays(-5),
                    DateTo = today.AddDays(-2), Status = "COMPLETED", SyncDepth = FdiSyncDepthConstants.Full
                });

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddHttpClient();
            services.AddSingleton<IConfiguration>(config);
            services.AddSingleton<IEInvoiceRepository>(repo);
            services.AddSingleton<ISyncScheduleRepository>(repo);
            services.AddSingleton<TaxPortalSessionStore>(sessions);
            services.AddSingleton<GdtCaptchaOcrService>(new FakeReader(rejectDvc));
            services.AddScoped<FdiSuiteService>();
            services.AddScoped(sp => new FdiTaxSuiteService(repo, repo, sessions,
                new DichVuCongPortalClient(retryDelay: TimeSpan.Zero),
                new ThueDienTuPortalClient(throttleDelay: TimeSpan.Zero), config,
                sp.GetRequiredService<FdiSyncSchedulerService>()));
            services.AddSingleton<FdiSyncSchedulerService>();
            using var provider = services.BuildServiceProvider();
            var scheduler = provider.GetRequiredService<FdiSyncSchedulerService>();
            Assert.NotNull(await scheduler.TriggerCatchUpIfMissingAsync(TaxCode));
            await scheduler.StartAsync(default);
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while (scheduler.GetLatestRun(TaxCode)?.Status is "PENDING" or "RUNNING")
                    await Task.Delay(25, timeout.Token);
                var result = await repo.GetScheduleByIdAsync(schedule.Id);
                Assert.NotNull(result);
                Assert.True(result.LastRunStatus == (rejectDvc ? "PARTIAL" : "COMPLETED"), result.LastError);
                Assert.Equal(rejectDvc ? "NEED_REAUTH" : "READY", result.ConnectionState);
                if (rejectDvc) Assert.Contains("Dịch vụ công", result.LastError);
                Assert.Equal(rejectDvc ? 0 : 1, sessions.Dvc.Logins);
                Assert.Equal(1, sessions.Tdt.Logins);
                Assert.Equal(2, sessions.Tdt.Searches);
                var coverage = await repo.GetCoverageAsync(TaxCode);
                foreach (string stream in schedule.GetEnabledTaxStreams())
                {
                    var summary = FdiSyncPlanner.ComputeStreamSummary(stream, true, today.AddDays(-5),
                        today, 0, FdiSyncDepthConstants.Full, coverage);
                    Assert.Equal(rejectDvc && stream == FdiSyncStreamConstants.ToKhaiDichVuCong ? 2 : 0,
                        summary.MissingDaysCount);
                }
            }
            finally { await scheduler.StopAsync(default); }
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task WrongCompanyOrPortalIsIgnoredAndFreshSessionIsNotRetriedIndefinitely()
    {
        using var store = new TestStore();
        var other = store.Create(TaxPortalKindConstants.DichVuCong);
        other.IsAuthenticated = true;
        other.CompanyTaxCode = "0201234567";
        var own = store.Create(TaxPortalKindConstants.ThueDienTu);
        own.CompanyTaxCode = TaxCode;
        own.Username = User;
        own.IsAuthenticated = true;
        int logins = 0;
        var runner = new ScheduledTaxPortal(store, TaxCode, own.Portal, "DN", User, other.SessionId, _ =>
        {
            logins++;
            var fresh = store.Create(own.Portal);
            fresh.CompanyTaxCode = TaxCode;
            fresh.Username = User;
            fresh.IsAuthenticated = true;
            return Task.FromResult(fresh);
        });
        var chunk = new PlannedSyncChunk(FdiSyncStreamConstants.GiayNopTien, DateTime.Today.AddDays(-1),
            DateTime.Today, FdiSyncDepthConstants.Full, "MISSING_GAP");
        var calls = new List<string?>();
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => runner.SyncAsync(chunk, (request, _) =>
        {
            calls.Add(request.SessionId);
            Assert.Equal(chunk.DateFrom, request.From);
            Assert.Equal(chunk.DateTo, request.To);
            throw new TaxPortalExpiredException();
        }, default));
        Assert.Equal(1, logins);
        Assert.Equal(2, calls.Count);
        Assert.Equal(own.SessionId, calls[0]);
        Assert.DoesNotContain(other.SessionId, calls);
        Assert.True(other.IsAuthenticated);
    }
}
