using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using AmisAssistant.Server.Services.Invoicing;
using Xunit;

namespace AmisAssistant.Server.Tests;

public class GdtPortalClientServiceTests
{
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => reply(request, cancellationToken);
    }

    private sealed class ClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static HttpResponseMessage Json(string value) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(value, Encoding.UTF8, "application/json")
    };

    [Fact]
    public async Task FetchInvoicesAsync_LoadsDetailsInParallelAndPreservesInvoiceOrder()
    {
        int active = 0, peak = 0;
        string rows = JsonSerializer.Serialize(new
        {
            datas = Enumerable.Range(1, 4).Select(number => new
            {
                id = $"gdt-{number}", nbmst = "0110030367", khmshdon = 1,
                khhdon = "C26TND", shdon = number.ToString(), tdlap = "2026-11-01T00:00:00"
            })
        });
        using var handler = new Handler(async (request, token) =>
        {
            string url = request.RequestUri!.AbsoluteUri;
            if (url.Contains("/query/invoices/sold?")) return Json(rows);
            if (url.Contains("/detail?"))
            {
                int now = Interlocked.Increment(ref active);
                int previous;
                do { previous = Volatile.Read(ref peak); }
                while (now > previous && Interlocked.CompareExchange(ref peak, now, previous) != previous);
                try
                {
                    await Task.Delay(35, token);
                    return Json("{\"hdhhdvu\":[{\"stt\":1,\"ten\":\"Dịch vụ\"}]}");
                }
                finally { Interlocked.Decrement(ref active); }
            }
            return Json("{\"datas\":[]}");
        });
        var client = new GdtPortalClientService(new ClientFactory(handler), new XmlInvoiceParser());

        var invoices = await client.FetchInvoicesAsync("test-token", "0110030367",
            new DateTime(2026, 11, 1), new DateTime(2026, 11, 1), "OUT",
            includeLineDetails: true, downloadXml: false, saveFolder: null, requireComplete: true);

        Assert.Equal(new[] { "1", "2", "3", "4" }, invoices.Select(i => i.InvoiceNo));
        Assert.All(invoices, i => Assert.Single(i.Items));
        Assert.Equal(2, peak);
    }

    [Fact]
    public async Task FetchInvoicesAsync_StrictModeRejectsFailedListInsteadOfMarkingWindowComplete()
    {
        using var handler = new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        var client = new GdtPortalClientService(new ClientFactory(handler), new XmlInvoiceParser());

        await Assert.ThrowsAsync<HttpRequestException>(() => client.FetchInvoicesAsync("test-token", "0110030367",
            new DateTime(2026, 11, 1), new DateTime(2026, 11, 1), "OUT",
            includeLineDetails: false, downloadXml: false, saveFolder: null, requireComplete: true));
    }
}
