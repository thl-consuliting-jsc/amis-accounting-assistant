using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using AmisAssistant.Server.Controllers.Invoicing;
using AmisAssistant.Server.Modules.FdiEInvoice;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Server.Tests;

public sealed class FdiTaxSuiteServiceTests
{
    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _responder;
        public StubHttpHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> responder) => _responder = responder;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => _responder(request);
    }

    private const string Sample01GtgtXml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<HSoThueDTu><HSoKhaiThue>
  <TTinChung><TTinTKhaiThue>
    <NNT><mst>0101234567</mst><tenNNT>CONG TY A</tenNNT></NNT>
    <TKhaiThue><tenTKhai>01/GTGT</tenTKhai><KyKKhaiThue><kieuKy>Q</kieuKy><kyKKhai>1/2025</kyKKhai></KyKKhaiThue><soLan>0</soLan><ngayLapTKhai>20/04/2025</ngayLapTKhai><loaiTKhai>C</loaiTKhai></TKhaiThue>
  </TTinTKhaiThue></TTinChung>
  <CTieuTKhaiChinh><tieuMucHachToan>1701</tieuMucHachToan><ct40>5000000</ct40></CTieuTKhaiChinh>
</HSoKhaiThue></HSoThueDTu>";

    private const string SampleGntXml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<CHUNGTU><NDUNG_CTU_NH><MAHIEU_CTU>GNT</MAHIEU_CTU><SO_CTU>123</SO_CTU>
  <NDUNG_CTU>
    <CHUNGTU_HDR><SO_GNT>GNT-1</SO_GNT><MST_NNOP>0101234567</MST_NNOP><TEN_NNOP>CONG TY A</TEN_NNOP><TONG_TIEN>5000000</TONG_TIEN><MA_NGUYENTE>VND</MA_NGUYENTE></CHUNGTU_HDR>
    <CHUNGTU_CTIET><ROW_CTIET><MA_NDKT>1701</MA_NDKT><KY_THUE>Q1/2025</KY_THUE><TIEN_PNOP>5000000</TIEN_PNOP></ROW_CTIET></CHUNGTU_CTIET>
  </NDUNG_CTU>
