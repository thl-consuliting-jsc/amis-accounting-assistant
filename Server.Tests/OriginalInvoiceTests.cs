using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using AmisAssistant.Server.Modules.FdiEInvoice;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services.OriginalInvoice;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AmisAssistant.Server.Tests;

public sealed class OriginalInvoiceTests
{
    [Theory]
    [InlineData("0303490096", "https://einvoice.vng.com.vn/")]
    [InlineData("0318836678", "https://invoice.zaloplatforms.vn/")]
    [InlineData("0000000000", null)]
    public void ThaiSonPortalMatchesSeller(string seller, string? expected)
    {
        var lookup = OriginalInvoiceMetadataExtractor.Lookup(new FdiInvoiceEntity { Tvandnkntt = "0101300842", Nbmst = seller });
        Assert.Equal(expected, lookup.Url);
    }

    [Fact]
    public void ExtractFromGdtJson_ExtractsMisaProviderAndLookupKey()
    {
        const string json = """
        {
          "tvandnkntt": "0101243150",
          "nbmst": "0110535576",
          "cttkhac": [
            { "ttruong": "TransactionID", "dlieu": "MISA-KEY-998877" }
          ],
          "ttkhac": [
            { "ttruong": "PortalLink", "dlieu": "https://www.meinvoice.vn/tra-cuu" }
          ]
        }
        """;

        using var doc = JsonDocument.Parse(json);
        var inv = new FdiInvoiceEntity { Nbmst = "0110535576", Khmshdon = 1, Khhdon = "C26TAA", Shdon = 716, Tdlap = new DateTime(2026, 12, 3) };

        OriginalInvoiceMetadataExtractor.ExtractFromGdtJson(doc.RootElement, inv);

        Assert.Equal("0101243150", inv.Tvandnkntt);
        Assert.Equal("misa", inv.OriginalPdfProvider);
        Assert.Equal("MISA-KEY-998877", inv.TraCuuKey);
        Assert.Equal("https://www.meinvoice.vn/tra-cuu", inv.TraCuuUrl);
        Assert.Equal("0110535576_20261203_1_C26TAA_716.pdf", OriginalInvoiceMetadataExtractor.BuildCanonicalPdfFileName(inv));
    }

    [Fact]
    public void ExtractFromXml_BkavUsesDlhdonIdAndBuildsLookupUrl()
    {
        var xml = XDocument.Parse("""
        <HDon>
          <DLHDon Id="guid-bkav-12345">
            <TTChung>
              <MSTTCGP>0101360697</MSTTCGP>
            </TTChung>
          </DLHDon>
        </HDon>
        """);

        var dlhdon = xml.Root!.Element("DLHDon")!;
        var ttchung = dlhdon.Element("TTChung")!;
        var inv = new FdiInvoiceEntity { Nbmst = "0101234567", Khmshdon = 1, Khhdon = "C26TBB", Shdon = 42 };

        OriginalInvoiceMetadataExtractor.ExtractFromXml(dlhdon, ttchung, inv);

        Assert.Equal("bkav", inv.OriginalPdfProvider);
        Assert.Equal("guid-bkav-12345", inv.TraCuuKey);
        Assert.Equal("https://van.ehoadon.vn/Lookup?InvoiceGUID=guid-bkav-12345", inv.TraCuuUrl);
    }

