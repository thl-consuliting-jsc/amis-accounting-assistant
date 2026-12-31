using System.IO.Compression;
using System.Net;
using System.Text;
using AmisAssistant.Server.Modules.FdiEInvoice;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using FdiEInvoice.Core.Services.OriginalInvoice;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AmisAssistant.Server.Tests;

public class OriginalInvoiceChallengeTests
{
    private static readonly byte[] Pdf = "%PDF-1.7\noriginal\n%%EOF"u8.ToArray();
    private readonly OriginalScope _scope = new(Guid.NewGuid(), "user", "0100000001", "invoice-1");
    private static FdiInvoiceEntity Invoice(string provider = "easyinvoice", string seller = "0101234567") =>
        new() { Id = "invoice-1", OriginalPdfProvider = provider, CompanyTaxCode = "0100000001",
            Nbmst = seller, Khhdon = "C26TAA", Shdon = 23, TraCuuKey = "A+B" };

    private sealed class Portal(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
            => Task.FromResult(send(req));
    }

    private static HttpResponseMessage Html(string html) => new(HttpStatusCode.OK) { Content = new StringContent(html) };
    private static HttpResponseMessage Bytes(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
    private static HttpResponseMessage Page(string action = "/Search/Search", string image = "/Captcha/Show")
    {
        var response = Html($"<form action='{action}'><input name='__RequestVerificationToken' value='x&amp;y'><img src='{image}'></form>");
        response.Headers.Add("Set-Cookie", "session=123; Path=/; Secure");
        return response;
    }

    [Theory]
    [InlineData("easyinvoice", "0101234567", "0101234567hd.easyinvoice.vn", "/Search/Index", "/Captcha/Show", "/Search/Search",
        "FKey=A%2BB&Capcha=a12", "showInv(data.str, data.cusType, model, \"safe/1\");", "/Invoice/DownloadPdf?token=safe%2F1")]
    [InlineData("vnpt", "0101234567", "0101234567-tt78.vnpt-invoice.com.vn", "/HomeNoLogin/SearchByFkey/", "/Captcha/Show",
        "/HomeNoLogin/SearchByFkey", "strFkey=manual&captch=a12", "downloadPDF('check1','manual','')", "/HomeNoLogin/downloadPDF?checkCode=check1&fkey=manual&nameCus=")]
    [InlineData("thaison", "0303490096", "einvoice.vng.com.vn", "/", "/Captcha", "/xem-hoa-don",
        "MA_NHAN_HOA_DON=A%2BB&captchaCode=a12", "<a href='/Download/DownloadPdf?id=1&amp;v=2'>PDF</a>", "/Download/DownloadPdf?id=1&v=2")]
    [InlineData("thaison", "0318836678", "invoice.zaloplatforms.vn", "/", "/Captcha", "/xem-hoa-don",
        "MA_NHAN_HOA_DON=A%2BB&captchaCode=a12", "<a href='/tai-pdf/123'>PDF</a>", "/tai-pdf/123")]
    public async Task FollowsTheFormWithIsolatedCookiesAndTheEnteredAnswer(string provider, string seller,
        string host, string page, string image, string action, string fields, string result, string pdfUrl)
    {
        var inv = Invoice(provider, seller);
        if (provider == "vnpt") inv.TraCuuKey = null;
        int calls = 0;
        using var client = new Portal(req =>
        {
            Assert.Equal("https", req.RequestUri!.Scheme);
            Assert.Equal(host, req.RequestUri.Host);
            string url = req.RequestUri.PathAndQuery;
            if (++calls == 1)
            {
                Assert.Equal(page, url);
                Assert.False(req.Headers.Contains("Cookie"));
                return Page(action, image);
            }
            Assert.Contains("session=123", req.Headers.GetValues("Cookie"));
            if (calls == 2)
            {
                Assert.Equal(image, url);
                return Bytes("GIF89a"u8.ToArray());
            }
            if (calls == 3)
            {
                Assert.Equal(action, url);
                Assert.Equal(HttpMethod.Post, req.Method);
                using var reader = new StreamReader(req.Content!.ReadAsStream(), Encoding.UTF8);
                var body = reader.ReadToEnd();
                Assert.Contains(fields, body);
                Assert.Contains("__RequestVerificationToken=x%26y", body);
                return Html(result);
            }
            Assert.Equal(pdfUrl, url);
            return Bytes(Pdf);
        });
        using var service = new OriginalInvoiceChallengeService(client);
        var challenge = await service.StartAsync(_scope, inv, default);
        Assert.StartsWith("data:image/gif;base64,", challenge.Image);
        Assert.Equal(2, calls);
        var submission = new OriginalSubmission(challenge.SessionId, "a12", "manual");
        var download = await service.DownloadAsync(_scope, inv, submission, default);
        Assert.Equal(Pdf, download.PdfBytes);
        Assert.Equal(provider, download.ProviderKey);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DownloadAsync(_scope, inv, submission, default));
        Assert.Equal(4, calls);
    }

