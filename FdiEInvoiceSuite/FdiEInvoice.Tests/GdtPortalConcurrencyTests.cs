using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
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
        Assert.Equal(4, count); // 2 endpoints x 2 date chunks
        Assert.Equal(2, peak);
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
        Assert.Equal(2, peakDetails);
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