    [Fact]
    public void OriginalPdfValidation_ExtractsPdfFromZipPackage()
    {
        byte[] fakePdf = Encoding.ASCII.GetBytes("%PDF-1.7\nhello original invoice");
        using var zipMs = new MemoryStream();
        using (var archive = new ZipArchive(zipMs, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("invoice.pdf");
            using var s = entry.Open();
            s.Write(fakePdf, 0, fakePdf.Length);
        }

        var (pdf, err) = OriginalPdfValidation.ExtractPdfBytes(zipMs.ToArray(), "VETC");
        Assert.Null(err);
        Assert.NotNull(pdf);
        Assert.Equal(fakePdf, pdf);
    }

    [Fact]
    public async Task DownloadBatchAsync_DownloadsMisaSkipsExistingAndMarksUnsupported()
    {
        byte[] fakePdf = Encoding.ASCII.GetBytes("%PDF-1.7\nMISA-BRANDED-PDF");
        var handler = new StubHttpHandler(req =>
        {
            if (req.RequestUri!.ToString().Contains("meinvoice.vn/tra-cuu/DownloadHandler.ashx?Type=pdf&Code=ABC123"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(fakePdf)
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var svc = new OriginalInvoiceDownloadService(new StubHttpClientFactory(handler));

        var invMisa = new FdiInvoiceEntity
        {
            Id = "inv-1",
            CompanyTaxCode = "0100000001",
            Nbmst = "0110535576",
            Khmshdon = 1,
            Khhdon = "C26TAA",
            Shdon = 716,
            Tdlap = new DateTime(2026, 12, 3),
            Tvandnkntt = "0101243150",
            TraCuuKey = "ABC123"
        };
        var invAlready = new FdiInvoiceEntity
        {
            Id = "inv-2",
            CompanyTaxCode = "0100000001",
            OriginalPdfStatus = OriginalPdfStatuses.Downloaded,
            OriginalPdfDriveFileId = "drive-file-99"
        };
        var invViettel = new FdiInvoiceEntity
        {
            Id = "inv-3",
            CompanyTaxCode = "0100000001",
            Tvandnkntt = "0100109106",
            TraCuuKey = "VT999"
        };

        var results = new Dictionary<string, OriginalPdfDownloadResult>();
        var summary = await svc.DownloadBatchAsync(
            [invMisa, invAlready, invViettel],
            (inv, res) =>
            {
                lock (results) results[inv.Id] = res;
                return Task.CompletedTask;
            });

        Assert.Equal(3, summary.TotalCandidates);
        Assert.Equal(1, summary.Downloaded);
        Assert.Equal(1, summary.SkippedExisting);
        Assert.Equal(1, summary.Unsupported);
        Assert.Equal(0, summary.Failed);
        Assert.True(results["inv-1"].Success);
        Assert.Equal(fakePdf, results["inv-1"].PdfBytes);
        Assert.True(results["inv-3"].Unsupported);
    }

    [Fact]
    public void NeedsLookupKey_AllowsMhdonForWinTechButRejectsForVnpt()
    {
        var winTech = new FdiInvoiceEntity
        {
            Tvandnkntt = "0312303803",
            Ngcnhat = "tvan_wintech",
            TraCuuUrl = "https://tracuu.wininvoice.vn/bill",
            Mhdon = "004149817F9F",
            TraCuuKey = "004149817F9F"
        };
        var vnpt = new FdiInvoiceEntity
        {
            Tvandnkntt = "0100684378",
            Mhdon = "004149817F9F",
            TraCuuKey = "004149817F9F"
        };

        Assert.False(OriginalInvoiceMetadataExtractor.NeedsLookupKey(winTech));
        Assert.True(OriginalInvoiceMetadataExtractor.NeedsLookupKey(vnpt));
    }

    [Fact]
    public void Lookup_ResolvesCustomVnptDomainAndVisnamAndViettelSlider()
    {
        var vnpt = new FdiInvoiceEntity
        {
            Tvandnkntt = "0100684378",
            Nbmst = "0101234567",
            TraCuuKey = "FKEY1"
        };
        var vnptLookup = OriginalInvoiceMetadataExtractor.Lookup(vnpt, "https://custom-portal.vnpt-invoice.com.vn/HomeNoLogin/SearchByFkey/");
        Assert.True(vnptLookup.SupportsImageChallenge);
        Assert.Equal("IMAGE", vnptLookup.ChallengeKind);

        var visnam = new FdiInvoiceEntity { Tvandnkntt = "0401486901", Nbmst = "0101234567", TraCuuKey = "VS123" };
        var visnamLookup = OriginalInvoiceMetadataExtractor.Lookup(visnam);
        Assert.True(visnamLookup.SupportsImageChallenge);
        Assert.Equal("IMAGE", visnamLookup.ChallengeKind);

        var viettel = new FdiInvoiceEntity { Tvandnkntt = "0100109106", Nbmst = "0101234567", TraCuuKey = "VT123" };
        var viettelLookup = OriginalInvoiceMetadataExtractor.Lookup(viettel);
        Assert.True(viettelLookup.SupportsImageChallenge);
        Assert.Equal("SLIDER", viettelLookup.ChallengeKind);
    }

    [Fact]
    public async Task ChallengeService_SupportsVisnamJsonAndViettelSlider()
    {
        byte[] pdf = Encoding.ASCII.GetBytes("%PDF-1.7\nverified\n%%EOF");
        string b64Pdf = Convert.ToBase64String(pdf);
        var scope = new OriginalScope(Guid.NewGuid(), "user", "0100000001", "inv-vis");

        var visnamHandler = new StubHttpHandler(req =>
        {
            string url = req.RequestUri!.ToString();
            if (url.Contains("RefreshCaptcha"))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"result":{"key":"vk1","image":"iVBORw0KGgo="}}""", Encoding.UTF8, "application/json")
                };
            if (url.Contains("TraCuu"))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        JsonSerializer.Serialize(new { result = new { filePdf = new { fileData = b64Pdf } } }),
                        Encoding.UTF8,
                        "application/json")
                };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using (var svc = new OriginalInvoiceChallengeService(new StubHttpClientFactory(visnamHandler)))
        {
            var inv = new FdiInvoiceEntity { Id = "inv-vis", CompanyTaxCode = "0100000001", Nbmst = "0101234567", Tvandnkntt = "0401486901", TraCuuKey = "VS123", Khmshdon = 1, Khhdon = "C26TAA", Shdon = 10 };
            var ch = await svc.StartAsync(scope, inv, default);
            Assert.Equal("IMAGE", ch.Kind);
            var dl = await svc.DownloadAsync(scope, inv, new OriginalSubmission(ch.SessionId, "AB12", null), default);
            Assert.True(dl.Success);
            Assert.Equal(pdf, dl.PdfBytes);
        }

        var viettelHandler = new StubHttpHandler(req =>
        {
            string url = req.RequestUri!.ToString();
            if (url.Contains("captcha/generate"))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"token":"vt-tok","backgroundImage":"iVBORw0KGgo=","jigsawImageBase64":"iVBORw0KGgo=","offsetY":42}""", Encoding.UTF8, "application/json")
                };
            if (url.Contains("captcha/verify"))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"success":true,"token":"vt-verified"}""", Encoding.UTF8, "application/json")
                };
            if (url.Contains("downloadPDF"))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(pdf)
                };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using (var svc = new OriginalInvoiceChallengeService(new StubHttpClientFactory(viettelHandler)))
        {
            var vtScope = new OriginalScope(Guid.NewGuid(), "user", "0100000001", "inv-vt");
            var inv = new FdiInvoiceEntity { Id = "inv-vt", CompanyTaxCode = "0100000001", Nbmst = "0101234567", Tvandnkntt = "0100109106", TraCuuKey = "VT123", Khmshdon = 1, Khhdon = "C26TAA", Shdon = 11 };
            var ch = await svc.StartAsync(vtScope, inv, default);
            Assert.Equal("SLIDER", ch.Kind);
            Assert.Equal(42, ch.OffsetY);
            var dl = await svc.DownloadAsync(vtScope, inv, new OriginalSubmission(ch.SessionId, "", null, OffsetX: 128), default);
            Assert.True(dl.Success);
            Assert.Equal(pdf, dl.PdfBytes);
        }
    }

    [Fact]
    public async Task VietInvoice_ExportsPdfWithLookupKeyFromStoredXml()
    {
        byte[] fakePdf = Encoding.ASCII.GetBytes("%PDF-1.3\nVIETINVOICE");
        var asked = new List<string>();
        var handler = new StubHttpHandler(req =>
        {
            string url = req.RequestUri!.ToString();
            lock (asked) asked.Add(url);
            if (url.EndsWith("find-by-lookup-code?lookupCode=KEYXML123456"))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"result":"success","data":{"sellerTaxCode":"0111192875","invoicePdf":null}}""")
                };
            if (url.EndsWith("invoice/export-by-lookup-code?lookupCode=KEYXML123456"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(fakePdf) };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "a.xml"), """
                <HDon><DLHDon Id="_1"><TTChung><MSTTCGP>0106870211</MSTTCGP><TTKhac><TTin>
                <TTruong>Mã tra cứu</TTruong><KDLieu>string</KDLieu><DLieu>KEYXML123456</DLieu>
                </TTin></TTKhac></TTChung></DLHDon></HDon>
                """);
            // Hóa đơn đồng bộ từ trước: chưa có nhà cung cấp, mã tra cứu đang giữ tạm mã cơ quan thuế.
            var invoice = new FdiInvoiceEntity
            {
                Id = "i", CompanyTaxCode = "0111192875", Nbmst = "0111192875", Khmshdon = 1, Khhdon = "C26TTP", Shdon = 23,
                Mhdon = "004C422D", TraCuuKey = "004C422D", Ngcnhat = "tvan_wintech", FolderUrl = dir.FullName, FileName = "a.xml"
            };
            var result = await new OriginalInvoiceDownloadService(new StubHttpClientFactory(handler)).DownloadSingleAsync(invoice);

            Assert.True(result.Success, result.Error);
            Assert.Equal(fakePdf, result.PdfBytes);
            Assert.Equal("vietinvoice", result.ProviderKey);
            Assert.All(asked, url => Assert.DoesNotContain("004C422D", url));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task ServiceBuiltByTheServer_KnowsEveryProvider()
    {
        byte[] fakePdf = Encoding.ASCII.GetBytes("%PDF-1.3\nMISA");
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddETaxModule(new ConfigurationBuilder().Build());
        services.AddHttpClient("OriginalInvoiceProvider").ConfigurePrimaryHttpMessageHandler(() =>
            new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(fakePdf) }));
        await using var server = services.BuildServiceProvider();
        var service = server.GetRequiredService<OriginalInvoiceDownloadService>();

