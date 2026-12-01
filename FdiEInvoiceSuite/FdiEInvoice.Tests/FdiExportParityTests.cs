using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using ClosedXML.Excel;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using PdfSharpCore.Pdf;
using PdfSharpCore.Pdf.IO;
using Xunit;

namespace FdiEInvoice.Tests;

public class FdiExportParityTests
{
    [Fact]
    public void HtmlExport_FillsFdiTemplateWithoutLeavingVariables()
    {
        var invoice = Invoice("0111154196", "SOLD", 91, new DateTime(2026, 11, 4));
        invoice.Nbten = "Công ty A & B";
        invoice.Nmten = "Khách hàng";
        invoice.Hdhhdvu[0].Ltsuat = "KCT";
        invoice.Tthai = 2;
        invoice.Shdgoc = 112;
        invoice.RelativeInvoices.Add(new FdiRelativeInvoiceRefDto
        {
            Shdon = 112, Tdlap = new DateTime(2026, 8, 31)
        });
        string html = FdiInvoiceHtmlRenderer.RenderInvoiceHtml(invoice);
        Assert.Contains("Công ty A &amp; B", html);
        Assert.Contains("Ngày 04 tháng 11 năm 2026", html);
        Assert.Contains("31/08/2026", html);
        Assert.Contains("Dịch vụ", html);
        Assert.Contains("class=\"main-page\"", html);
        Assert.DoesNotContain("{{", html);
    }

    [Fact]
    public void XmlParser_ReadsRelatedInvoiceTagsUsedByFdiProvider()
    {
        const string xml = "<HDon><DLHDon><TTChung><KHMSHDon>1</KHMSHDon><KHHDon>C26TCR</KHHDon>" +
            "<SHDon>145</SHDon><NLap>2026-11-30</NLap><TTHDLQuan><TCHDon>1</TCHDon>" +
            "<KHMSHDCLQuan>1</KHMSHDCLQuan><KHHDCLQuan>C26TCR</KHHDCLQuan>" +
            "<SHDCLQuan>112</SHDCLQuan><NLHDCLQuan>2026-08-31</NLHDCLQuan></TTHDLQuan>" +
            "</TTChung><NDHDon><NBan><MST>1201689310</MST></NBan>" +
            "<NMua><MST>0111154196</MST></NMua></NDHDon></DLHDon></HDon>";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        var parsed = new XmlInvoiceParser().ParseSingleXml(stream, "0111154196", "PURCHASE");
        Assert.NotNull(parsed);
        Assert.Equal(2, parsed.Tthai);
        Assert.Equal(112, parsed.Shdgoc);
        Assert.Equal(new DateTime(2026, 8, 31), parsed.RelativeInvoices[0].Tdlap);
    }

    [Fact]
    public void ExportOrder_FollowsSourceImportOrderForInvoicesOnSameDay()
    {
        var first = Invoice("0111154196", "SOLD", 93, new DateTime(2026, 11, 30));
        first.CreatedAt = new DateTime(2026, 11, 30, 10, 0, 0);
        var second = Invoice("0111154196", "SOLD", 92, new DateTime(2026, 11, 30));
        second.CreatedAt = new DateTime(2026, 11, 30, 10, 1, 0);
        var prepared = FdiExportPreparation.Prepare(new[] { second, first }, "0111154196",
            "SOLD", new DateTime(2026, 11, 1), new DateTime(2026, 11, 30));
        Assert.Equal(new[] { 93, 92 }, prepared.Select(x => x.Shdon));
    }

    [Fact]
    public void XmlParser_UsesMisaInvoiceIdAsLookupCode()
    {
        const string xml = "<HDon><DLHDon Id=\"A9FGHZD_AP5G\"><TTChung>" +
            "<KHMSHDon>1</KHMSHDon><KHHDon>C26TYZ</KHHDon><SHDon>43</SHDon>" +
            "<NLap>2026-11-30</NLap><MSTTCGP>0101243150</MSTTCGP></TTChung>" +
            "<NDHDon><NBan><MST>0111491628</MST></NBan><NMua><MST>0111154196</MST>" +
            "</NMua></NDHDon></DLHDon></HDon>";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        var parsed = new XmlInvoiceParser().ParseSingleXml(stream, "0111154196", "PURCHASE");
        Assert.NotNull(parsed);
        Assert.Equal("https://www.meinvoice.vn/tra-cuu", parsed.TraCuuUrl);
        Assert.Equal("A9FGHZD_AP5G", parsed.TraCuuKey);
    }

