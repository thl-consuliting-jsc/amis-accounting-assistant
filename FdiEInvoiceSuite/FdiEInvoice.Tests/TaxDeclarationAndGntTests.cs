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
using ClosedXML.Excel;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Xunit;

namespace FdiEInvoice.Tests
{
    public class TaxDeclarationAndGntTests
    {
        private sealed class StubHttpHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _responder;
            public List<(HttpMethod Method, string Url)> Requests { get; } = new();

            public StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> syncResponder)
                : this(req => Task.FromResult(syncResponder(req)))
            {
            }

            public StubHttpHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> responder)
            {
                _responder = responder;
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Requests.Add((request.Method, request.RequestUri?.ToString() ?? ""));
                return await _responder(request);
            }
        }

        private static string CreateZipBase64(params (string EntryName, string Content)[] files)
        {
            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var (name, content) in files)
                {
                    var entry = zip.CreateEntry(name);
                    using var sw = new StreamWriter(entry.Open(), Encoding.UTF8);
                    sw.Write(content);
                }
            }
            return Convert.ToBase64String(ms.ToArray());
        }

        private const string Sample01GtgtXml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<HSoThueDTu><HSoKhaiThue>
  <TTinChung><TTinTKhaiThue>
    <NNT><mst>0111154196</mst><tenNNT>CONG TY CO PHAN ZFUND</tenNNT></NNT>
    <TKhaiThue>
      <maTKhai>01</maTKhai>
      <tenTKhai>TỜ KHAI THUẾ GIÁ TRỊ GIA TĂNG (TT80/2021)</tenTKhai>
      <KyKKhaiThue><kieuKy>Q</kieuKy><kyKKhai>1/2025</kyKKhai></KyKKhaiThue>
      <soLan>0</soLan>
      <ngayLapTKhai>20/04/2025</ngayLapTKhai>
      <loaiTKhai>C</loaiTKhai>
    </TKhaiThue>
  </TTinTKhaiThue></TTinChung>
  <CTieuTKhaiChinh>
    <tieuMucHachToan>1701</tieuMucHachToan>
    <Header><ct09>1</ct09><ct10>0</ct10></Header>
    <ct21>0</ct21><ct22>0</ct22>
    <GiaTriVaThueGTGTHHDVMuaVao><ct23>100000000</ct23><ct24>10000000</ct24></GiaTriVaThueGTGTHHDVMuaVao>
    <HangHoaDichVuNhapKhau><ct23a>0</ct23a><ct24a>0</ct24a></HangHoaDichVuNhapKhau>
    <ct25>10000000</ct25><ct26>0</ct26>
    <HHDVBRaChiuThueGTGT><ct27>200000000</ct27><ct28>20000000</ct28></HHDVBRaChiuThueGTGT>
    <ct29>0</ct29>
    <HHDVBRaChiuTSuat5><ct30>0</ct30><ct31>0</ct31></HHDVBRaChiuTSuat5>
    <HHDVBRaChiuTSuat10><ct32>200000000</ct32><ct33>20000000</ct33></HHDVBRaChiuTSuat10>
    <ct32a>0</ct32a>
    <TongDThuVaThueGTGTHHDVBRa><ct34>200000000</ct34><ct35>20000000</ct35></TongDThuVaThueGTGTHHDVBRa>
    <ct36>10000000</ct36><ct37>0</ct37><ct38>0</ct38><ct39a>0</ct39a>
    <ct40a>10000000</ct40a><ct40b>0</ct40b><ct40>10000000</ct40><ct41>0</ct41><ct42>0</ct42><ct43>0</ct43>
  </CTieuTKhaiChinh>
</HSoKhaiThue></HSoThueDTu>";

        private const string Sample03TndnXml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<HSoThueDTu><HSoKhaiThue>
  <TTinChung><TTinTKhaiThue>
    <NNT><mst>0111154196</mst><tenNNT>CONG TY CO PHAN ZFUND</tenNNT></NNT>
    <TKhaiThue>
      <tenTKhai>Tờ khai quyết toán thuế TNDN (TT80/2021)</tenTKhai>
      <KyKKhaiThue><kieuKy>Y</kieuKy><kyKKhai>2025</kyKKhai></KyKKhaiThue>
      <soLan>0</soLan><ngayLapTKhai>28/03/2026</ngayLapTKhai><loaiTKhai>C</loaiTKhai>
    </TKhaiThue>
  </TTinTKhaiThue></TTinChung>
  <CTieuTKhaiChinh>
    <ctA1>50000000</ctA1><ctC4>50000000</ctC4><ctE>10000000</ctE><ctG>4000000</ctG><ctI>6000000</ctI><ctI1>6000000</ctI1><ctI2>0</ctI2>
  </CTieuTKhaiChinh>