        Assert.Equal(OriginalInvoiceDownloadService.CreateDefaultProviders().Select(p => p.ProviderKey).Order(),
            service.SupportedProviderKeys.Order());
        var result = await service.DownloadSingleAsync(new FdiInvoiceEntity { Tvandnkntt = "0101243150", TraCuuKey = "ABC123", Nbmst = "0110535576" });
        Assert.True(result.Success, result.Error);
    }

    [Fact]
    public void Lookup_GivesTheRealKeyAndOnlyWebLinks()
    {
        var easy = OriginalInvoiceMetadataExtractor.Lookup(new FdiInvoiceEntity { Tvandnkntt = "0105987432", Nbmst = "0000000001", TraCuuKey = "DEMO-LOOKUP-001", TraCuuUrl = "http://0000000001hd.easyinvoice.com.vn" });
        Assert.Equal(("EasyInvoice (SoftDreams)", "http://0000000001hd.easyinvoice.com.vn/", "DEMO-LOOKUP-001", "0000000001"), (easy.Provider, easy.Url, easy.Key, easy.SellerTaxCode));
        var viettel = OriginalInvoiceMetadataExtractor.Lookup(new FdiInvoiceEntity { Tvandnkntt = "0100109106", Nbmst = "1", Mhdon = "00AB", TraCuuKey = "00AB" });
        Assert.Null(viettel.Key);
        Assert.StartsWith("https://vinvoice.viettel.vn/", viettel.Url);
        Assert.Null(OriginalInvoiceMetadataExtractor.Lookup(new FdiInvoiceEntity { Nbmst = "1", TraCuuUrl = "javascript:alert(1)" }).Url);
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }
}