    [Fact]
    public async Task MissingXml_CanBeRecoveredFromTaxPortalExport()
    {
        const string xml = "<HDon><DLHDon><TTChung><KHMSHDon>1</KHMSHDon>" +
            "<KHHDon>C26TCR</KHHDon><SHDon>146</SHDon><NLap>2026-11-30</NLap>" +
            "</TTChung><NDHDon><NBan><MST>1201689310</MST></NBan>" +
            "<NMua><MST>0111154196</MST></NMua></NDHDon></DLHDon></HDon>";
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = zip.CreateEntry("invoice.xml").Open())
        using (var writer = new StreamWriter(entry, Encoding.UTF8))
            writer.Write(xml);
        string folder = Path.Combine(Path.GetTempPath(), "fdi-recover-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var http = new HttpClient(new FixedZipHandler(bytes.ToArray()));
            var client = new GdtPortalClient(http, new XmlInvoiceParser());
            var invoice = Invoice("0111154196", "PURCHASE", 146, new DateTime(2026, 11, 30));
            invoice.Khhdon = "C26TCR";
            invoice.Nbmst = "1201689310";
            Assert.True(await client.DownloadOriginalXmlAsync("test-token", invoice, folder));
            Assert.True(File.Exists(invoice.SourceXmlPath));
            Assert.Equal("1_C26TCR_146.xml", invoice.FileName);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    private sealed class FixedZipHandler(byte[] data) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            System.Threading.CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(data)
            });
    }

    [Fact]
    public void MergedPdf_OnlyContainsInvoicesInCurrentExport()
    {
        string root = Path.Combine(Path.GetTempPath(), "fdi-pdf-period-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string previous = Path.Combine(root, "previous.pdf");
            string current = Path.Combine(root, "current.pdf");
            foreach (string path in new[] { previous, current })
            {
                using var pdf = new PdfDocument();
                pdf.AddPage();
                pdf.Save(path);
            }
            string? merged = FdiPdfBatchService.MergeFolderPdfs(root, "0.Tat_ca_hoa_don.pdf", new[] { current });
            Assert.NotNull(merged);
            using var output = PdfReader.Open(merged, PdfDocumentOpenMode.Import);
            Assert.Equal(2, output.PageCount); // One invoice and one duplex blank page.
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
    [Fact]
    public async Task Export_UsesFdiOrderAndOriginalXmlMetadata_AndFiltersCompanyAndDates()
    {
        const string mst = "0111154196";
        const string xml = """
            <HDon><DLHDon><TTChung><KHMSHDon>1</KHMSHDon><KHHDon>C26TND</KHHDon>
            <SHDon>90</SHDon><NLap>2026-10-31</NLap><HTTToan>TM/CK</HTTToan>
            <MSTTCGP>0106870211</MSTTCGP><TTKhac><TTin><TTruong>Mã tra cứu</TTruong>
            <DLieu>0SQY1K3KMRFR</DLieu></TTin></TTKhac></TTChung><NDHDon>
            <NBan><MST>0111154196</MST></NBan><NMua><MST>1201689310</MST></NMua>
            <DSHHDVu><HHDVu><STT>1</STT><TChat>1</TChat><THHDVu>Dịch vụ</THHDVu>
            <ThTien>100</ThTien><TSuat>KCT</TSuat></HHDVu></DSHHDVu>
            </NDHDon></DLHDon><DSCKS><NBan><SigningTime>2026-10-31T10:00:00</SigningTime></NBan>
            <CQT><SigningTime>2026-10-31T10:01:00</SigningTime></CQT></DSCKS></HDon>
            """;
        string root = Path.Combine(Path.GetTempPath(), "fdi-parity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string source = Path.Combine(root, "1_C26TND_90.xml");
            File.WriteAllText(source, xml, Encoding.UTF8);
            var sold90 = Invoice(mst, "SOLD", 90, new DateTime(2026, 10, 31));
            sold90.FileName = Path.GetFileName(source);
            sold90.FolderUrl = root;
            sold90.Nbmst = mst;
            sold90.Hdhhdvu[0].Ltsuat = "KCT";
            sold90.Hdhhdvu[0].Tsuat = 0;
            sold90.Hdhhdvu[0].Tlckhau = 0;
            sold90.Hdhhdvu[0].Stckhau = 0;
            sold90.Tgtphi = 0;
            sold90.Ttcktmai = 0;
            var sold91 = Invoice(mst, "SOLD", 91, new DateTime(2026, 11, 4));
            var outside = Invoice("9999999999", "SOLD", 92, new DateTime(2026, 11, 5));
            var before = Invoice(mst, "SOLD", 89, new DateTime(2026, 10, 29));
            var purchase = Invoice(mst, "PURCHASE", 138, new DateTime(2026, 10, 31));
            purchase.Nbmst = "1201689310";

            var result = await new FdiExportPipelineService().ExecuteFullExportAsync(
                mst, "ALL", new DateTime(2026, 10, 31), new DateTime(2026, 11, 30),
                root, false, true, false,
                new List<FdiInvoiceDto> { purchase },
                new List<FdiInvoiceDto> { sold91, outside, before, sold90 });

            Assert.Equal(4, result.ExcelFiles.Count);
            using var summary = new XLWorkbook(Path.Combine(result.CompanyDir,
                "0111154196_HDCTBanRa 31-10-2026_30-11-2026.xlsx"));
            var sum = summary.Worksheet("Danh sách hóa đơn");
            Assert.Equal(90, sum.Cell("D7").GetValue<int>());
            Assert.Equal(91, sum.Cell("D8").GetValue<int>());
            Assert.True(sum.Cell("D9").IsEmpty());
            Assert.Equal("https://tracuuhoadon.vietinvoice.vn/", sum.Cell("S7").GetString());
            Assert.Equal("0SQY1K3KMRFR", sum.Cell("T7").GetString());
            Assert.Equal("2026-10-31_1_90_0111154196", sum.Cell("V7").GetString());
            Assert.True(sum.Cell("M7").IsEmpty());
            Assert.True(sum.Cell("N7").IsEmpty());

            using var detail = new XLWorkbook(Path.Combine(result.CompanyDir,
                "Chi_tiet_HD_ban_ra_theo_tung_san_pham_31-10-2026_30-11-2026.xlsx"));
            var row = detail.Worksheet("Invoices");
            Assert.Equal("KCT", row.Cell("R3").GetString());
            Assert.Equal("TM/CK", row.Cell("AH3").GetString());
            Assert.Equal("31/10/2026", row.Cell("AT3").GetString());
            Assert.True(row.Cell("Q3").IsEmpty());
            Assert.True(row.Cell("Y3").IsEmpty());
            Assert.Equal("2026-10-31_1_90_0111154196", row.Cell("AD3").GetString());
            Assert.True(File.Exists(Path.Combine(result.CompanyDir, "sold", "xml",
                "2026-10-31_1_90_0111154196.xml")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static FdiInvoiceDto Invoice(string company, string type, int number, DateTime date) => new()
    {
        CompanyTaxCode = company,
        InvoiceType = type,
        Khmshdon = 1,
        Khhdon = "C26TND",
        Shdon = number,
        Tdlap = date,
        Nbmst = company,
        Nmmst = company,
        Tgtcthue = 100,
        Tgtthue = 0,
        Tgtttbso = 100,
        Hdhhdvu = new List<FdiInvoiceItemDto>
        {
            new() { Stt = 1, Tchat = 1, Ten = "Dịch vụ", Thtien = 100, Tthue = 0 }
        }
    };
}