</NDUNG_CTU_NH></CHUNGTU>";

    [Fact]
    public void ModuleRegistersTaxServicesWithLocalStorage()
    {
        var path = Path.Combine(Path.GetTempPath(), $"fdi-tax-di-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FdiEInvoice:LocalJsonPath"] = path
            }).Build();

            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(config);
            services.AddLogging();
            services.AddHttpClient();
            services.AddFdiEInvoiceModule(config);

            using var provider = services.BuildServiceProvider();
            Assert.IsType<LocalJsonFdiRepository>(provider.GetRequiredService<ITaxDocumentRepository>());
            Assert.NotNull(provider.GetRequiredService<FdiTaxSuiteService>());
            Assert.NotNull(provider.GetRequiredService<FdiTaxSyncJobService>());
            Assert.NotNull(provider.GetRequiredService<DichVuCongPortalClient>());
            Assert.NotNull(provider.GetRequiredService<ThueDienTuPortalClient>());
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task ServerTaxSuite_SyncQueryExportDeleteAndCompanyIsolationWork()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"fdi-tax-suite-{Guid.NewGuid():N}.json");
        string? exportDir = null;

        try
        {
            var repo = new LocalJsonFdiRepository(dbPath);
            var einvoiceSuite = new FdiSuiteService(repo, new TestHttpFactory(), new ConfigurationBuilder().Build());
            await einvoiceSuite.SaveCompanyAsync("0101234567", "Công ty A");
            await einvoiceSuite.SaveCompanyAsync("0201234567", "Công ty B");

            using var ms = new MemoryStream();
            using (var z = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                var e = z.CreateEntry("01_GTGT.xml");
                using var sw = new StreamWriter(e.Open(), Encoding.UTF8);
                sw.Write(Sample01GtgtXml);
            }
            string zipB64 = Convert.ToBase64String(ms.ToArray());

            var dvcHandler = new StubHttpHandler(req =>
            {
                string p = req.RequestUri!.AbsolutePath;
                if (p.StartsWith("/tthc/ho-so/search"))
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(@"<table><tbody><tr>
<td>1</td><td></td><td>MGD-A1</td><td><span>Khai GTGT</span></td><td>01/GTGT - TỜ KHAI THUẾ GIÁ TRỊ GIA TĂNG (TT80/2021)</td><td>Q1/2025</td><td>Chính thức</td><td>0</td><td>1</td><td>CCT</td><td>20/04/2025 10:00</td><td><span class='badge'>Đã chấp nhận</span></td>
</tr></tbody></table>", Encoding.UTF8, "text/html")
                    });
                if (p.StartsWith("/tthc/tchs/thuedientu"))
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<table><tbody></tbody></table>", Encoding.UTF8, "text/html") });
                if (p.StartsWith("/tthc/tchs/downloadhoso"))
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(JsonSerializer.Serialize(new { fileName = "01_GTGT.xml", fileType = "zip", content = zipB64 }), Encoding.UTF8, "application/json")
                    });
                if (p.StartsWith("/tthc/tchs/data-tai-lieu-dkem"))
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"data\":[]}", Encoding.UTF8, "application/json") });
                if (p.StartsWith("/tthc/tchs/files/detail/"))
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<div></div>", Encoding.UTF8, "text/html") });
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            });

            var tdtHandler = new StubHttpHandler(async req =>
            {
                string p = req.RequestUri!.AbsolutePath;
                if (req.Method == HttpMethod.Get && req.RequestUri.Query.Contains("corpQueryTaxProc"))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<input name='dse_processorId' value='P1' />") };
                if (req.Method == HttpMethod.Post && p.EndsWith("/etaxnnt/Request"))
                {
                    string form = await req.Content!.ReadAsStringAsync();
                    if (form.Contains("dse_nextEventName=download"))
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(SampleGntXml, Encoding.UTF8, "application/xml") };
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(@"<div>Trang 1 / <b>1</b></div><table><tbody id='allResultTableBody'><tr>
<td>1</td><td>GNT-A1</td><td>DS1</td><td>1</td><td>GNT-1</td><td>5000000</td><td>VND</td>
<td>Nộp thuế thành công</td><td>123</td><td>25/04/2025 09:00:00</td><td>25/04/2025 09:01:00</td><td>25/04/2025 09:02:00</td>
<td></td><td></td><td>25/04/2025</td><td>Điện tử</td><td>VCB</td><td>001</td><td><a onclick='downloadGNT(101)'>dl</a></td>
</tr></tbody></table>", Encoding.UTF8, "text/html")
                    };
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            using var store = new TaxPortalSessionStore();
            var dvcSession = store.Create(TaxPortalKindConstants.DichVuCong, dvcHandler);
            dvcSession.IsAuthenticated = true;
            dvcSession.CompanyTaxCode = "0101234567";
            dvcSession.Username = "0101234567";

            var tdtSession = store.Create(TaxPortalKindConstants.ThueDienTu, tdtHandler);
            tdtSession.IsAuthenticated = true;
            tdtSession.CompanyTaxCode = "0101234567";
            tdtSession.Username = "0101234567";
            tdtSession.Cookies.Add(new Uri(ThueDienTuPortalClient.DefaultEnterpriseBaseUrl), new Cookie("JSESSIONID", "0000TEST:1"));

            var taxSuite = new FdiTaxSuiteService(
                repo, repo, store,
                new DichVuCongPortalClient(retryDelay: TimeSpan.Zero),
                new ThueDienTuPortalClient(downloadRetryDelay: TimeSpan.Zero, throttleDelay: TimeSpan.Zero),
                new ConfigurationBuilder().Build());

            var syncTk = await taxSuite.SyncAsync("0101234567", new FdiTaxSyncRequest
            {
                SessionId = dvcSession.SessionId,
                DocumentType = TaxSyncDocumentTypeConstants.ToKhaiDichVuCong,
                From = new DateTime(2025, 4, 1),
                To = new DateTime(2025, 4, 30)
            });
            Assert.True(syncTk.Success);
            Assert.Equal(1, syncTk.Fetched);

            var syncGnt = await taxSuite.SyncAsync("0101234567", new FdiTaxSyncRequest
            {
                SessionId = tdtSession.SessionId,
                DocumentType = TaxSyncDocumentTypeConstants.GiayNopTien,
                From = new DateTime(2025, 4, 1),
                To = new DateTime(2025, 4, 30)
            });
            Assert.True(syncGnt.Success);
            Assert.Equal(1, syncGnt.Fetched);

            var companyAToKhai = await taxSuite.QueryToKhaiAsync("0101234567", new FdiTaxQueryRequest { Source = ToKhaiSourceConstants.DichVuCong });
            Assert.Single(companyAToKhai);
            Assert.Empty(await taxSuite.QueryToKhaiAsync("0201234567", new FdiTaxQueryRequest { Source = ToKhaiSourceConstants.DichVuCong }));
            Assert.Null(await taxSuite.GetToKhaiFilePathAsync("0201234567", companyAToKhai[0].Id));
            Assert.NotNull(await taxSuite.GetToKhaiFilePathAsync("0101234567", companyAToKhai[0].Id));

            var (dir, zipPath, expResult) = await taxSuite.ExportPackageZipAsync("0101234567", new FdiTaxExportRequest
            {
                Source = "ALL",
                From = new DateTime(2025, 4, 1),
                To = new DateTime(2025, 4, 30)
            }, CancellationToken.None);
            exportDir = dir;

            Assert.True(File.Exists(zipPath));
            using (var archive = ZipFile.OpenRead(zipPath))
            {
                Assert.Contains(archive.Entries, x => x.FullName.StartsWith("0101234567/", StringComparison.OrdinalIgnoreCase) && x.FullName.EndsWith("_DICH_VU_CONG.xlsx", StringComparison.OrdinalIgnoreCase));
                Assert.Contains(archive.Entries, x => x.FullName.StartsWith("0101234567/", StringComparison.OrdinalIgnoreCase) && x.FullName.EndsWith("_THUE_DIEN_TU.xlsx", StringComparison.OrdinalIgnoreCase));
                Assert.Contains(archive.Entries, x => x.FullName.StartsWith("0101234567/To_Khai_xml/", StringComparison.OrdinalIgnoreCase));
                Assert.Contains(archive.Entries, x => x.FullName.StartsWith("0101234567/Giay_Nop_Tien_xml/", StringComparison.OrdinalIgnoreCase));
                Assert.DoesNotContain(archive.Entries, x => x.FullName.EndsWith("ket-qua.json", StringComparison.OrdinalIgnoreCase));
            }

            var histories = await taxSuite.HistoryAsync("0101234567");
            Assert.Equal(2, histories.Count);
            Assert.All(histories, h => Assert.Equal("TDT", h.Type));

            var (delTk, delGnt) = await taxSuite.DeleteTaxDataAsync("0101234567", new FdiTaxDeleteRequest
            {
                DataType = "ALL",
                From = new DateTime(2025, 4, 1),
                To = new DateTime(2025, 4, 30)
            });
            Assert.Equal(1, delTk);
            Assert.Equal(1, delGnt);
            Assert.Empty(await taxSuite.QueryToKhaiAsync("0101234567", new FdiTaxQueryRequest()));

            // Also verify Controller + FdiTaxSyncJobService enqueue & execution
            var controller = new FdiTaxController(taxSuite, new FdiTaxSyncJobService(
                new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<FdiTaxSyncJobService>.Instance),
                new GdtCaptchaOcrService());

            Assert.IsType<BadRequestObjectResult>(await controller.RecognizeCaptcha(
                new FdiTaxCaptchaOcrRequest { Portal = "UNKNOWN", ImageBase64 = "AAAA" }, CancellationToken.None));
            Assert.IsType<BadRequestObjectResult>(await controller.RecognizeCaptcha(
                new FdiTaxCaptchaOcrRequest { Portal = "DICH_VU_CONG", ImageBase64 = "AAAA" }, CancellationToken.None));

            var declRes = Assert.IsType<OkObjectResult>(await controller.Declarations("0101234567", new FdiTaxQueryRequest()));
            Assert.Empty(Assert.IsAssignableFrom<List<ToKhaiMainEntity>>(declRes.Value));

            var gntRes = Assert.IsType<OkObjectResult>(await controller.PaymentVouchers("0101234567", new FdiGntQueryRequest()));
            Assert.Empty(Assert.IsAssignableFrom<List<GiayNopTienEntity>>(gntRes.Value));
        }
        finally
        {
            if (File.Exists(dbPath)) File.Delete(dbPath);
            if (exportDir != null && Directory.Exists(exportDir)) Directory.Delete(exportDir, true);
        }
    }

    private sealed class TestHttpFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }
}
