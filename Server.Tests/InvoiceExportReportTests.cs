using System.Text.Json;
using AmisAssistant.Server.Controllers.Invoicing;
using ClosedXML.Excel;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Server.Tests;

public sealed class InvoiceExportReportTests
{
    private const string Mst = "0000000027";
    private static readonly DateTime Date = new(2026, 1, 11);

    private static FdiInvoiceDto Purchase(string symbol) => new()
    {
        Id = symbol, CompanyTaxCode = Mst, InvoiceType = "PURCHASE", Khhdon = symbol, Shdon = 45,
        Nbmst = "0000000028", Nmmst = Mst, Tdlap = Date, Ttcktmai = 0, Tgtphi = 0,
        Hdhhdvu = [new() { Ten = "Dịch vụ", Thtien = 500, Stckhau = 0 }]
    };

    [Fact]
    public async Task MissingXmlDoesNotHideSuccessfulHtmlAndDuplicateNumbersKeepBothAttachments()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var result = await new FdiExportPipelineService().ExecuteFullExportAsync(
                Mst, "ALL", Date, Date, temp.FullName, true, true, false,
                [Purchase("C26TAA"), Purchase("C26TBB")], []);
            Assert.Equal(4, result.ExcelFiles.Count);
            Assert.Equal(2, Directory.GetFiles(result.CompanyDir, "*.html", SearchOption.AllDirectories).Length);
            Assert.Equal(2, result.Assets.Single(x => x.Format == "XML").Missing);
            Assert.Equal(0, result.Assets.Single(x => x.Format == "HTML").Missing);
            Assert.DoesNotContain(result.Assets, x => x.Format == "PDF");
            Assert.Equal(2, result.Warnings.Count(x => x.Contains("XML")));
            Assert.Equal(2, result.Warnings.Count(x => x.StartsWith("Thiếu XML gốc")));
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public async Task FallbackXmlMustMatchTheCompanyEvenWhenItsFilenameMatches()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var invoice = Purchase("C26TAA");
            invoice.FolderUrl = temp.FullName;
            var key = FdiInvoiceHtmlRenderer.BuildCanonicalFileName(invoice);
            var source = Path.Combine(temp.FullName, key + ".xml");
            const string xml = """
                <HDon><DLHDon><TTChung><KHMSHDon>1</KHMSHDon><KHHDon>C26TAA</KHHDon>
                <SHDon>45</SHDon><NLap>2026-01-11</NLap></TTChung><NDHDon>
                <NBan><MST>0000000028</MST></NBan><NMua><MST>0000000029</MST></NMua>
                </NDHDon></DLHDon></HDon>
                """;
            var pipeline = new FdiExportPipelineService();
            Task<ExportPipelineResult> Export() => pipeline.ExecuteFullExportAsync(
                Mst, "PURCHASE", Date, Date, temp.FullName, false, true, false, [invoice], []);
            await File.WriteAllTextAsync(source, xml);
            var mismatch = await Export();
            Assert.Equal(1, Assert.Single(mismatch.Assets).Missing);
            Assert.Empty(Directory.GetFiles(mismatch.CompanyDir, "*.xml", SearchOption.AllDirectories));
            await File.WriteAllTextAsync(source, xml.Replace("0000000029", Mst));
            Assert.Equal(1, Assert.Single((await Export()).Assets).Included);
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public void ParityComparesLineContentAndDoesNotMergeSuppliersOrLoseDuplicates()
    {
        static FdiInvoiceEntity Row(string seller, double quantity) => new()
        {
            InvoiceType = "PURCHASE", CompanyTaxCode = Mst, Nbmst = seller, Khhdon = "C26TAA", Shdon = 45,
            Lines = [new() { Stt = 1, Ten = "Dịch vụ", Sluong = quantity }]
        };
        var report = FdiParityBot.CompareInvoices(Mst, [Row("A", 1), Row("B", 1)],
            [Row("B", 1), Row("A", 1.05), Row("B", 1)]);
        Assert.False(report.IsFullParity);
        Assert.Equal(1, report.MatchedInvoices);
        Assert.Contains(report.Differences, x => x.InvoiceKey.Contains("|A|") && x.Field == "lines[1].sluong");
        Assert.Contains(report.Differences, x => x.InvoiceKey.Contains("|B|") && x.Field == "EXTRA_IN_CSHARP");
    }

