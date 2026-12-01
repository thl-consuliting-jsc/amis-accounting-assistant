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
        using var captchaHandler = new CaptchaHandler();
        using var captchaHttp = new HttpClient(captchaHandler);
        int solved = 0;
        var client = new GdtPortalClient(http, new XmlInvoiceParser(), _ =>
        {
            Interlocked.Increment(ref solved);
            return Task.FromResult("AB12");
        }, captchaHttp);

        var (invoices, warnings) = await client.FetchInvoicesAsync("test-token", "0111154196",
            new DateTime(2026, 10, 1), new DateTime(2026, 10, 1), "SOLD",
            includeLineDetails: false, downloadXml: false, storageDir: null);

        Assert.Equal(2, invoices.Count);
        Assert.Contains(invoices, invoice => invoice.Shdon == 92);
        Assert.Equal(2, solved);
        Assert.Equal(0, handler.CaptchaRequests);
        Assert.Equal(2, captchaHandler.Requests);
        Assert.Equal(2, handler.ScoRequests);
        Assert.DoesNotContain(warnings, warning => warning.StartsWith("sco-query/"));
    }

    [Fact]
    public async Task ScoUnauthorizedWithoutCaptchaErrorKeepsRegularInvoicesAndNamesEndpoint()
    {
        using var handler = new ScoHandler(captchaError: false);
        using var http = new HttpClient(handler);
        using var captchaHandler = new CaptchaHandler();
        using var captchaHttp = new HttpClient(captchaHandler);
        var client = new GdtPortalClient(http, new XmlInvoiceParser(),
            _ => Task.FromResult("AB12"), captchaHttp);

        var (invoices, warnings) = await client.FetchInvoicesAsync("test-token", "0111154196",
            new DateTime(2026, 10, 1), new DateTime(2026, 10, 1), "SOLD",
            includeLineDetails: false, downloadXml: false, storageDir: null);

        Assert.Single(invoices);
        Assert.Equal(91, invoices[0].Shdon);
        Assert.Equal(1, handler.ScoRequests);
        Assert.Contains(warnings, warning => warning.StartsWith("sco-query/invoices/sold") &&
            warning.Contains("HTTP 401") && warning.Contains("chưa thể kết luận"));
    }

    [Fact]
    public async Task ScoTimeoutRetriesWithFreshCaptcha()
    {
        using var handler = new ScoHandler(timeoutFirstRequest: true);
        using var http = new HttpClient(handler);
        using var captchaHandler = new CaptchaHandler();
        using var captchaHttp = new HttpClient(captchaHandler);
        var client = new GdtPortalClient(http, new XmlInvoiceParser(),
            _ => Task.FromResult("AB12"), captchaHttp);

        var (invoices, warnings) = await client.FetchInvoicesAsync("test-token", "0111154196",
            new DateTime(2026, 10, 1), new DateTime(2026, 10, 1), "SOLD",
            includeLineDetails: false, downloadXml: false, storageDir: null);

        Assert.Equal(2, invoices.Count);
        Assert.Equal(2, handler.ScoRequests);
        Assert.Equal(2, captchaHandler.Requests);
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
        private readonly bool _captchaError;
        private readonly bool _timeoutFirstRequest;
        private int _captchaRequests;
        private int _scoRequests;
        public ScoHandler(bool captchaError = true, bool timeoutFirstRequest = false)
        {
            _captchaError = captchaError;
            _timeoutFirstRequest = timeoutFirstRequest;
        }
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
                if (_timeoutFirstRequest && number == 1)
                    throw new TaskCanceledException("Simulated SCO timeout");
                return Task.FromResult(number == 1
                    ? _captchaError
                        ? Json(HttpStatusCode.Unauthorized, "{\"message\":\"Captcha incorrect\"}")
                        : Json(HttpStatusCode.Unauthorized, "{\"message\":\"Unauthorized\"}")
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

    private sealed class CaptchaHandler : HttpMessageHandler
    {
        private int _requests;
        public int Requests => _requests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.EndsWith("/captcha", request.RequestUri!.AbsolutePath);
            int number = Interlocked.Increment(ref _requests);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    $"{{\"key\":\"captcha-{number}\",\"content\":\"<svg/>\"}}",
                    Encoding.UTF8, "application/json")
            });
        }
    }
}
