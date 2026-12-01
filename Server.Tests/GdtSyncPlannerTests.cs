using AmisAssistant.Server.Models;
using AmisAssistant.Server.Services.Invoicing;
using Xunit;

namespace AmisAssistant.Server.Tests;

public class GdtSyncPlannerTests
{
    [Fact]
    public void Plan_SkipsCompletedDaysAndSplitsOnlyTheMissingDates()
    {
        var request = new GdtSyncRequest
        {
            InvoiceType = "ALL", DateFrom = new DateTime(2026, 11, 1),
            DateTo = new DateTime(2026, 11, 21), WindowDays = 7
        };
        var coverage = new[]
        {
            new GdtSyncCoverageRange { InvoiceType = "IN", DateFrom = new DateTime(2026, 11, 1), DateTo = new DateTime(2026, 11, 7) },
            new GdtSyncCoverageRange { InvoiceType = "IN", DateFrom = new DateTime(2026, 11, 10), DateTo = new DateTime(2026, 11, 12) }
        };

        var steps = GdtSyncPlanner.Plan(Guid.NewGuid(), request, coverage);
        var incoming = steps.Where(step => step.InvoiceType == "IN").ToArray();
        var outgoing = steps.Where(step => step.InvoiceType == "OUT").ToArray();

        Assert.Equal(5, incoming.Length);
        Assert.Equal(new[] { "SKIPPED", "PENDING", "SKIPPED", "PENDING", "PENDING" }, incoming.Select(step => step.Status));
        Assert.Equal((8, 9), (incoming[1].DateFrom.Day, incoming[1].DateTo.Day));
        Assert.Equal((13, 19), (incoming[3].DateFrom.Day, incoming[3].DateTo.Day));
        Assert.Equal((20, 21), (incoming[4].DateFrom.Day, incoming[4].DateTo.Day));
        Assert.Equal(3, outgoing.Length);
        Assert.All(outgoing, step => Assert.Equal("PENDING", step.Status));
        Assert.All(steps, step => Assert.InRange((step.DateTo - step.DateFrom).Days + 1, 1, 7));
    }

    [Theory]
    [InlineData(5, 5)]
    [InlineData(7, 3)]
    [InlineData(10, 3)]
    public void Plan_ForceRefreshRepeatsAllDatesInRequestedWindowSize(int windowDays, int expectedSteps)
    {
        var request = new GdtSyncRequest
        {
            InvoiceType = "OUT", DateFrom = new DateTime(2026, 11, 1),
            DateTo = new DateTime(2026, 11, 21), WindowDays = windowDays, ForceRefresh = true
        };
        var coverage = new[]
        {
            new GdtSyncCoverageRange { InvoiceType = "OUT", DateFrom = request.DateFrom, DateTo = request.DateTo }
        };

        var steps = GdtSyncPlanner.Plan(Guid.NewGuid(), request, coverage);
        Assert.Equal(expectedSteps, steps.Count);
        Assert.All(steps, step => Assert.Equal("PENDING", step.Status));
        Assert.Equal(request.DateFrom.Date, steps[0].DateFrom);
        Assert.Equal(request.DateTo.Date, steps[^1].DateTo);
    }
}
