using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FdiEInvoice.Core.Services;
using Xunit;

namespace FdiEInvoice.Tests;

public class GdtScoCaptchaTests
{
    [Fact]
    public async Task ScoListSendsCaptchaAndRetriesWithNewCaptchaWhenRejected()
    {
        using var handler = new ScoHandler();
        using var http = new HttpClient(handler);
        int solved = 0;
        var client = new GdtPortalClient(http, new XmlInvoiceParser(), _ =>
        {
            Interlocked.Increment(ref solved);
            return Task.FromResult("AB12");
        });

        var (invoices, warnings) = await client.FetchInvoicesAsync("test-token", "0111154196",
            new DateTime(2026, 10, 1), new DateTime(2026, 10, 1), "SOLD",
            includeLineDetails: false, downloadXml: false, storageDir: null);

        Assert.Equal(2, invoices.Count);
        Assert.Contains(invoices, invoice => invoice.Shdon == 92);
        Assert.Equal(2, solved);
        Assert.Equal(2, handler.CaptchaRequests);
        Assert.Equal(2, handler.ScoRequests);
        Assert.DoesNotContain(warnings, warning => warning.StartsWith("sco-query/"));
    }

    [Fact]
    public async Task MissingScoSolverKeepsRegularInvoicesAndReportsIncompleteSync()
    {
        using var handler = new ScoHandler();
        using var http = new HttpClient(handler);
        var client = new GdtPortalClient(http, new XmlInvoiceParser());

        var (invoices, warnings) = await client.FetchInvoicesAsync("test-token", "0111154196",
            new DateTime(2026, 10, 1), new DateTime(2026, 10, 1), "SOLD",
            includeLineDetails: false, downloadXml: false, storageDir: null);

        Assert.Single(invoices);
        Assert.Equal(0, handler.ScoRequests);
        Assert.Contains(warnings, warning => warning.Contains("Chưa cấu hình nhận diện captcha"));
    }

    private sealed class ScoHandler : HttpMessageHandler
    {
        private int _captchaRequests;
        private int _scoRequests;
        public int CaptchaRequests => _captchaRequests;
        public int ScoRequests => _scoRequests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/captcha", StringComparison.Ordinal))
            {
                int number = Interlocked.Increment(ref _captchaRequests);
                return Task.FromResult(Json(HttpStatusCode.OK,
                    $"{{\"key\":\"captcha-{number}\",\"content\":\"<svg/>\"}}"));
            }
            if (path.EndsWith("/sco-query/invoices/sold", StringComparison.Ordinal))
            {
                int number = Interlocked.Increment(ref _scoRequests);
                string query = request.RequestUri.Query;
                Assert.Contains($"ckey=captcha-{number}", query);
                Assert.Contains("cvalue=AB12", query);
                return Task.FromResult(number == 1
                    ? Json(HttpStatusCode.BadRequest, "{\"message\":\"Captcha incorrect\"}")
                    : Json(HttpStatusCode.OK,
                        "{\"datas\":[{\"shdon\":92,\"khmshdon\":1,\"khhdon\":\"C26TND\",\"nbmst\":\"0111154196\",\"tdlap\":\"2026-10-01\"}]}"));
            }
            if (path.EndsWith("/query/invoices/sold", StringComparison.Ordinal))
                return Task.FromResult(Json(HttpStatusCode.OK,
                    "{\"datas\":[{\"shdon\":91,\"khmshdon\":1,\"khhdon\":\"C26TND\",\"nbmst\":\"0111154196\",\"tdlap\":\"2026-10-01\"}]}"));
            return Task.FromResult(Json(HttpStatusCode.OK, "{\"datas\":[]}"));
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
    }
}