</HSoKhaiThue></HSoThueDTu>";

        private const string Sample05KkTncnXml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<HSoThueDTu><HSoKhaiThue>
  <TTinChung><TTinTKhaiThue>
    <NNT><mst>0111154196</mst><tenNNT>CONG TY CO PHAN ZFUND</tenNNT></NNT>
    <TKhaiThue>
      <tenTKhai>Tờ khai khấu trừ thuế thu nhập cá nhân (TT80)</tenTKhai>
      <KyKKhaiThue><kieuKy>Q</kieuKy><kyKKhai>1/2025</kyKKhai></KyKKhaiThue>
      <soLan>0</soLan><ngayLapTKhai>20/04/2025</ngayLapTKhai><ngayKy>20/04/2025</ngayKy><loaiTKhai>C</loaiTKhai>
    </TKhaiThue>
  </TTinTKhaiThue></TTinChung>
  <CTieuTKhaiChinh><ct16>12</ct16><ct17>12</ct17><ct21>180000000</ct21><ct29>2500000</ct29></CTieuTKhaiChinh>
</HSoKhaiThue></HSoThueDTu>";

        private const string Sample05QttTncnXml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<HSoThueDTu><HSoKhaiThue>
  <TTinChung><TTinTKhaiThue>
    <NNT><mst>0111154196</mst><tenNNT>CONG TY CO PHAN ZFUND</tenNNT></NNT>
    <TKhaiThue>
      <tenTKhai>TỜ KHAI QUYẾT TOÁN THUẾ THU NHẬP CÁ NHÂN (TT80/2021)</tenTKhai>
      <KyKKhaiThue><kieuKy>Y</kieuKy><kyKKhai>2025</kyKKhai></KyKKhaiThue>
      <soLan>0</soLan><ngayLapTKhai>28/03/2026</ngayLapTKhai><ngayKy>28/03/2026</ngayKy><loaiTKhai>C</loaiTKhai>
    </TKhaiThue>
  </TTinTKhaiThue></TTinChung>
  <CTieuTKhaiChinh>
    <NVuKhauTruThue><ct16>15</ct16><ct31>3000000</ct31></NVuKhauTruThue>
    <NVuQToanThay><ct35>10</ct35><ct38>4500000</ct38><ct40>1500000</ct40><ct41>0</ct41></NVuQToanThay>
  </CTieuTKhaiChinh>
</HSoKhaiThue></HSoThueDTu>";

        private const string SampleGntXml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<CHUNGTU>
  <NDUNG_CTU_NH>
    <MAHIEU_CTU>GNT01</MAHIEU_CTU>
    <SO_CTU>998811</SO_CTU>
    <NDUNG_CTU>
      <CHUNGTU_HDR>
        <PBAN_TLIEU_XML>2.0.1</PBAN_TLIEU_XML>
        <ID_CTU>CTU01</ID_CTU>
        <SO_GNT>GNT-2025-001</SO_GNT>
        <MST_NNOP>0111154196</MST_NNOP>
        <TEN_NNOP>CONG TY CO PHAN ZFUND</TEN_NNOP>
        <TEN_CQTHU>CCT Cau Giay</TEN_CQTHU>
        <TEN_NHANG_NOP>Vietcombank</TEN_NHANG_NOP>
        <NGAY_LAP>25/04/2025</NGAY_LAP>
        <TONG_TIEN>16000000</TONG_TIEN>
        <MA_NGUYENTE>VND</MA_NGUYENTE>
        <MA_THAMCHIEU>REF-001</MA_THAMCHIEU>
      </CHUNGTU_HDR>
      <CHUNGTU_CTIET>
        <ROW_CTIET>
          <ID_CTU_CTIET>1</ID_CTU_CTIET>
          <SO_TK_TB_QD>01/GTGT</SO_TK_TB_QD>
          <NDUNG_NOP>Thue GTGT Q1/2025</NDUNG_NOP>
          <MA_NDKT>1701</MA_NDKT>
          <MA_CHUONG>754</MA_CHUONG>
          <KY_THUE>Q1/2025</KY_THUE>
          <TIEN_PNOP>10000000</TIEN_PNOP>
          <GHI_CHU></GHI_CHU>
        </ROW_CTIET>
        <ROW_CTIET>
          <ID_CTU_CTIET>2</ID_CTU_CTIET>
          <SO_TK_TB_QD>03/TNDN</SO_TK_TB_QD>
          <NDUNG_NOP>Thue TNDN 2025</NDUNG_NOP>
          <MA_NDKT>1052</MA_NDKT>
          <MA_CHUONG>754</MA_CHUONG>
          <KY_THUE>2025</KY_THUE>
          <TIEN_PNOP>6000000</TIEN_PNOP>
          <GHI_CHU></GHI_CHU>
        </ROW_CTIET>
      </CHUNGTU_CTIET>
    </NDUNG_CTU>
  </NDUNG_CTU_NH>
