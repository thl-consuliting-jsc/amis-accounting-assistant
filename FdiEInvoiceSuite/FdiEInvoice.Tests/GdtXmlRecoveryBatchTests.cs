using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Xunit;

namespace FdiEInvoice.Tests;

public class GdtXmlRecoveryBatchTests
{
    [Fact]
    public async Task Recovery_UsesAlternateEndpointAndFindsMatchingXmlInZip()
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteXml(zip, "first.xml", 99);
            WriteXml(zip, "second.xml", 43);
        }
        int regular = 0, sco = 0;
        using var http = new HttpClient(new DelegateHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.Contains("/sco-query/", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref sco);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes.ToArray()) };
            }
            Interlocked.Increment(ref regular);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent("not a ZIP"u8.ToArray()) };
        }));
        var invoice = new FdiInvoiceDto
        {
            CompanyTaxCode = "0111154196", InvoiceType = "PURCHASE", Khmshdon = 1,
            Khhdon = "C26TYZ", Shdon = 43, Nbmst = "0111491628"
        };
        string folder = Path.Combine(Path.GetTempPath(), "fdi-xml-fallback-" + Guid.NewGuid().ToString("N"));
        try
        {
            var client = new GdtPortalClient(http, new XmlInvoiceParser());
            Assert.True(await client.DownloadOriginalXmlAsync("test-token", invoice, folder));
            Assert.Equal(1, regular);
            Assert.Equal(1, sco);
            Assert.Equal("1_C26TYZ_43.xml", invoice.FileName);
            Assert.True(File.Exists(invoice.SourceXmlPath));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public async Task SyncWarning_IdentifiesInvoiceAndBothEndpointStatuses()
    {
        using var http = new HttpClient(new DelegateHandler(request =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/captcha", StringComparison.Ordinal))
                return Json("{\"key\":\"key\",\"content\":\"<svg/>\"}");
            if (path.EndsWith("/invoices/purchase", StringComparison.Ordinal))
                return Json(path.Contains("/sco-query/", StringComparison.Ordinal)
                    ? "{\"datas\":[]}"
                    : "{\"datas\":[{\"shdon\":74351,\"khmshdon\":1,\"khhdon\":\"K26TTD\",\"nbmst\":\"0100233583\",\"nmmst\":\"0111154196\",\"tdlap\":\"2026-10-02\"}]}");
            return new HttpResponseMessage(path.Contains("/sco-query/", StringComparison.Ordinal)
                ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.NotFound);
        }));
        var client = new GdtPortalClient(http, new XmlInvoiceParser(), _ => Task.FromResult("AB12"));
        var issues = new ConcurrentBag<GdtInvoiceSyncIssue>();
        var (_, warnings) = await client.FetchInvoicesAsync("test-token", "0111154196",
            new DateTime(2026, 10, 2), new DateTime(2026, 10, 2), "PURCHASE",
            includeLineDetails: false, downloadXml: true, storageDir: Path.GetTempPath(), issues: issues);
        Assert.Contains(warnings, x => x.Contains("1/1 hóa đơn", StringComparison.Ordinal));
        Assert.Contains(warnings, x => x.Contains("K26TTD/74351", StringComparison.Ordinal) &&
            x.Contains("HTTP 404", StringComparison.Ordinal) && x.Contains("HTTP 503", StringComparison.Ordinal));
        var issue = Assert.Single(issues);
        Assert.Equal("XML gốc", issue.Operation);
        Assert.Equal(74351, issue.InvoiceNumber);
        Assert.Equal("K26TTD", issue.InvoiceSymbol);
        Assert.Equal("0100233583", issue.SellerTaxCode);
        Assert.Equal("0111154196", issue.BuyerTaxCode);
        Assert.Contains("HTTP 404", issue.FullDetails);
        Assert.Contains("HTTP 503", issue.FullDetails);
        Assert.Contains("02/10/2026", issue.ManualTestGuide);
        Assert.Contains("https://hoadondientu.gdt.gov.vn/", issue.ManualTestGuide);
    }

    [Fact]
    public async Task SyncIssues_ContainEveryFailedInvoiceInsteadOfOnlyWarningExamples()
    {
        using var http = new HttpClient(new DelegateHandler(request =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/captcha", StringComparison.Ordinal))
                return Json("{\"key\":\"key\",\"content\":\"<svg/>\"}");
            if (path.EndsWith("/invoices/purchase", StringComparison.Ordinal))
                return Json(path.Contains("/sco-query/", StringComparison.Ordinal)
                    ? "{\"datas\":[]}"
                    : "{\"datas\":[" + string.Join(",", Enumerable.Range(1, 6).Select(n =>
                        $"{{\"shdon\":{n},\"khmshdon\":1,\"khhdon\":\"K26TTD\",\"nbmst\":\"0100233583\",\"nmmst\":\"0111154196\",\"tdlap\":\"2026-10-02\"}}")) + "]}");
            return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        }));
        var client = new GdtPortalClient(http, new XmlInvoiceParser(), _ => Task.FromResult("AB12"));
        var issues = new ConcurrentBag<GdtInvoiceSyncIssue>();

        await client.FetchInvoicesAsync("test-token", "0111154196",
            new DateTime(2026, 10, 2), new DateTime(2026, 10, 2), "PURCHASE",
            includeLineDetails: false, downloadXml: true, storageDir: Path.GetTempPath(), issues: issues);

        Assert.Equal(6, issues.Count);
        Assert.Equal(Enumerable.Range(1, 6), issues.Select(x => x.InvoiceNumber).Order());
        Assert.All(issues, x => Assert.Contains("HTTP 500", x.Reason));
    }

    [Fact]
    public async Task SyncIssues_KeepInvoicesWithSameNumberButDifferentSellersSeparate()
    {
        using var http = new HttpClient(new DelegateHandler(request =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/captcha", StringComparison.Ordinal))
                return Json("{\"key\":\"key\",\"content\":\"<svg/>\"}");
            if (path.EndsWith("/invoices/purchase", StringComparison.Ordinal))
                return Json(path.Contains("/sco-query/", StringComparison.Ordinal)
                    ? "{\"datas\":[]}"
                    : "{\"datas\":[{\"shdon\":7,\"khmshdon\":1,\"khhdon\":\"K26TTD\",\"nbmst\":\"0100000001\",\"nmmst\":\"0111154196\",\"tdlap\":\"2026-10-02\"}," +
                      "{\"shdon\":7,\"khmshdon\":1,\"khhdon\":\"K26TTD\",\"nbmst\":\"0100000002\",\"nmmst\":\"0111154196\",\"tdlap\":\"2026-10-02\"}]}");
            return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        }));
        var client = new GdtPortalClient(http, new XmlInvoiceParser(), _ => Task.FromResult("AB12"));
        var issues = new ConcurrentBag<GdtInvoiceSyncIssue>();

        await client.FetchInvoicesAsync("test-token", "0111154196",
            new DateTime(2026, 10, 2), new DateTime(2026, 10, 2), "PURCHASE",
            includeLineDetails: false, downloadXml: true, storageDir: Path.GetTempPath(), issues: issues);

        Assert.Equal(2, issues.Count);
        Assert.Equal(new[] { "0100000001", "0100000002" },
            issues.Select(x => x.SellerTaxCode).Order());
    }

    private static void WriteXml(ZipArchive zip, string name, int number)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open(), Encoding.UTF8);
        writer.Write($"<HDon><DLHDon><TTChung><KHMSHDon>1</KHMSHDon><KHHDon>C26TYZ</KHHDon>" +
            $"<SHDon>{number}</SHDon><NLap>2026-11-30</NLap></TTChung><NDHDon>" +
            "<NBan><MST>0111491628</MST></NBan><NMua><MST>0111154196</MST></NMua>" +
            "</NDHDon></DLHDon></HDon>");
    }

    private static HttpResponseMessage Json(string value) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(value, Encoding.UTF8, "application/json")
    };

    private sealed class DelegateHandler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) => Task.FromResult(reply(request));
    }

    [Fact]
    public async Task MissingXmlRecovery_LimitsConcurrentRequestsAndTriesEachEndpointOnce()
    {
        using var handler = new MissingXmlHandler();
        using var http = new HttpClient(handler);
        var client = new GdtPortalClient(http, new XmlInvoiceParser());
        var invoices = Enumerable.Range(1, 8).Select(number => new FdiInvoiceDto
        {
            CompanyTaxCode = "0111154196",
            InvoiceType = "PURCHASE",
            Khmshdon = 1,
            Khhdon = "K26TTD",
            Shdon = number,
            Nbmst = "0100233583"
        }).ToArray();
        var updates = new ConcurrentBag<int>();
        var progress = new InlineProgress(value => updates.Add(value));

        int recovered = await client.DownloadOriginalXmlBatchAsync("test-token", invoices,
            System.IO.Path.GetTempPath(), progress);

        Assert.Equal(0, recovered);
        Assert.Equal(invoices.Length, handler.RegularRequests);
        Assert.Equal(invoices.Length, handler.ScoRequests);
        Assert.Equal(0, handler.MissingAuthorization);
        Assert.InRange(handler.PeakRequests, 2, 3);
        Assert.Equal(invoices.Length, updates.Count);
        Assert.Contains(invoices.Length, updates);
    }

    private sealed class InlineProgress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }

    private sealed class MissingXmlHandler : HttpMessageHandler
    {
        private int _active;
        private int _peak;
        private int _regular;
        private int _sco;
        private int _missingAuthorization;

        public int PeakRequests => _peak;
        public int RegularRequests => _regular;
        public int ScoRequests => _sco;
        public int MissingAuthorization => _missingAuthorization;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.Headers.Authorization?.Parameter != "test-token")
                Interlocked.Increment(ref _missingAuthorization);
            if (request.RequestUri!.AbsolutePath.Contains("/sco-query/", StringComparison.Ordinal))
                Interlocked.Increment(ref _sco);
            else
                Interlocked.Increment(ref _regular);

            int active = Interlocked.Increment(ref _active);
            int current;
            do
            {
                current = Volatile.Read(ref _peak);
                if (current >= active) break;
            } while (Interlocked.CompareExchange(ref _peak, active, current) != current);
            try
            {
                await Task.Delay(100, cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            }
            finally { Interlocked.Decrement(ref _active); }
        }
    }
}