    [Fact]
    public async Task EasyInvoiceAvailableHtmlFlowDownloadsZipAndExtractsPdf()
    {
        using var zipMs = new MemoryStream();
        using (var archive = new ZipArchive(zipMs, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("32_1C26TVT.pdf");
            using var s = entry.Open();
            s.Write(Pdf, 0, Pdf.Length);
        }
        byte[] zipBytes = zipMs.ToArray();

        var inv = Invoice("easyinvoice", "0103834039");
        inv.TraCuuKey = "BJT7F8QQY";
        using var client = new Portal(req =>
        {
            string url = req.RequestUri!.PathAndQuery;
            if (url == "/Search/Index") return Page("/Search/Search", "/Captcha/Show");
            if (url == "/Captcha/Show") return Bytes("GIF89a"u8.ToArray());
            if (url == "/Search/Search")
                return Html("""<input id="InvData" value="{&quot;str&quot;:&quot;<div>HD 32</div>&quot;}" /><button onclick="downloadPdfAndFileAttachFromAvailableHtml('tok+123')"></button>""");
            if (url == "/Invoice/DownloadPdfAndFileAttachFromAvailableHtml")
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"fileGuid":"guid-99","fileName":"32_1C26TVT.zip"}""", Encoding.UTF8, "application/json")
                };
            if (url == "/Invoice/Download?fileGuid=guid-99&fileName=32_1C26TVT.zip")
                return Bytes(zipBytes);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var service = new OriginalInvoiceChallengeService(client);
        var ch = await service.StartAsync(_scope, inv, default);
        var dl = await service.DownloadAsync(_scope, inv, new OriginalSubmission(ch.SessionId, "6104", null), default);
        Assert.True(dl.Success);
        Assert.Equal(Pdf, dl.PdfBytes);
    }

    [Fact]
    public async Task RefreshReplacesOldSessionAndWrongAnswerRequiresFreshImage()
    {
        int posts = 0;
        using var client = new Portal(req =>
        {
            if (req.Method == HttpMethod.Post) { posts++; return Page(); }
            return req.RequestUri!.AbsolutePath == "/Search/Index" ? Page() : Bytes("GIF89a"u8.ToArray());
        });
        using var service = new OriginalInvoiceChallengeService(client);
        var inv = Invoice();
        var first = await service.StartAsync(_scope, inv, default);
        var current = await service.StartAsync(_scope, inv, default);
        Task Send(OriginalScope scope, OriginalChallenge c) =>
            service.DownloadAsync(scope, inv, new(c.SessionId, "123", null), default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(_scope, first));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(_scope with { Actor = "B" }, current));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(_scope with { TaxCode = "0100000002" }, current));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(_scope with { InvoiceId = "other" }, current));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(_scope with { OrgId = Guid.NewGuid() }, current));
        Assert.Equal(0, posts);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(_scope, current));
        Assert.Contains("ảnh mới", ex.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(_scope, current));
        Assert.Equal(1, posts);
    }

    [Theory]
    [InlineData("easyinvoice", "example.org/")]
    [InlineData("thaison", "0101234567")]
    [InlineData("hilo", "0101234567")]
    [InlineData("minvoice", "0101234567")]
    public void UnapprovedTargetsAreNotOffered(string provider, string seller) =>
        Assert.False(OriginalInvoiceMetadataExtractor.Lookup(Invoice(provider, seller)).SupportsImageChallenge);

    [Fact]
    public async Task RefusesRedirectOffThePortal()
    {
        using var client = new Portal(req =>
        {
            Assert.Equal("0101234567hd.easyinvoice.vn", req.RequestUri!.Host);
            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri("https://example.org/");
            return redirect;
        });
        using var service = new OriginalInvoiceChallengeService(client);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartAsync(_scope, Invoice(), default));
    }

    [Theory]
    [InlineData("%PDF-1.7 truncated")]
    [InlineData("<form action='/Search/Search'><a href='/Guide.pdf'>Hướng dẫn</a></form>")]
    [InlineData("<a href='https://example.org/tai-pdf/123'>PDF</a>")]
    [InlineData("<a href='/tai-pdf/123'>one</a><a href='/tai-pdf/124'>two</a>")]
    public async Task InvalidOrAmbiguousResultsAreNotSaved(string result)
    {
        using var client = new Portal(req => req.RequestUri!.AbsolutePath switch
        {
            "/Search/Index" => Page(),
            "/Captcha/Show" => Bytes("GIF89a"u8.ToArray()),
            "/Search/Search" => Html(result),
            _ => throw new Exception("Unexpected download")
        });
        using var service = new OriginalInvoiceChallengeService(client);
        var invoice = Invoice();
        var challenge = await service.StartAsync(_scope, invoice, default);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.DownloadAsync(_scope, invoice, new(challenge.SessionId, "123", null), default));
    }

    [Fact]
    public async Task SameSiteRedirectAndInvoiceZipRetainSession()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            using var entry = zip.CreateEntry("invoice.pdf").Open();
            entry.Write(Pdf);
        }
        using var client = new Portal(req =>
        {
            switch (req.RequestUri!.AbsolutePath)
            {
                case "/Search/Index": return Page();
                case "/Captcha/Show": return Bytes("GIF89a"u8.ToArray());
                case "/Search/Search":
                    var redirect = new HttpResponseMessage(HttpStatusCode.SeeOther);
                    redirect.Headers.Location = new Uri("/Invoice/Download", UriKind.Relative);
                    redirect.Headers.Add("Set-Cookie", "result=ok; Path=/; Secure");
                    return redirect;
                case "/Invoice/Download":
                    Assert.Equal(HttpMethod.Get, req.Method);
                    Assert.Contains("result=ok", req.Headers.GetValues("Cookie").Single());
                    return Bytes(stream.ToArray());
                default: throw new Exception("Unexpected request");
            }
        });
        using var service = new OriginalInvoiceChallengeService(client);
        var invoice = Invoice();
        var image = await service.StartAsync(_scope, invoice, default);
        var result = await service.DownloadAsync(_scope, invoice, new(image.SessionId, "a12", null), default);
        Assert.Equal(Pdf, result.PdfBytes);
    }

    [Fact]
    public async Task SavedPdfCanBeReopenedWithoutNewChallenge()
    {
        var inv = Invoice();
        inv.Khhdon = Guid.NewGuid().ToString("N");
        var file = OriginalInvoiceMetadataExtractor.BuildCanonicalPdfFileName(inv);
        var db = Path.Combine(Path.GetTempPath(), $"thl-{Guid.NewGuid():N}.json");
        var path = Path.Combine(AppContext.BaseDirectory, "FdiEInvoiceData", "OriginalPdfs", inv.CompanyTaxCode, file);
        try
        {
            var repo = new LocalJsonFdiRepository(db);
            await repo.UpsertInvoicesAsync(inv.CompanyTaxCode, [inv]);
            using var client = new Portal(_ => throw new Exception("Unexpected request"));
            var suite = new FdiSuiteService(repo, client, new ConfigurationBuilder().Build());
            await suite.SaveDownloadedOriginalAsync(inv.CompanyTaxCode, inv, new(true, Pdf, "easyinvoice", file, null), default);
            var saved = await repo.GetInvoiceByIdAsync(inv.Id);
            Assert.Equal(OriginalPdfStatuses.Downloaded, saved?.OriginalPdfStatus);
            var opened = await suite.GetOrDownloadOriginalPdfAsync(inv.CompanyTaxCode, inv.Id);
            Assert.True(opened.FromCache);
            Assert.Equal(Pdf, opened.Bytes);
        }
        finally
        {
            File.Delete(db);
            File.Delete(path);
        }
    }
}
