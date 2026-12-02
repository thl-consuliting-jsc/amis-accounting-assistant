using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Xunit;

namespace FdiEInvoice.Tests;

public class GdtPortalConcurrencyTests
{
    private sealed class AsyncHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => reply(request, cancellationToken);
    }

    private static HttpResponseMessage Json(string content) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(content, Encoding.UTF8, "application/json")
    };

    private static void RecordPeak(ref int peak, int active)
    {
        int observed;
        do
        {
            observed = Volatile.Read(ref peak);
            if (active <= observed) return;
        } while (Interlocked.CompareExchange(ref peak, active, observed) != observed);
    }

    [Fact]
    public async Task FetchInvoicesAsync_OverlapsIndependentQueriesButCapsTheirConcurrency()
    {
        int active = 0, peak = 0, count = 0;
        using var http = new HttpClient(new AsyncHandler(async (request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/captcha", StringComparison.Ordinal))
                return Json("{\"key\":\"test-key\",\"content\":\"<svg/>\"}");
            Interlocked.Increment(ref count);
            int now = Interlocked.Increment(ref active);
            RecordPeak(ref peak, now);
            try
            {
                await Task.Delay(50, ct);
                return Json("{\"datas\":[]}");
            }
            finally { Interlocked.Decrement(ref active); }
        }));

        var client = new GdtPortalClient(http, new XmlInvoiceParser(), _ => Task.FromResult("AB12"));
        var (invoices, _) = await client.FetchInvoicesAsync("test-token", "0110030367",
            new DateTime(2026, 10, 1), new DateTime(2026, 11, 14), "SOLD",
            includeLineDetails: false, downloadXml: false, storageDir: null);

        Assert.Empty(invoices);
        Assert.Equal(6, count); // 2 endpoints x 3 calendar-month chunks
        Assert.InRange(peak, 2, 4);
    }

    [Fact]
    public async Task FetchInvoicesAsync_KeepsEverySearchWithinOneCalendarMonth()
    {
        var ranges = new System.Collections.Concurrent.ConcurrentBag<(DateTime From, DateTime To)>();
        using var http = new HttpClient(new AsyncHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/captcha", StringComparison.Ordinal))
                return Task.FromResult(Json("{\"key\":\"test\",\"content\":\"<svg/>\"}"));
            string search = System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query)["search"]!;
            string fromText = search.Split("tdlap=ge=")[1][..10];
            string toText = search.Split("tdlap=le=")[1][..10];
            ranges.Add((DateTime.ParseExact(fromText, "dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture),
                DateTime.ParseExact(toText, "dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture)));
            return Task.FromResult(Json("{\"datas\":[]}"));
        }));

        var client = new GdtPortalClient(http, new XmlInvoiceParser(), _ => Task.FromResult("AB12"));
        await client.FetchInvoicesAsync("test-token", "0110030367",
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), "SOLD",
            includeLineDetails: false, downloadXml: false, storageDir: null);

        Assert.Equal(38, ranges.Count); // 19 chunks x 2 endpoints
        Assert.All(ranges, range =>
        {
            Assert.Equal(range.From.Year, range.To.Year);
            Assert.Equal(range.From.Month, range.To.Month);
            Assert.InRange((range.To - range.From).Days, 0, 29);
        });
        Assert.Equal(new DateTime(2026, 1, 1), ranges.Min(x => x.From));
        Assert.Equal(new DateTime(2026, 12, 31), ranges.Max(x => x.To));
    }

    [Fact]
    public async Task FetchInvoicesAsync_RetriesRateLimitedListWithSameDateRange()
    {
        int regularCalls = 0;
        using var http = new HttpClient(new AsyncHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/captcha", StringComparison.Ordinal))
                return Task.FromResult(Json("{\"key\":\"test\",\"content\":\"<svg/>\"}"));
            if (request.RequestUri.AbsolutePath.EndsWith("/query/invoices/sold", StringComparison.Ordinal))
            {
                int call = Interlocked.Increment(ref regularCalls);
                if (call == 1)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                    {
                        Content = new StringContent("rate limited")
                    });
            }
            return Task.FromResult(Json("{\"datas\":[]}"));
        }));
        var client = new GdtPortalClient(http, new XmlInvoiceParser(), _ => Task.FromResult("AB12"));
        var (_, warnings) = await client.FetchInvoicesAsync("test-token", "0110030367",
            new DateTime(2026, 11, 1), new DateTime(2026, 11, 1), "SOLD",
            includeLineDetails: false, downloadXml: false, storageDir: null);

        Assert.Equal(2, regularCalls);
        Assert.DoesNotContain(warnings, x => x.Contains("429"));
    }

    [Fact]
    public async Task FetchInvoicesAsync_ReportsMissingLineDetails()
    {
        using var http = new HttpClient(new AsyncHandler((request, _) =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/captcha", StringComparison.Ordinal))
                return Task.FromResult(Json("{\"key\":\"test\",\"content\":\"<svg/>\"}"));
            if (path.EndsWith("/query/invoices/sold", StringComparison.Ordinal))
                return Task.FromResult(Json("{\"datas\":[{\"shdon\":7,\"khmshdon\":1,\"khhdon\":\"C26TND\",\"nbmst\":\"0110030367\",\"tdlap\":\"2026-11-01\"}]}"));
            if (path.EndsWith("/query/invoices/detail", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            return Task.FromResult(Json("{\"datas\":[]}"));
        }));

        var client = new GdtPortalClient(http, new XmlInvoiceParser(), _ => Task.FromResult("AB12"));
        var issues = new ConcurrentBag<GdtInvoiceSyncIssue>();
        var (invoices, warnings) = await client.FetchInvoicesAsync("test-token", "0110030367",
            new DateTime(2026, 11, 1), new DateTime(2026, 11, 1), "SOLD",
            includeLineDetails: true, downloadXml: false, storageDir: null, issues: issues);

        Assert.Single(invoices);
        Assert.Contains(warnings, x => x.Contains("Không tải được chi tiết dòng hàng của 1/1"));
        var issue = Assert.Single(issues);
        Assert.Equal("Chi tiết dòng hàng", issue.Operation);
        Assert.Equal(7, issue.InvoiceNumber);
        Assert.Contains("query/invoices/detail: HTTP 500", issue.Reason);
        Assert.Contains("xem các dòng hàng/dịch vụ", issue.ManualTestGuide);
    }

    [Fact]
    public async Task FetchInvoicesAsync_EnrichesInvoicesInParallelAndKeepsListOrder()
    {
        int activeDetails = 0, peakDetails = 0;
        string rows = JsonSerializer.Serialize(new
        {
            datas = Enumerable.Range(1, 6).Select(n => new
            {
                id = $"invoice-{n}", nbmst = "0110030367", khmshdon = 1,
                khhdon = "C26TND", shdon = n, tdlap = "2026-11-01T00:00:00"
            })
        });
        using var http = new HttpClient(new AsyncHandler(async (request, ct) =>
        {
            string url = request.RequestUri!.AbsoluteUri;
            if (url.Contains("/query/invoices/sold?")) return Json(rows);
            if (url.Contains("/detail?"))
            {
                int now = Interlocked.Increment(ref activeDetails);
                RecordPeak(ref peakDetails, now);
                try
                {
                    await Task.Delay(40, ct);
                    return Json("{\"hdhhdvu\":[{\"stt\":1,\"ten\":\"Dịch vụ\"}]}");
                }
                finally { Interlocked.Decrement(ref activeDetails); }
            }
            return Json("{\"datas\":[]}");
        }));

        var client = new GdtPortalClient(http, new XmlInvoiceParser());
        var (invoices, _) = await client.FetchInvoicesAsync("test-token", "0110030367",
            new DateTime(2026, 11, 1), new DateTime(2026, 11, 1), "SOLD",
            includeLineDetails: true, downloadXml: false, storageDir: null);

        Assert.Equal(Enumerable.Range(1, 6), invoices.Select(i => i.Shdon));
        Assert.All(invoices, i => Assert.Single(i.Lines));
        Assert.InRange(peakDetails, 2, 6);
    }

    [Fact]
    public async Task FetchInvoicesAsync_LoadsDetailsWhileXmlDownloadsAreStillWaiting()
    {
        var releaseXml = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var detailsFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int xmlActive = 0, xmlPeak = 0, detailCount = 0;
        string rows = JsonSerializer.Serialize(new
        {
            datas = Enumerable.Range(1, 4).Select(n => new
            {
                nbmst = "0110030367", khmshdon = 1, khhdon = "C26TND",
                shdon = n, tdlap = "2026-11-01T00:00:00"
            })
        });
        using var http = new HttpClient(new AsyncHandler(async (request, ct) =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/query/invoices/sold", StringComparison.Ordinal)) return Json(rows);
            if (path.EndsWith("/invoices/detail", StringComparison.Ordinal))
            {
                if (Interlocked.Increment(ref detailCount) == 4) detailsFinished.TrySetResult();
                return Json("{\"hdhhdvu\":[{\"stt\":1,\"ten\":\"Dịch vụ\"}]}");
            }
            if (path.EndsWith("/invoices/export-xml", StringComparison.Ordinal))
            {
                int active = Interlocked.Increment(ref xmlActive);
                RecordPeak(ref xmlPeak, active);
                try
                {
                    await releaseXml.Task.WaitAsync(ct);
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                }
                finally { Interlocked.Decrement(ref xmlActive); }
            }
            return Json("{\"datas\":[]}");
        }));

        var client = new GdtPortalClient(http, new XmlInvoiceParser());
        var fetch = client.FetchInvoicesAsync("test-token", "0110030367",
            new DateTime(2026, 11, 1), new DateTime(2026, 11, 1), "SOLD",
            includeLineDetails: true, downloadXml: true, storageDir: System.IO.Path.GetTempPath());
        try
        {
            await detailsFinished.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(fetch.IsCompleted);
        }
        finally { releaseXml.TrySetResult(); }

        var (invoices, warnings) = await fetch;
        Assert.Equal(4, invoices.Count);
        Assert.All(invoices, invoice => Assert.Single(invoice.Lines));
        Assert.InRange(xmlPeak, 2, 4);
        Assert.DoesNotContain(warnings, warning => warning.Contains("Không tải được chi tiết dòng hàng"));
    }

    [Fact]
    public async Task FetchInvoicesAsync_RunsTenXmlAndTenDetailRequestsIndependentlyWithOneToken()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var twentyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int activeXml = 0, peakXml = 0, activeDetails = 0, peakDetails = 0;
        int activeTotal = 0, peakTotal = 0, missingAuthorization = 0;
        string rows = JsonSerializer.Serialize(new
        {
            datas = Enumerable.Range(1, 12).Select(n => new
            {
                nbmst = "0110030367", khmshdon = 1, khhdon = "C26TND",
                shdon = n, tdlap = "2026-11-01T00:00:00"
            })
        });
        using var http = new HttpClient(new AsyncHandler(async (request, ct) =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/query/invoices/sold", StringComparison.Ordinal)) return Json(rows);
            if (!path.EndsWith("/invoices/detail", StringComparison.Ordinal) &&
                !path.EndsWith("/invoices/export-xml", StringComparison.Ordinal))
                return Json("{\"datas\":[]}");

            if (request.Headers.Authorization?.Parameter != "test-token")
                Interlocked.Increment(ref missingAuthorization);
            bool isXml = path.EndsWith("/invoices/export-xml", StringComparison.Ordinal);
            if (isXml) RecordPeak(ref peakXml, Interlocked.Increment(ref activeXml));
            else RecordPeak(ref peakDetails, Interlocked.Increment(ref activeDetails));
            int total = Interlocked.Increment(ref activeTotal);
            RecordPeak(ref peakTotal, total);
            if (total == 20) twentyStarted.TrySetResult();
            try
            {
                await release.Task.WaitAsync(ct);
                return isXml
                    ? new HttpResponseMessage(HttpStatusCode.NotFound)
                    : Json("{\"hdhhdvu\":[{\"stt\":1,\"ten\":\"Dịch vụ\"}]}");
            }
            finally
            {
                Interlocked.Decrement(ref activeTotal);
                if (isXml) Interlocked.Decrement(ref activeXml);
                else Interlocked.Decrement(ref activeDetails);
            }
        }));

        var client = new GdtPortalClient(http, new XmlInvoiceParser());
        var fetch = client.FetchInvoicesAsync("test-token", "0110030367",
            new DateTime(2026, 11, 1), new DateTime(2026, 11, 1), "SOLD",
            includeLineDetails: true, downloadXml: true, storageDir: System.IO.Path.GetTempPath());
        try
        {
            await twentyStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(10, peakXml);
            Assert.Equal(10, peakDetails);
            Assert.Equal(20, peakTotal);
        }
        finally { release.TrySetResult(); }

        var (invoices, _) = await fetch;
        Assert.Equal(12, invoices.Count);
        Assert.All(invoices, invoice => Assert.Single(invoice.Lines));
        Assert.Equal(0, missingAuthorization);
        Assert.Equal(20, peakTotal);
    }

    [Fact]
    public async Task FetchInvoicesAsync_StartsEnrichmentBeforeLaterListRangesFinish()
    {
        var releaseLaterList = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var xmlStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var detailStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int regularLists = 0;
        using var http = new HttpClient(new AsyncHandler(async (request, ct) =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/query/invoices/sold", StringComparison.Ordinal))
            {
                if (Interlocked.Increment(ref regularLists) == 1)
                    return Json("{\"datas\":[{\"shdon\":7,\"khmshdon\":1,\"khhdon\":\"C26TND\",\"nbmst\":\"0110030367\",\"tdlap\":\"2026-11-01\"}]}");
                await releaseLaterList.Task.WaitAsync(ct);
                return Json("{\"datas\":[]}");
            }
            if (path.EndsWith("/invoices/export-xml", StringComparison.Ordinal))
            {
                xmlStarted.TrySetResult();
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
            if (path.EndsWith("/invoices/detail", StringComparison.Ordinal))
            {
                detailStarted.TrySetResult();
                return Json("{\"hdhhdvu\":[{\"stt\":1,\"ten\":\"Dịch vụ\"}]}");
            }
            return Json("{\"datas\":[]}");
        }));

        var client = new GdtPortalClient(http, new XmlInvoiceParser());
        var fetch = client.FetchInvoicesAsync("test-token", "0110030367",
            new DateTime(2026, 11, 1), new DateTime(2026, 12, 1), "SOLD",
            includeLineDetails: true, downloadXml: true, storageDir: System.IO.Path.GetTempPath());
        try
        {
            await Task.WhenAll(xmlStarted.Task, detailStarted.Task).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(fetch.IsCompleted);
        }
        finally { releaseLaterList.TrySetResult(); }

        var (invoices, _) = await fetch;
        Assert.Equal(2, regularLists);
        Assert.Single(invoices);
        Assert.Single(invoices[0].Lines);
    }

    [Fact]
    public async Task FetchInvoicesAsync_StartsEnrichmentBeforeNextListPageFinishes()
    {
        var releaseNextPage = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var xmlStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var detailStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new AsyncHandler(async (request, ct) =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/query/invoices/sold", StringComparison.Ordinal))
            {
                if (request.RequestUri.Query.Contains("state=", StringComparison.Ordinal))
                {
                    await releaseNextPage.Task.WaitAsync(ct);
                    return Json("{\"datas\":[]}");
                }
                return Json("{\"state\":\"next\",\"datas\":[{\"shdon\":7,\"khmshdon\":1,\"khhdon\":\"C26TND\",\"nbmst\":\"0110030367\",\"tdlap\":\"2026-11-01\"}]}");
            }
            if (path.EndsWith("/invoices/export-xml", StringComparison.Ordinal))
            {
                xmlStarted.TrySetResult();
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
            if (path.EndsWith("/invoices/detail", StringComparison.Ordinal))
            {
                detailStarted.TrySetResult();
                return Json("{\"hdhhdvu\":[{\"stt\":1,\"ten\":\"Dịch vụ\"}]}");
            }
            return Json("{\"datas\":[]}");
        }));

        var client = new GdtPortalClient(http, new XmlInvoiceParser());
        var fetch = client.FetchInvoicesAsync("test-token", "0110030367",
            new DateTime(2026, 11, 1), new DateTime(2026, 11, 1), "SOLD",
            includeLineDetails: true, downloadXml: true, storageDir: System.IO.Path.GetTempPath());
        try
        {
            await Task.WhenAll(xmlStarted.Task, detailStarted.Task).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(fetch.IsCompleted);
        }
        finally { releaseNextPage.TrySetResult(); }

        var (invoices, _) = await fetch;
        Assert.Single(invoices);
        Assert.Single(invoices[0].Lines);
    }

    [Fact]
    public async Task FetchInvoicesAsync_LooksUpRelatedInvoicesInParallel()
    {
        int active = 0, peak = 0, calls = 0;
        string rows = JsonSerializer.Serialize(new
        {
            datas = Enumerable.Range(1, 6).Select(n => new
            {
                nbmst = "0110030367", khmshdon = 1, khhdon = "C26TND",
                shdon = n, tdlap = "2026-11-01", tthai = 4
            })
        });
        using var http = new HttpClient(new AsyncHandler(async (request, ct) =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/query/invoices/sold", StringComparison.Ordinal)) return Json(rows);
            if (path.EndsWith("/invoices/relative", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref calls);
                RecordPeak(ref peak, Interlocked.Increment(ref active));
                try
                {
                    await Task.Delay(50, ct);
                    return Json("[]");
                }
                finally { Interlocked.Decrement(ref active); }
            }
            return Json("{\"datas\":[]}");
        }));

        var client = new GdtPortalClient(http, new XmlInvoiceParser());
        var (invoices, _) = await client.FetchInvoicesAsync("test-token", "0110030367",
            new DateTime(2026, 11, 1), new DateTime(2026, 11, 1), "SOLD",
            includeLineDetails: false, downloadXml: false, storageDir: null);

        Assert.Equal(6, invoices.Count);
        Assert.Equal(6, calls);
        Assert.InRange(peak, 2, 4);
    }

    [Fact]
    public async Task FetchInvoicesAsync_TriesAlternateDetailEndpointWhenFirstSourceFails()
    {
        int regularDetails = 0, scoDetails = 0;
        using var http = new HttpClient(new AsyncHandler((request, _) =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/query/invoices/sold", StringComparison.Ordinal))
                return Task.FromResult(Json("{\"datas\":[{\"shdon\":7,\"khmshdon\":1,\"khhdon\":\"C26TND\",\"nbmst\":\"0110030367\",\"tdlap\":\"2026-11-01\"}]}"));
            if (path.EndsWith("/query/invoices/detail", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref regularDetails);
                return Task.FromResult(Json("{\"datas\":[]}"));
            }
            if (path.EndsWith("/sco-query/invoices/detail", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref scoDetails);
                return Task.FromResult(Json("{\"hdhhdvu\":[{\"stt\":1,\"ten\":\"Dịch vụ\"}]}"));
            }
            return Task.FromResult(Json("{\"datas\":[]}"));
        }));

        var client = new GdtPortalClient(http, new XmlInvoiceParser());
        var (invoices, warnings) = await client.FetchInvoicesAsync("test-token", "0110030367",
            new DateTime(2026, 11, 1), new DateTime(2026, 11, 1), "SOLD",
            includeLineDetails: true, downloadXml: false, storageDir: null);

        Assert.Single(invoices);
        Assert.Single(invoices[0].Lines);
        Assert.Equal(1, regularDetails);
        Assert.Equal(1, scoDetails);
        Assert.DoesNotContain(warnings, x => x.Contains("Không tải được chi tiết dòng hàng"));
    }

    [Fact]
    public async Task FetchInvoicesAsync_SerializesScoChallengesWhileRegularQueriesContinue()
    {
        int activeSco = 0, peakSco = 0, regularDuringSco = 0;
        using var http = new HttpClient(new AsyncHandler(async (request, ct) =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/captcha", StringComparison.Ordinal))
                return Json("{\"key\":\"test-key\",\"content\":\"<svg/>\"}");
            if (path.Contains("/sco-query/invoices/", StringComparison.Ordinal))
            {
                int now = Interlocked.Increment(ref activeSco);
                RecordPeak(ref peakSco, now);
                try
                {
                    await Task.Delay(100, ct);
                    return Json("{\"datas\":[]}");
                }
                finally { Interlocked.Decrement(ref activeSco); }
            }
            if (Volatile.Read(ref activeSco) > 0)
                Interlocked.Increment(ref regularDuringSco);
            await Task.Delay(5, ct);
            return Json("{\"datas\":[]}");
        }));

        var client = new GdtPortalClient(http, new XmlInvoiceParser(), _ => Task.FromResult("AB12"));
        await client.FetchInvoicesAsync("test-token", "0110030367",
            new DateTime(2026, 10, 1), new DateTime(2026, 10, 1), "ALL",
            includeLineDetails: false, downloadXml: false, storageDir: null);

        Assert.Equal(1, peakSco);
        Assert.True(regularDuringSco > 0);
    }
}
