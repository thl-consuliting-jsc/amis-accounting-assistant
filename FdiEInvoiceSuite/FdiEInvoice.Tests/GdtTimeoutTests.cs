using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FdiEInvoice.Core.Services;
using Xunit;

namespace FdiEInvoice.Tests;

public class GdtTimeoutTests
{
    [Fact]
    public async Task RegularAndScoListsOverlapWithoutFetchingDuplicateDetails()
    {
        using var handler = new ParallelBranchHandler();
        using var http = new HttpClient(handler);
        var client = new GdtPortalClient(http, new XmlInvoiceParser(), _ => Task.FromResult("AB12"));

        var (invoices, warnings) = await client.FetchInvoicesAsync("test-token", "0111154196",
            new DateTime(2026, 11, 1), new DateTime(2026, 11, 5), "SOLD",
            includeLineDetails: true, downloadXml: false, storageDir: null);

        Assert.Equal(2, invoices.Count);
        Assert.Equal(2, handler.ListRequests);
        Assert.Equal(1, handler.DetailRequests);
        Assert.DoesNotContain(warnings, warning => !warning.StartsWith("OK "));
    }

    [Fact]
    public async Task TimedOutPageKeepsEarlierPagesAndOtherInvoiceTypes()
    {
        using var handler = new StubHandler();
        using var http = new HttpClient(handler);
        var client = new GdtPortalClient(http, new XmlInvoiceParser());

        var (invoices, warnings) = await client.FetchInvoicesAsync("test-token", "0111154196",
            new DateTime(2026, 11, 1), new DateTime(2026, 11, 5), "ALL",
            includeLineDetails: false, downloadXml: false, storageDir: null);

        Assert.Equal(2, handler.TimedOutRequests);
        Assert.Contains(invoices, invoice => invoice.InvoiceType == "SOLD" && invoice.Shdon == 91);
        Assert.Contains(invoices, invoice => invoice.InvoiceType == "PURCHASE" && invoice.Shdon == 43);
        Assert.Contains(warnings, warning => warning.Contains("Hết thời gian chờ"));
        Assert.DoesNotContain(warnings, warning => warning.StartsWith("OK query/invoices/sold"));
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private int _timedOutRequests;
        public int TimedOutRequests => _timedOutRequests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri!.ToString();
            if (url.Contains("/query/invoices/sold?"))
            {
                if (url.Contains("state=next_page"))
                {
                    Interlocked.Increment(ref _timedOutRequests);
                    throw new TaskCanceledException("Simulated request timeout");
                }
                return Task.FromResult(JsonResponse("{\"state\":\"next_page\",\"datas\":[{\"shdon\":91,\"khmshdon\":1,\"khhdon\":\"C26TND\",\"nbmst\":\"0111154196\",\"tdlap\":\"2026-11-04\"}]}"));
            }
            if (url.Contains("/query/invoices/purchase?"))
                return Task.FromResult(JsonResponse("{\"datas\":[{\"shdon\":43,\"khmshdon\":1,\"khhdon\":\"C26TYZ\",\"nbmst\":\"0111491628\",\"nmmst\":\"0111154196\",\"tdlap\":\"2026-11-04\"}]}"));
            return Task.FromResult(JsonResponse("{\"datas\":[]}"));
        }

        private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
    }

    private sealed class ParallelBranchHandler : HttpMessageHandler
    {
        private readonly TaskCompletionSource<bool> _bothListsStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _listRequests;
        private int _detailRequests;
        public int ListRequests => _listRequests;
        public int DetailRequests => _detailRequests;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/captcha", StringComparison.Ordinal))
                return JsonResponse("{\"key\":\"test-key\",\"content\":\"<svg/>\"}");
            if (path.EndsWith("/invoices/sold", StringComparison.Ordinal))
            {
                if (Interlocked.Increment(ref _listRequests) == 2)
                    _bothListsStarted.TrySetResult(true);
                await _bothListsStarted.Task.WaitAsync(TimeSpan.FromSeconds(3), cancellationToken);
                return JsonResponse("{\"datas\":[{\"shdon\":91,\"khmshdon\":1,\"khhdon\":\"C26TND\",\"nbmst\":\"0111154196\",\"tdlap\":\"2026-11-04\"}]}");
            }
            if (path.EndsWith("/invoices/detail", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _detailRequests);
                return JsonResponse("{\"hdhhdvu\":[]}");
            }
            return JsonResponse("{\"datas\":[]}");
        }

        private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
    }
}