</CHUNGTU>";

        [Fact]
        public void SplitByMonth_SplitsRangeAcrossMonthBoundaries()
        {
            var slices = TaxPortalHtmlParser.SplitByMonth(new DateTime(2025, 1, 15), new DateTime(2025, 3, 10));
            Assert.Equal(3, slices.Count);
            Assert.Equal((new DateTime(2025, 1, 15), new DateTime(2025, 1, 31)), slices[0]);
            Assert.Equal((new DateTime(2025, 2, 1), new DateTime(2025, 2, 28)), slices[1]);
            Assert.Equal((new DateTime(2025, 3, 1), new DateTime(2025, 3, 10)), slices[2]);
        }

        [Fact]
        public void HtmlParsers_ParseDichVuCongAndThueDienTuTablesAndNotifications()
        {
            const string dvcSearchHtml = @"
<table><tbody><tr>
  <td>1</td><td>chk</td><td>HS2025001</td>
  <td><span>Khai thuế GTGT tháng/quý</span></td>
  <td>01/GTGT - TỜ KHAI THUẾ GIÁ TRỊ GIA TĂNG (TT80/2021)</td>
  <td>Q1/2025</td><td>Chính thức</td><td>0</td><td>1</td><td>CCT Cầu Giấy</td><td>20/04/2025 14:30</td>
  <td><span class='badge bg-success'>Cơ quan thuế chấp nhận hồ sơ khai thuế điện tử của NNT</span></td>
</tr></tbody></table>";

            var dvcRows = TaxPortalHtmlParser.ParseDichVuCongTable(dvcSearchHtml, isETax: false);
            Assert.Single(dvcRows);
            Assert.Equal("HS2025001", dvcRows[0].MaGiaoDich);
            Assert.Equal("Khai thuế GTGT tháng/quý", dvcRows[0].TenTTHC);
            Assert.Equal("Q1/2025", dvcRows[0].KyTinhThue);
            Assert.Equal("0", dvcRows[0].LanBoSung);
            Assert.Equal("1", dvcRows[0].LanNop);
            Assert.Equal("CCT Cầu Giấy", dvcRows[0].NoiNop);
            Assert.Equal("20/04/2025 14:30", dvcRows[0].NgayNopText);

            const string dvcEtaxHtml = @"
<table><tbody><tr>
  <td>1</td><td>ETAX999</td><td>03/TNDN</td><td>2025</td><td>Chính thức</td><td>1</td><td>0</td><td>28/03/2026 09:15</td><td>CCT Cầu Giấy</td><td>Đã chấp nhận</td>
</tr></tbody></table>";
            var etaxRows = TaxPortalHtmlParser.ParseDichVuCongTable(dvcEtaxHtml, isETax: true);
            Assert.Single(etaxRows);
            Assert.Equal("ETAX999", etaxRows[0].MaGiaoDich);
            Assert.Equal("03/TNDN", etaxRows[0].ToKhai);

            const string dvcDetailHtml = @"
<div class='modal-content'>
  <h5 class='modal-title'>Xem thông báo</h5>
  <div class='modal-body'>
    <div class='row'>
      <div class='fw-bold'>Thông báo chấp nhận hồ sơ khai thuế</div>
      <div>20/04/2025 15:00</div>
      <a data-id='TB-001' onclick=""downloadThongBao('TB-001')"">Tải</a>
    </div>
  </div>
</div>";
            var notifs = TaxPortalHtmlParser.ParseDichVuCongNotifications(dvcDetailHtml);
            Assert.Single(notifs);
            Assert.Equal("TB-001", notifs[0].SoThongBao);
            Assert.Equal("Thông báo chấp nhận hồ sơ khai thuế", notifs[0].TieuDe);
            Assert.Equal("20/04/2025 15:00", notifs[0].NgayGui);

            const string gntHtml = @"
<input type='hidden' name='dse_sessionId' value='S123' />
<input type='hidden' name='dse_processorId' value='P456' />
<div>Trang 1 / <b>3</b></div>
<table><tbody id='allResultTableBody'><tr>
  <td>1</td><td>GD-GNT-1</td><td>DS-1</td><td>1</td><td>GNT-2025-001</td><td>16,000,000</td><td>VND</td>
  <td>Nộp thuế thành công</td><td>CTU-88</td><td>25/04/2025 10:00:00</td><td>25/04/2025 10:01:00</td>
  <td>25/04/2025 10:02:00</td><td></td><td></td><td>25/04/2025</td><td>Nộp điện tử</td><td>VCB</td><td>001100</td>
  <td><a onclick='downloadGNT(778899)'>Tải</a></td>
</tr></tbody></table>";
            var (sess, proc, pages, gntRows) = TaxPortalHtmlParser.ParseThueDienTuGiayNopTienTable(gntHtml);
            Assert.Equal("S123", sess);
            Assert.Equal("P456", proc);
            Assert.Equal(3, pages);
            Assert.Single(gntRows);
            Assert.Equal("778899", gntRows[0].CtuId);
            Assert.Equal("Nộp thuế thành công", gntRows[0].TrangThai);
        }

        [Fact]
        public void XmlParsers_ParseFourDeclarationsAndGiayNopTienAccurately()
        {
            var parser = new TaxXmlParserService();

            var gnt = parser.ParseGiayNopTienXml(SampleGntXml);
            Assert.NotNull(gnt);
            Assert.Equal("GNT01", gnt!.MaHieuCtu);
            Assert.Equal("998811", gnt.SoCtu);
            Assert.Equal(16000000m, gnt.ChungTuHdr.TongTien);
            Assert.Equal(2, gnt.RowCtiet.Count);
            Assert.Equal("1701", gnt.RowCtiet[0].MaTieuMuc);

            var gtgt = parser.Parse01GtgtXml(Sample01GtgtXml, "Đã chấp nhận");
            Assert.NotNull(gtgt);
            Assert.Equal("Q1/2025", gtgt!.Header.KyTinhThue);
            Assert.Equal("1701", gtgt.TieuMucHachToan);
            Assert.Equal("10000000", gtgt.ChiTieu["ct40"]);

            var tndn = parser.Parse03TndnXml(Sample03TndnXml, "Đã chấp nhận");
            Assert.NotNull(tndn);
            Assert.Equal("2025", tndn!.Header.KyTinhThue);
            Assert.Equal("6000000", tndn.ChiTieu["ctI"]);

            var kk = parser.Parse05KkTncnXml(Sample05KkTncnXml, "Đã chấp nhận");
            Assert.NotNull(kk);
            Assert.Equal("Q1/2025", kk!.Header.KyTinhThue);
            Assert.Equal("2500000", kk.ChiTieu["ct29"]);

            var qtt = parser.Parse05QttTncnXml(Sample05QttTncnXml, "Đã chấp nhận");
            Assert.NotNull(qtt);
            Assert.Equal("3000000", qtt!.NVuKhauTruThue["ct31"]);
            Assert.Equal("1500000", qtt.NVuQToanThay["ct40"]);
        }

        [Fact]
        public async Task LocalRepository_UpsertFilterAndDeleteTaxDataWorksEndToEnd()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "fdi-tax-repo-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string dbPath = Path.Combine(tempDir, "db.json");
            string tkFile = Path.Combine(tempDir, "tk1.xml");
            string gntFile = Path.Combine(tempDir, "gnt1.xml");
            await File.WriteAllTextAsync(tkFile, Sample01GtgtXml);
            await File.WriteAllTextAsync(gntFile, SampleGntXml);

            try
            {
                var repo = new LocalJsonFdiRepository(dbPath);
                var (ins, upd) = await repo.UpsertToKhaiAsync("0111154196", new[]
                {
                    new ToKhaiMainEntity
                    {
                        ToKhaiId = "TK1", MaGiaoDich = "TK1",
                        ToKhai = "01/GTGT", KyTinhThue = "1/2025",
                        NgayNop = new DateTime(2025, 2, 15), Source = ToKhaiSourceConstants.DichVuCong,
                        TrangThai = "Đã chấp nhận", FileUrl = tkFile
                    },
                    new ToKhaiMainEntity
                    {
                        ToKhaiId = "TK2", MaGiaoDich = "TK2",
                        ToKhai = "01/GTGT", KyTinhThue = "Q1/2025",
                        NgayNop = new DateTime(2025, 4, 20), Source = ToKhaiSourceConstants.DichVuCong,
                        TrangThai = "Đã chấp nhận"
                    }
                });
                Assert.Equal(2, ins);
                Assert.Equal(0, upd);

                // Querying with "-ql" suffix finds declarations saved under base MST
                var viaQl = await repo.QueryToKhaiAsync(new ToKhaiFilter { UserName = "0111154196-ql" });
                Assert.Equal(2, viaQl.Count);

                // Searching KyTinhThue="1/2025" excludes "Q1/2025" (FDI VNe parity)
                var monthOnly = await repo.QueryToKhaiAsync(new ToKhaiFilter
                {
                    UserName = "0111154196", KyTinhThue = "1/2025", Source = ToKhaiSourceConstants.DichVuCong
                });
                Assert.Single(monthOnly);
                Assert.Equal("TK1", monthOnly[0].ToKhaiId);

                await repo.UpsertGiayNopTienAsync("0111154196", new[]
                {
                    new GiayNopTienEntity
                    {
                        MaGiaoDich = "GNT1", SoGnt = "S1", NgayLapGNT = new DateTime(2025, 2, 20),
                        TrangThai = "Nộp thuế thành công", FileUrl = gntFile
                    }
                });

                var (delTk, delGnt, _) = await repo.DeleteTaxDataAsync(
                    "0111154196", "ALL", new DateTime(2025, 2, 1), new DateTime(2025, 2, 28), deleteFiles: true);
                Assert.Equal(1, delTk);
                Assert.Equal(1, delGnt);
                Assert.False(File.Exists(tkFile));
                Assert.False(File.Exists(gntFile));
                Assert.Single(await repo.QueryToKhaiAsync(new ToKhaiFilter { UserName = "0111154196" }));
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Theory]
        [InlineData("401", "Mã xác thực không chính xác", true)]
        [InlineData("999", "Sai captcha", true)]
        [InlineData("401", "Tên đăng nhập hoặc mật khẩu không đúng", false)]
        [InlineData("429", "Quá nhiều yêu cầu", false)]
        public async Task DichVuCongClient_ClassifiesLoginFailures(
            string status, string description, bool captchaWrong)
        {
            var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(new { status, desc = description }), Encoding.UTF8, "application/json")
            });
            using var session = new TaxPortalSession("login-failure", TaxPortalKindConstants.DichVuCong, handler);

            var result = await new DichVuCongPortalClient().LoginAsync(session, "user", "password", "DN", "12345");

            Assert.False(result.Success);
            Assert.Equal(captchaWrong, result.CaptchaWrong);
            Assert.Equal(description, result.Message);
            Assert.False(session.IsAuthenticated);
        }

        [Fact]
        public async Task DichVuCongClient_LoginSyncAndSafeZipExtractionWork()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "fdi-dvc-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string zipB64 = CreateZipBase64(
                ("01_GTGT.xml", Sample01GtgtXml),
                ("../../evil.txt", "should-be-blocked"));

            var handler = new StubHttpHandler(req =>
            {
                string path = req.RequestUri!.AbsolutePath + req.RequestUri.Query;
                if (path.StartsWith("/tthc/login/getCaptcha"))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[] { 1, 2, 3 }) };
                if (path.StartsWith("/tthc/loginLDAP"))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"status\":\"200\",\"desc\":\"OK\"}", Encoding.UTF8, "application/json") };
                if (path.StartsWith("/tthc/login"))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<meta name='csrf-token' content='CSRF-XYZ'>", Encoding.UTF8, "text/html") };
                if (path.StartsWith("/tthc/ho-so/search"))
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(@"<table><tbody><tr>
<td>1</td><td></td><td>MGD01</td><td><span>Khai GTGT</span></td><td>01/GTGT</td><td>Q1/2025</td><td>Chính thức</td><td>0</td><td>1</td><td>CCT</td><td>20/04/2025 10:00</td><td><span class='badge'>Đã chấp nhận</span></td>
</tr></tbody></table>", Encoding.UTF8, "text/html")
                    };
                if (path.StartsWith("/tthc/tchs/thuedientu"))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<table><tbody></tbody></table>", Encoding.UTF8, "text/html") };
                if (path.StartsWith("/tthc/tchs/downloadhoso"))
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(JsonSerializer.Serialize(new { fileName = "01_GTGT.xml", fileType = "zip", content = zipB64 }), Encoding.UTF8, "application/json")
                    };
                if (path.StartsWith("/tthc/tchs/data-tai-lieu-dkem"))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"data\":[]}", Encoding.UTF8, "application/json") };
                if (path.StartsWith("/tthc/tchs/files/detail/MGD01"))
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("<div class='modal-content'><h5 class='modal-title'>Xem thông báo</h5><div class='modal-body'><div class='row'><div class='fw-bold'>TB Tiếp nhận</div><div>20/04/2025</div><a onclick=\"downloadThongBao('TB1')\" data-id='TB1'>dl</a></div></div></div>", Encoding.UTF8, "text/html")
                    };
                if (path.StartsWith("/tthc/tchs/downloadthongbao"))
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(JsonSerializer.Serialize(new { fileName = "TB1.xml", fileType = "xml", content = Convert.ToBase64String(Encoding.UTF8.GetBytes("<tb/>")) }), Encoding.UTF8, "application/json")
                    };

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            try
            {
                using var session = new TaxPortalSession("s1", TaxPortalKindConstants.DichVuCong, handler);
                session.Cookies.Add(new Uri(DichVuCongPortalClient.DefaultBaseUrl), new Cookie("SESSION", "ABC"));

                var client = new DichVuCongPortalClient(retryDelay: TimeSpan.Zero);
                var cap = await client.InitSessionAsync(session);
                Assert.True(cap.Success);
                Assert.Equal("CSRF-XYZ", session.CsrfToken);

                var login = await client.LoginAsync(session, "0111154196", "pwd", "DN", "1234");
                Assert.True(login.Success);

                var (items, warnings, hasError) = await client.FetchDeclarationsAsync(
                    session, "0111154196", "DN", new DateTime(2025, 4, 1), new DateTime(2025, 4, 30), tempDir);
                Assert.False(hasError);
                Assert.Empty(warnings);
                Assert.Single(items);
                Assert.True(File.Exists(items[0].FileUrl));
                Assert.Single(items[0].ThongBao);
                Assert.True(File.Exists(items[0].ThongBao[0].FileUrl));
                // Verify zip-slip entry was blocked
                Assert.False(File.Exists(Path.Combine(tempDir, "evil.txt")));
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public async Task ThueDienTuClient_DetectsWafAndSyncsPaymentVouchers()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "fdi-tdt-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            var handler = new StubHttpHandler(async req =>
            {
                string path = req.RequestUri!.AbsolutePath;
                if (path.EndsWith("EstablishSession"))
                {
                    var resp = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("OK") };
                    resp.Headers.Add("Set-Cookie", "JSESSIONID=0000TESTSESSION:node1; Path=/");
                    return resp;
                }
                if (path.EndsWith("ImageServlet"))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[] { 9, 8, 7 }) };

                if (req.Method == HttpMethod.Get && req.RequestUri.Query.Contains("corpQueryTaxProc"))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<input name='dse_processorId' value='PROC99' />") };

                if (req.Method == HttpMethod.Post)
                {
                    string form = await req.Content!.ReadAsStringAsync();
                    if (form.Contains("corpUserLoginProc") && form.Contains("_verifyCode=WAF"))
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("Your support ID is: 123456") };
                    if (form.Contains("corpUserLoginProc"))
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("Hệ thống đang thực hiện kiểm tra bản cập nhật. Vui lòng chờ trong giây lát.") };
                    if (form.Contains("dse_nextEventName=download"))
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(SampleGntXml, Encoding.UTF8, "application/xml") };
                    if (form.Contains("corpQueryTaxProc"))
                        return new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new StringContent(@"<div>Trang 1 / <b>1</b></div><table><tbody id='allResultTableBody'><tr>
<td>1</td><td>GNT-GD-1</td><td>DS-1</td><td>1</td><td>GNT-2025-001</td><td>16000000</td><td>VND</td>
<td>Nộp thuế thành công</td><td>998811</td><td>25/04/2025 09:00:00</td><td>25/04/2025 09:01:00</td><td>25/04/2025 09:02:00</td>
<td></td><td></td><td>25/04/2025</td><td>Điện tử</td><td>VCB</td><td>123456</td><td><a onclick='downloadGNT(555)'>dl</a></td>
</tr></tbody></table>", Encoding.UTF8, "text/html")
                        };
                }

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            try
            {
                using var session = new TaxPortalSession("tdt1", TaxPortalKindConstants.ThueDienTu, handler);
                session.Cookies.Add(new Uri(ThueDienTuPortalClient.DefaultEnterpriseBaseUrl), new Cookie("JSESSIONID", "0000TESTSESSION:node1"));

                var client = new ThueDienTuPortalClient(downloadRetryDelay: TimeSpan.Zero, throttleDelay: TimeSpan.Zero);
                var cap = await client.InitEnterpriseAsync(session);
                Assert.True(cap.Success);

                var wafLogin = await client.LoginEnterpriseAsync(session, "0111154196", "pwd", "WAF");
                Assert.False(wafLogin.Success);
                Assert.True(wafLogin.IsWafBlocked);

                var okLogin = await client.LoginEnterpriseAsync(session, "0111154196", "pwd", "OK12");
                Assert.True(okLogin.Success);

                var (gnts, warnings, hasError) = await client.FetchPaymentVouchersAsync(
                    session, "0111154196", new DateTime(2025, 4, 1), new DateTime(2025, 4, 30), tempDir);
                Assert.False(hasError);
                Assert.Empty(warnings);
                Assert.Single(gnts);
                Assert.True(File.Exists(gnts[0].FileUrl));
                Assert.Equal("555", gnts[0].CtuId);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public async Task ExportAndParityBot_GenerateAllTwelveSheetsAndVerifyReconciliation()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "fdi-tax-export-test-" + Guid.NewGuid().ToString("N"));
            string srcDir = Path.Combine(tempDir, "src");
            string outDir = Path.Combine(tempDir, "out");
            Directory.CreateDirectory(srcDir);

            try
            {
                string f01 = Path.Combine(srcDir, "01.xml");
                string f03 = Path.Combine(srcDir, "03.xml");
                string f05kk = Path.Combine(srcDir, "05kk.xml");
                string f05qtt = Path.Combine(srcDir, "05qtt.xml");
                string fgnt = Path.Combine(srcDir, "gnt.xml");

                await File.WriteAllTextAsync(f01, Sample01GtgtXml);
                await File.WriteAllTextAsync(f03, Sample03TndnXml);
                await File.WriteAllTextAsync(f05kk, Sample05KkTncnXml);
                await File.WriteAllTextAsync(f05qtt, Sample05QttTncnXml);
                await File.WriteAllTextAsync(fgnt, SampleGntXml);

                var declarations = new List<ToKhaiMainEntity>
                {
                    new() { ToKhaiId = "TK01", MaGiaoDich = "TK01", ToKhai = "01/GTGT - TỜ KHAI THUẾ GIÁ TRỊ GIA TĂNG (TT80/2021)", KyTinhThue = "Q1/2025", LoaiToKhai = "Chính thức", LanNop = "1", LanBoSung = "0", NgayNop = new DateTime(2025, 4, 20), TrangThai = "Cơ quan thuế chấp nhận hồ sơ khai thuế điện tử của NNT", FileUrl = f01, Source = ToKhaiSourceConstants.DichVuCong },
                    new() { ToKhaiId = "TK03", MaGiaoDich = "TK03", ToKhai = "Tờ khai quyết toán thuế TNDN (TT80/2021)", KyTinhThue = "2025", LoaiToKhai = "Chính thức", LanNop = "1", LanBoSung = "0", NgayNop = new DateTime(2026, 3, 28), TrangThai = "Đã chấp nhận", FileUrl = f03, Source = ToKhaiSourceConstants.DichVuCong },
                    new() { ToKhaiId = "TK05KK", MaGiaoDich = "TK05KK", ToKhai = "Tờ khai khấu trừ thuế thu nhập cá nhân (TT80)", KyTinhThue = "Q1/2025", LoaiToKhai = "Chính thức", LanNop = "1", LanBoSung = "0", NgayNop = new DateTime(2025, 4, 20), TrangThai = "Đã chấp nhận", FileUrl = f05kk, Source = ToKhaiSourceConstants.DichVuCong },
                    new() { ToKhaiId = "TK05QTT", MaGiaoDich = "TK05QTT", ToKhai = "TỜ KHAI QUYẾT TOÁN THUẾ THU NHẬP CÁ NHÂN (TT80/2021)", KyTinhThue = "2025", LoaiToKhai = "Chính thức", LanNop = "1", LanBoSung = "0", NgayNop = new DateTime(2026, 3, 28), TrangThai = "Đã chấp nhận", FileUrl = f05qtt, Source = ToKhaiSourceConstants.DichVuCong }
                };

                var gnts = new List<GiayNopTienEntity>
                {
                    new() { MaGiaoDich = "GNT01", SoGnt = "GNT-2025-001", SoTien = "16000000", TrangThai = "Nộp thuế thành công", NgayLapGNT = new DateTime(2025, 4, 25), NgayGuiGNT = "25/04/2025 10:00:00", NgayNopThue = "25/04/2025 10:05:00", HinhThucNop = "Điện tử", FileUrl = fgnt }
                };

                var res = new FdiTaxExportService().ExportPackage(
                    "0111154196", ToKhaiSourceConstants.DichVuCong,
                    new DateTime(2025, 1, 1), new DateTime(2026, 4, 1),
                    declarations, gnts, outDir);

                Assert.True(File.Exists(res.ExcelFile));
                Assert.Equal(4, res.CopiedToKhaiFiles);
                Assert.Equal(1, res.CopiedGntFiles);
                Assert.Empty(res.Warnings);

                using var wb = new XLWorkbook(res.ExcelFile);
                string[] expectedSheets =
                {
                    "Tổng quát Tờ Khai", "Tổng quát Giấy Nộp Tiền", "ChiTietGiayNopTien",
                    "ToKhai01GTGT", "Đối_soát_01GTGT", "ToKhai03TNDN", "Đối_soát_03TNDN",
                    "ToKhai05KKTNCN", "ToKhai05QTTTNCN", "Đối_soát_05QTT_TNCN",
                    "GiayNopTien", "Đối_soát_tổng_hợp_kỳ"
                };
                foreach (var sheetName in expectedSheets)
                    Assert.True(wb.Worksheets.Contains(sheetName), $"Missing worksheet: {sheetName}");

                var gtgtWs = wb.Worksheet("ToKhai01GTGT");
                Assert.Equal("Times New Roman", gtgtWs.Cell(2, 1).Style.Font.FontName);
                Assert.True(gtgtWs.Cell(2, 28).Style.Alignment.WrapText);
                Assert.True(gtgtWs.Row(2).Height > 50); // long ct40b header wraps cleanly without clipping
                Assert.Equal(10000000m, gtgtWs.Cell(3, 29).GetValue<decimal>());

                var recon01Ws = wb.Worksheet("Đối_soát_01GTGT");
                Assert.True(recon01Ws.Cell(1, 1).Style.Alignment.WrapText);
                Assert.True(recon01Ws.Row(1).Height > 50);

                Assert.Equal(
                    "Chỉ tiêu A1 (Tổng lợi nhuận kế toán trước thuế thu nhập doanh nghiệp)",
                    wb.Worksheet("ToKhai03TNDN").Cell(2, 7).GetString());
                Assert.Equal(
                    "Chỉ tiêu I2 (Thuế TNDN còn phải nộp của hoạt động chuyển nhượng BĐS)",
                    wb.Worksheet("Đối_soát_03TNDN").Cell(1, 69).GetString());
                Assert.Equal(
                    "Chỉ tiêu 24 (Tổng thu nhập chịu thuế từ tiền phí mua bảo hiểm nhân thọ, bảo hiểm không bắt buộc khác của doanh nghiệp bảo hiểm không thành lập tại Việt Nam cho người lao động)",
                    wb.Worksheet("ToKhai05KKTNCN").Cell(2, 16).GetString());
                Assert.Equal(
                    "Chỉ tiêu 16 (Tổng số người lao động)",
                    wb.Worksheet("ToKhai05QTTTNCN").Cell(2, 8).GetString());
                Assert.Equal(
                    "Chỉ tiêu 41 (Tổng số thuế thu nhập cá nhân đã nộp thừa)",
                    wb.Worksheet("Đối_soát_05QTT_TNCN").Cell(1, 33).GetString());

                var reconWs = wb.Worksheet("Đối_soát_tổng_hợp_kỳ");
                // Row 3: 01_GTGT Q1/2025 -> payable 10,000,000, paid 10,000,000 -> diff 0 -> Khớp
                Assert.Equal("01_GTGT", reconWs.Cell(3, 2).GetString());
                Assert.Equal("Khớp", reconWs.Cell(3, 7).GetString());
                // Row 5: 05_QTT 2025 -> payable 1,500,000, paid 0 -> Còn phải nộp
                Assert.Equal("05_QTT", reconWs.Cell(5, 2).GetString());
                Assert.Equal("Còn phải nộp", reconWs.Cell(5, 7).GetString());

                // Parity Bot check
                var parityOk = FdiParityBot.CompareTaxDocuments("0111154196", declarations, declarations, gnts, gnts);
                Assert.True(parityOk.IsFullParity);
                Assert.Equal(4, parityOk.MatchedToKhaiCount);
                Assert.Equal(1, parityOk.MatchedGntCount);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public async Task ThueDienTuClient_EnterpriseDeclarationsAndSystemRetryWork()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "fdi-tdt-tk-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            int xmlAttempts = 0;

            var handler = new StubHttpHandler(async req =>
            {
                string q = req.RequestUri!.Query;
                if (req.Method == HttpMethod.Get && q.Contains("traCuuToKhaiProc") && q.Contains("dse_nextEventName=start"))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<input name='dse_processorId' value='TKPROC1' />") };

                if (req.Method == HttpMethod.Get && q.Contains("dse_nextEventName=downTkhai"))
                {
                    xmlAttempts++;
                    if (xmlAttempts == 1)
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<title>Lỗi hệ thống!</title>", Encoding.UTF8, "text/html") };
                    var xmlResp = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Sample01GtgtXml, Encoding.UTF8, "application/xml") };
                    xmlResp.Content.Headers.ContentDisposition = new System.Net.Http.Headers.ContentDispositionHeaderValue("attachment") { FileName = "\"tokhai.xml\"" };
                    return xmlResp;
                }

                if (req.Method == HttpMethod.Get && q.Contains("dse_nextEventName=download"))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<tb/>", Encoding.UTF8, "application/xml") };

                if (req.Method == HttpMethod.Post)
                {
                    string form = await req.Content!.ReadAsStringAsync();
                    if (form.Contains("dsTBaoViewPage"))
                        return new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new StringContent(@"<table id='tbl_tracuu'><tbody><tr>
<td>1</td><td><a onclick=""downloadFile('TB99')"">TB-99</a></td><td>Chấp nhận</td><td>20/04/2025</td><td>TCT</td>
</tr></tbody></table>", Encoding.UTF8, "text/html")
                        };

                    if (form.Contains("viewTraCuuTkhai"))
                        return new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new StringContent(@"<table><tbody id='allResultTableBody'><tr>
<td>1</td><td>GD-TDT-1</td><td>01/GTGT - TỜ KHAI THUẾ GIÁ TRỊ GIA TĂNG (TT80/2021)</td><td>Q1/2025</td><td>Chính thức</td><td>1</td><td>0</td><td>20/04/2025 11:00:00</td><td></td><td>CCT</td><td>Cơ quan thuế chấp nhận hồ sơ khai thuế điện tử của NNT</td>
<td><a onclick=""downloadTkhai('TK99')"">XML</a></td>
</tr></tbody></table>", Encoding.UTF8, "text/html")
                        };
                }

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            try
            {
                using var session = new TaxPortalSession("tdt-tk", TaxPortalKindConstants.ThueDienTu, handler);
                session.Cookies.Add(new Uri(ThueDienTuPortalClient.DefaultEnterpriseBaseUrl), new Cookie("JSESSIONID", "0000SESS99:n1"));
                var client = new ThueDienTuPortalClient(downloadRetryDelay: TimeSpan.Zero, throttleDelay: TimeSpan.Zero);

                var (items, warnings, hasError) = await client.FetchEnterpriseDeclarationsAsync(
                    session, "0111154196", new DateTime(2025, 4, 1), new DateTime(2025, 4, 30), tempDir);

                Assert.False(hasError);
                Assert.Empty(warnings);
                Assert.Equal(2, xmlAttempts); // retried once after "Lỗi hệ thống!"
                Assert.Single(items);
                Assert.Equal(ToKhaiSourceConstants.ThueDienTu, items[0].Source);
                Assert.True(File.Exists(items[0].FileUrl));
                Assert.Single(items[0].ThongBao);
                Assert.True(File.Exists(items[0].ThongBao[0].FileUrl));
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }
    }
}
