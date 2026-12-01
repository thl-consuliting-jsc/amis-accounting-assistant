using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FdiEInvoice.Core.Services;
using Xunit;

namespace FdiEInvoice.Tests
{
    public class ParserAndMappingTests
    {
        private class StubHttpHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
            public List<string> RequestedUrls { get; } = new();

            public StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
            {
                _responder = responder;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                RequestedUrls.Add(request.RequestUri?.ToString() ?? "");
                return Task.FromResult(_responder(request));
            }
        }

        [Fact]
        public void ParseSingleXml_Nd123AndTaxFallback_MapsRawSellerBuyerAndItemsAccurately()
        {
            const string xml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<HDon>
  <DLHDon>
    <TTChung>
      <KHMSHDon>1</KHMSHDon>
      <KHHDon>C26TND</KHHDon>
      <SHDon>0000089</SHDon>
      <NLap>2026-10-29</NLap>
      <HTTToan>TM/CK</HTTToan>
    </TTChung>
    <NDHDon>
      <NBan>
        <Ten>CÔNG TY CỔ PHẦN ZFUND</Ten>
        <MST>0111154196</MST>
        <DChi>Tầng 2, tòa nhà HHN01, Hà Nội</DChi>
      </NBan>
      <NMua>
        <Ten>Chu Hải Đăng</Ten>
        <MST>001086046528</MST>
        <DChi>Hà Nội</DChi>
      </NMua>
      <DSHHDVu>
        <HHDVu>
          <STT>1</STT>
          <TChat>1</TChat>
          <MHHDVu>DV01</MHHDVu>
          <THHDVu>Dịch vụ tư vấn đầu tư</THHDVu>
          <DVTinh>Gói</DVTinh>
          <SLuong>1</SLuong>
          <DGia>10000000</DGia>
          <ThTien>10000000</ThTien>
          <TSuat>10%</TSuat>
        </HHDVu>
        <HHDVu>
          <STT>2</STT>
          <TChat>4</TChat>
          <THHDVu>Ghi chú hợp đồng số 01</THHDVu>
          <ThTien>0</ThTien>
        </HHDVu>
      </DSHHDVu>
      <TToan>
        <TgTCThue>10000000</TgTCThue>
        <TgTThue>1000000</TgTThue>
        <TgTTTBSo>11000000</TgTTTBSo>
      </TToan>
    </NDHDon>
  </DLHDon>
  <MCCQT>00038A912345</MCCQT>
</HDon>";

            var parser = new XmlInvoiceParser();
            using var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            var inv = parser.ParseSingleXml(ms, "0111154196");

            Assert.NotNull(inv);
            Assert.Equal("SOLD", inv!.InvoiceType);
            Assert.Equal(1, inv.Khmshdon);
            Assert.Equal("C26TND", inv.Khhdon);
            Assert.Equal(89, inv.Shdon);
            Assert.Equal("0111154196", inv.Nbmst);
            Assert.Equal("001086046528", inv.Nmmst);
            Assert.Equal(10000000, inv.Tgtcthue);
            Assert.Equal(1000000, inv.Tgtthue);
            Assert.Equal(11000000, inv.Tgtttbso);
            Assert.Equal(2, inv.Lines.Count);
            Assert.Equal(1000000, inv.Lines[0].Tthue);
            Assert.Equal(0, inv.Lines[1].Tthue);
        }

        [Fact]
        public void ParseFromStream_ZipArchive_ExtractsAllContainedXmls()
        {
            const string sampleXml = @"<HDon><DLHDon><TTChung><KHMSHDon>1</KHMSHDon><KHHDon>C26TYZ</KHHDon><SHDon>35</SHDon><NLap>2026-10-30</NLap></TTChung><NDHDon><NBan><MST>0111491628</MST><Ten>CÔNG TY CỔ PHẦN THL CONSULTING</Ten></NBan><NMua><MST>0111154196</MST><Ten>CÔNG TY CỔ PHẦN ZFUND</Ten></NMua><TToan><TgTCThue>7000000</TgTCThue><TgTThue>560000</TgTThue><TgTTTBSo>7560000</TgTTTBSo></TToan></NDHDon></DLHDon></HDon>";

            using var zipMs = new MemoryStream();
            using (var zip = new ZipArchive(zipMs, ZipArchiveMode.Create, leaveOpen: true))
            {
                var entry = zip.CreateEntry("hd35.xml");
                using var es = entry.Open();
                es.Write(Encoding.UTF8.GetBytes(sampleXml));
            }
            zipMs.Position = 0;

            var parser = new XmlInvoiceParser();
            var list = parser.ParseFromStream(zipMs, "batch.zip", "0111154196");

            Assert.Single(list);
            Assert.Equal("PURCHASE", list[0].InvoiceType);
            Assert.Equal("C26TYZ", list[0].Khhdon);
            Assert.Equal(35, list[0].Shdon);
            Assert.Equal("0111491628", list[0].Nbmst);
            Assert.Equal(7000000, list[0].Tgtcthue);
        }