    [Fact]
    public async Task ReportsAllWarningsAlongsideUnchangedBinaryWithoutServerPaths()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var zip = Path.Combine(temp.FullName, "FDI_0000000027_20260111_20260111.zip");
            byte[] bytes = [80, 75, 3, 4, 0, 128, 255];
            await File.WriteAllBytesAsync(zip, bytes);
            var result = new ExportPipelineResult { CompanyDir = temp.FullName, ExcelFiles = [zip] };
            result.Assets.Add(new("PDF", 302, 2));
            for (int i = 1; i <= 300; i++) result.Warnings.Add($"Thiếu bản in hóa đơn số {i}.");
            var context = new DefaultHttpContext();
            using var stream = new MemoryStream();
            context.Response.Body = stream;
            await new InvoiceExportReportResult(zip, result).ExecuteResultAsync(new ActionContext { HttpContext = context });
            stream.Position = 0;
            context.Request.ContentType = context.Response.ContentType;
            context.Request.Body = stream;
            var parts = await context.Request.ReadFormAsync();
            var report = parts["report"].ToString();
            Assert.DoesNotContain("companyDir", report);
            Assert.DoesNotContain("excelFiles", report);
            using var body = JsonDocument.Parse(report);
            Assert.Equal(300, body.RootElement.GetProperty("assets")[0].GetProperty("missing").GetInt32());
            Assert.Equal(result.Warnings[^1], body.RootElement.GetProperty("warnings")[299].GetString());
            using var copy = new MemoryStream();
            await parts.Files.GetFile("archive")!.CopyToAsync(copy);
            Assert.Equal(bytes, copy.ToArray());
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public async Task OutsidePeriodReferenceUsesExactSupplierAndSymbolOnlyAsANote()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var adjustment = Purchase("C26TAA");
            adjustment.Tthai = 3;
            adjustment.Shdgoc = 5;
            adjustment.Khhdgoc = "C25TAA";
            var original = Purchase("C25TAA");
            original.Tdlap = new(2025, 12, 10);
            original.Shdon = 5;
            var wrongSeller = Purchase("C25TAA");
            wrongSeller.Id = "other-seller";
            wrongSeller.Nbmst = "0000000029";
            wrongSeller.Shdon = 5;
            var wrongSymbol = Purchase("C25TBB");
            wrongSymbol.Shdon = 5;
            var result = await new FdiExportPipelineService().ExecuteFullExportAsync(
                Mst, "PURCHASE", Date, Date, temp.FullName, false, false, false, [adjustment], [],
                relatedPurchaseInvoices: [wrongSeller, wrongSymbol, original]);
            Assert.Equal(2, result.ExcelFiles.Count);
            Assert.Equal(original.Id, Assert.Single(adjustment.RelativeInvoices).Id);
            using var summary = new XLWorkbook(result.ExcelFiles[0]);
            var totals = summary.Worksheet(1);
            Assert.True(totals.Cell(7, 13).IsEmpty());
            Assert.True(totals.Cell(7, 14).IsEmpty());
            Assert.True(totals.Cell(8, 4).IsEmpty());
            using var lines = new XLWorkbook(result.ExcelFiles[1]);
            var detail = lines.Worksheet(1);
            Assert.Contains("Điều chỉnh cho hóa đơn 5 ngày 10-12-2025", detail.Cell(3, 31).GetString());
            Assert.True(detail.Cell(3, 25).IsEmpty());
            Assert.True(detail.Cell(4, 3).IsEmpty());
        }
        finally { temp.Delete(true); }
    }
}
