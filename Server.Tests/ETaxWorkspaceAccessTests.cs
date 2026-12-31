using AmisAssistant.Server.Controllers.Invoicing;
using AmisAssistant.Server.Modules.FdiEInvoice;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Server.Tests;

public sealed class ETaxWorkspaceAccessTests : IDisposable
{
    private const string A = "0101234567", B = "0108606533";
    private readonly Workspace _workspace = new(Guid.NewGuid(), "Test", "OWNER", new(), new()
    {
        [A] = new() { "EINVOICE:VIEW", "EINVOICE:SYNC", "ETAX:VIEW", "ETAX:SYNC", "GNT:VIEW", "GNT:SYNC" },
        [B] = new() { "DRIVE:MANAGE" }
    });
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"etax-scope-{Guid.NewGuid():N}.json");
    private readonly ServiceProvider _provider;

    public ETaxWorkspaceAccessTests()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["FdiEInvoice:LocalJsonPath"] = _path
        }).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging();
        services.AddHttpClient();
        services.AddFdiEInvoiceModule(config);
        services.RemoveAll<MonthlyInvoiceDrive>(); // Local JSON tests have no Google or SQL credentials.
        _provider = services.BuildServiceProvider();
    }

    public void Dispose()
    {
        _provider.Dispose();
        if (File.Exists(_path)) File.Delete(_path);
    }

    private ControllerContext Context()
    {
        var http = new DefaultHttpContext();
        http.Items[typeof(Workspace)] = _workspace;
        return new ControllerContext { HttpContext = http };
    }

    private bool Allows(string controller, string action, string method, string? code = null)
    {
        var request = Context().HttpContext.Request;
        request.Method = method;
        if (code != null) request.RouteValues["taxCode"] = code;
        return WorkspaceGate.Allows(_workspace, request, new ControllerActionDescriptor
        {
            ControllerName = controller, ActionName = action
        });
    }

    [Fact]
    public void OriginalInvoiceChallengeRequiresSyncOnTheRequestedCompany()
    {
        foreach (var action in new[] { "OriginalPdfCaptcha", "DownloadVerifiedOriginalPdf" })
        {
            Assert.True(Allows("FdiEInvoice", action, "POST", A));
            Assert.False(Allows("FdiEInvoice", action, "POST", B));
            Assert.False(Allows("FdiEInvoice", action, "GET", A));
            _workspace.Companies[A].Remove("EINVOICE:SYNC");
            Assert.False(Allows("FdiEInvoice", action, "POST", A));
            _workspace.Companies[A].Add("EINVOICE:SYNC");
        }
    }

    [Fact]
    public void SyncLeaseFollowsTheSameRightsAsStartingTheSync()
    {
        foreach (var action in new[] { "SyncLeaseHeartbeat", "SyncLeaseRelease" })
        {
            Assert.True(Allows("FdiSyncSchedule", action, "POST", A));
            Assert.False(Allows("FdiSyncSchedule", action, "POST", B));
            Assert.False(Allows("FdiSyncSchedule", action, "GET", A));
        }
        Assert.True(Allows("FdiSyncSchedule", "SyncLeaseStatus", "GET", A));
        Assert.False(Allows("FdiSyncSchedule", "SyncLeaseStatus", "GET", B));
        _workspace.Companies[A].Remove("GNT:SYNC");
        Assert.False(Allows("FdiSyncSchedule", "SyncLeaseHeartbeat", "POST", A));
        Assert.True(Allows("FdiSyncSchedule", "SyncLeaseStatus", "GET", A));
    }

    [Fact]
    public void CombinedDataRequiresAllModulesOnTheSameCompany()
    {
        Assert.True(Allows("FdiSyncSchedule", "CompanySchedules", "GET", A));
        Assert.True(Allows("FdiSyncSchedule", "UpsertSchedule", "PUT", A));
        Assert.False(Allows("FdiSyncSchedule", "CompanySchedules", "GET", B));
        Assert.False(Allows("FdiSyncSchedule", "UpsertSchedule", "PUT", B));
        Assert.True(Allows("FdiEInvoice", "LookupCompany", "GET", A));
        Assert.False(Allows("FdiEInvoice", "LookupCompany", "GET", B));
        Assert.True(Allows("FdiEInvoice", "Overview", "GET"));
        _workspace.Companies[A].Remove("GNT:SYNC");
        Assert.False(Allows("FdiSyncSchedule", "UpsertSchedule", "PUT", A));
        Assert.True(Allows("FdiSyncSchedule", "AllSchedules", "GET"));
        _workspace.Companies[A].Remove("ETAX:VIEW");
        _workspace.Companies[B].Add("ETAX:VIEW");
        Assert.False(Allows("FdiSyncSchedule", "AllSchedules", "GET"));
        Assert.False(Allows("FdiEInvoice", "CompanyMonthlyOverview", "GET", A));
        Assert.False(Allows("FdiEInvoice", "Overview", "GET"));
        Assert.True(Allows("FdiEInvoice", "StartBatchSyncJob", "POST"));
        _workspace.Companies[A].Remove("EINVOICE:SYNC");
        Assert.False(Allows("FdiEInvoice", "StartBatchSyncJob", "POST"));
        Assert.True(Allows("FdiEInvoice", "BatchSyncJob", "GET"));
    }

    [Fact]
    public async Task PortalLoginChecksBodyCompanyBeforeOpeningSession()
    {
        using var scope = _provider.CreateScope();
        var invoices = ActivatorUtilities.CreateInstance<FdiEInvoiceController>(scope.ServiceProvider);
        var tax = ActivatorUtilities.CreateInstance<FdiTaxController>(scope.ServiceProvider);
        invoices.ControllerContext = tax.ControllerContext = Context();
        Assert.Equal(403, Assert.IsType<StatusCodeResult>(await invoices.Login(new() { TaxCode = B })).StatusCode);
        Assert.Equal(403, Assert.IsType<StatusCodeResult>(await tax.Login(new() { TaxCode = B })).StatusCode);
        Assert.Equal(403, Assert.IsType<StatusCodeResult>(await tax.Login(new() { Username = B + "-ql" })).StatusCode);
        _workspace.Companies[A].Remove("GNT:SYNC");
        Assert.Equal(403, Assert.IsType<StatusCodeResult>(await tax.Login(new() { TaxCode = A })).StatusCode);
    }

    [Fact]
    public async Task ScheduleIdsCannotBeMovedOrMutatedOutsideCurrentAssignment()
    {
        var scheduler = _provider.GetRequiredService<FdiSyncSchedulerService>();
        var controller = new FdiSyncScheduleController(scheduler) { ControllerContext = Context() };
        var own = await scheduler.UpsertScheduleAsync(A, new());
        var other = await scheduler.UpsertScheduleAsync(B, new());
        var mixed = new FdiBatchScheduleIdsRequest { ScheduleIds = new() { own.Id, other.Id }, Enabled = false };
        var rows = Assert.IsType<OkObjectResult>(await controller.AllSchedules());
        Assert.Equal(A, Assert.Single(Assert.IsType<List<FdiScheduleViewDto>>(rows.Value)).CompanyTaxCode);
        Assert.IsType<NotFoundResult>(await controller.BatchToggle(mixed));
        Assert.IsType<NotFoundResult>(await controller.BatchDelete(mixed));
        Assert.IsType<NotFoundResult>(await controller.BatchRun(mixed));
        Assert.IsType<NotFoundResult>(await controller.RunNow(other.Id, null));
        Assert.IsType<NotFoundResult>(await controller.DeleteSchedule(other.Id));
        Assert.IsType<BadRequestObjectResult>(await controller.UpsertSchedule(A, new() { Id = other.Id }));
        Assert.Equal(403, Assert.IsType<StatusCodeResult>(
            await controller.BatchUpsert(new() { TaxCodes = new() { A, B } })).StatusCode);
        Assert.All(await scheduler.GetScheduleViewsAsync(), row => Assert.True(row.Enabled));
        Assert.Equal(B, Assert.Single(await scheduler.GetScheduleViewsAsync(B)).CompanyTaxCode);
        Assert.IsType<OkObjectResult>(await controller.ToggleSchedule(own.Id, new() { Enabled = false }));
        _workspace.Companies[A].Remove("GNT:SYNC");
        Assert.IsType<NotFoundResult>(await controller.ToggleSchedule(own.Id, new() { Enabled = true }));
        Assert.False(Assert.Single(await scheduler.GetScheduleViewsAsync(A)).Enabled);
    }

    [Fact]
    public async Task StopAndQueueSummaryOnlyAffectAuthorizedCompanies()
    {
        var scheduler = _provider.GetRequiredService<FdiSyncSchedulerService>();
        var controller = new FdiSyncScheduleController(scheduler) { ControllerContext = Context() };
        var own = await scheduler.UpsertScheduleAsync(A, new());
        var other = await scheduler.UpsertScheduleAsync(B, new());
        await scheduler.BatchRunSchedulesNowAsync(new[] { own.Id, other.Id });
        var summary = Assert.IsType<FdiSchedulerQueueSummary>((await controller.QueueSummary() as OkObjectResult)?.Value);
        Assert.Equal(1, summary.QueuedCount);
        Assert.Equal(A, Assert.Single(summary.QueuedCompanies));
        Assert.Equal(A, Assert.Single(summary.ActiveRuns).CompanyTaxCode);
        Assert.IsType<OkObjectResult>(await controller.StopAllScheduleRuns());
        Assert.Equal("CANCELLED", scheduler.GetLatestRun(A)?.Status);
        Assert.Equal(B, Assert.Single(scheduler.GetQueueSummary().QueuedCompanies));
    }

    [Fact]
    public async Task OverviewAndBatchJobsRecheckEveryCompanyAfterRevocation()
    {
        var scheduler = _provider.GetRequiredService<FdiSyncSchedulerService>();
        await scheduler.UpsertScheduleAsync(A, new());
        await scheduler.UpsertScheduleAsync(B, new());
        using var scope = _provider.CreateScope();
        var controller = ActivatorUtilities.CreateInstance<FdiEInvoiceController>(scope.ServiceProvider);
        controller.ControllerContext = Context();
        var overview = Assert.IsType<OkObjectResult>(await controller.Overview());
        Assert.Equal(A, Assert.Single(Assert.IsType<List<CompanyOverviewRowDto>>(overview.Value)).TaxCode);
        var request = new FdiBatchSyncRequest(new() { A, B }, new() { From = DateTime.Today, To = DateTime.Today });
        Assert.Equal(403, Assert.IsType<StatusCodeResult>(await controller.StartBatchSyncJob(request)).StatusCode);
        _workspace.Companies[B].UnionWith(new[] { "EINVOICE:VIEW", "EINVOICE:SYNC" });
        var accepted = Assert.IsType<AcceptedResult>(await controller.StartBatchSyncJob(request));
        var batch = Assert.IsType<FdiBatchSyncStatus>(accepted.Value);
        Assert.IsType<OkObjectResult>(await controller.BatchSyncJob(batch.Id));
        _workspace.Companies[B].Remove("EINVOICE:SYNC");
        Assert.IsType<NotFoundResult>(await controller.CancelBatchSyncJob(batch.Id));
        _workspace.Companies[B].Remove("EINVOICE:VIEW");
        Assert.IsType<NotFoundResult>(await controller.BatchSyncJob(batch.Id));
    }
}