        [Fact]
        public async Task FetchInvoicesAsync_SoldInvoice_SendsSellerNbmstToDetailEndpointAndChunksByMonth()
        {
            var handler = new StubHttpHandler(req =>
            {
                string url = req.RequestUri!.ToString();
                if (url.Contains("/query/invoices/sold?"))
                {
                    string json = url.Contains("state=")
                        ? "{\"datas\":[]}"
                        : "{\"state\":\"next_p2\",\"datas\":[{\"id\":\"uuid-row-89\",\"nbmst\":\"0111154196\",\"nbten\":\"ZFUND\",\"nmmst\":\"1201689310\",\"nmten\":\"COROCHTI\",\"khmshdon\":1,\"khhdon\":\"C26TND\",\"shdon\":90,\"tdlap\":\"2026-10-31T10:00:00\",\"tthai\":1,\"ttxly\":5,\"tgtcthue\":5000000,\"tgtthue\":500000,\"tgtttbso\":5500000}]}";

                    if (url.Contains("state=next_p2"))
                        json = "{\"datas\":[]}";

                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(json, Encoding.UTF8, "application/json")
                    };
                }

                if (url.Contains("/query/invoices/detail?"))
                {
                    const string detailJson = "{\"hdhhdvu\":[{\"stt\":1,\"tchat\":1,\"ten\":\"Dịch vụ\",\"sluong\":1,\"dgia\":5000000,\"thtien\":5000000,\"ltsuat\":\"10%\",\"tthue\":500000}]}";
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(detailJson, Encoding.UTF8, "application/json")
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"datas\":[]}", Encoding.UTF8, "application/json")
                };
            });

            var http = new HttpClient(handler);
            var client = new GdtPortalClient(http, new XmlInvoiceParser());

            // 45 ngày -> 3 lượt, không lượt nào vượt sang tháng kế tiếp.
            var (invoices, _) = await client.FetchInvoicesAsync(
                "fake-jwt-token",
                "0111154196",
                new DateTime(2026, 10, 1),
                new DateTime(2026, 11, 14),
                "SOLD",
                includeLineDetails: true,
                downloadXml: false,
                storageDir: null);

            Assert.Contains(handler.RequestedUrls, u => Uri.UnescapeDataString(u).Contains("01/10/2026") && Uri.UnescapeDataString(u).Contains("30/10/2026"));
            Assert.Contains(handler.RequestedUrls, u => Uri.UnescapeDataString(u).Contains("31/10/2026T00:00:00") && Uri.UnescapeDataString(u).Contains("31/10/2026T23:59:59"));
            Assert.Contains(handler.RequestedUrls, u => Uri.UnescapeDataString(u).Contains("01/11/2026") && Uri.UnescapeDataString(u).Contains("14/11/2026"));

            // Đảm bảo /detail cho HĐ bán ra truyền ĐÚNG nbmst=0111154196 (KHÔNG phải nmmst=1201689310!)
            var detailCall = handler.RequestedUrls.FirstOrDefault(u => u.Contains("/query/invoices/detail?"));
            Assert.NotNull(detailCall);
            Assert.Contains("nbmst=0111154196", detailCall!);
            Assert.DoesNotContain("nbmst=1201689310", detailCall!);

            Assert.True(invoices.Count >= 1);
            Assert.Single(invoices[0].Lines);
        }

        [Fact]
        public void ParseSingleXml_RealInvoice90Xml_ExtractsExactFieldsAndRendersStandardTemplate()
        {
            string xmlPath = @"C:\Users\ADMIN\.gemini\antigravity\brain\b7fdd039-b617-4d4a-b736-fc6f62e378f2\.user_uploaded\media_1796028140045_ecbfa458.xml";
            if (!File.Exists(xmlPath)) return;

            var parser = new XmlInvoiceParser();
            using var fs = File.OpenRead(xmlPath);
            var inv = parser.ParseSingleXml(fs, "0111154196");

            Assert.NotNull(inv);
            Assert.Equal(1, inv!.Khmshdon);
            Assert.Equal("C26TND", inv.Khhdon);
            Assert.Equal(90, inv.Shdon);
            Assert.Equal("004DFDCC4C1DD7474C8C777797F4191579", inv.Mhdon);
            Assert.Equal("0111154196", inv.Nbmst);
            Assert.Equal("CÔNG TY CỔ PHẦN ZFUND", inv.Nbten);
            Assert.Equal("1201689310", inv.Nmmst);
            Assert.Equal("CÔNG TY CỔ PHẦN COROCHTI", inv.Nmten);
            Assert.Equal(5095890, inv.Tgtcthue);
            Assert.Equal(0, inv.Tgtthue);
            Assert.Equal(5095890, inv.Tgtttbso);
            Assert.Equal("Năm triệu không trăm chín mươi lăm nghìn tám trăm chín mươi đồng chẵn", inv.Tgtttbchu);
            Assert.Single(inv.Lines);
            Assert.Equal("KCT", inv.Lines[0].Ltsuat);
            Assert.Equal("Lãi vay tháng 10/2026 theo hợp đồng số 0106/2026/HĐVV/ZFUND-COROCHTI ký ngày 01 tháng 06 năm 2026", inv.Lines[0].Ten);

            var render = new ExcelAndRenderService();
            string htmlStandard = render.RenderInvoiceHtml(inv, useStandardFdiTemplate: true);
            Assert.Contains("Signature Valid", htmlStandard);
            Assert.Contains("00000090", htmlStandard);
            Assert.Contains("1C26TND", htmlStandard);
            Assert.Contains("004DFDCC4C1DD7474C8C777797F4191579", htmlStandard);
            Assert.Contains("CÔNG TY CỔ PHẦN ZFUND", htmlStandard);
            Assert.Contains("CÔNG TY CỔ PHẦN COROCHTI", htmlStandard);

            string htmlGdt = render.RenderInvoiceHtml(inv, useStandardFdiTemplate: false);
            Assert.Contains("004DFDCC4C1DD7474C8C777797F4191579", htmlGdt);
            Assert.Contains("C26TND", htmlGdt);
        }
    }
}
