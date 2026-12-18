using FdiEInvoice.Core.Services;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Xunit;

namespace Server.Tests;

public class InvoicePdfBatchTests
{
    private sealed class BrowserFactAttribute : FactAttribute
    {
        public BrowserFactAttribute()
        {
            if (FdiPdfBatchService.FindBrowserExecutable() == null)
                Skip = "PDF printing requires Edge or Chrome.";
        }
    }

    [BrowserFact]
    public async Task PrintWaitsForTheBrowserAndPublishesReadableSingleAndDuplexPdfs()
    {
        var temp = Directory.CreateTempSubdirectory("thl-print-");
        try
        {
            var html = temp.CreateSubdirectory("html");
            await File.WriteAllTextAsync(Path.Combine(html.FullName, "demo.html"),
                "<!DOCTYPE html><html><body><h1>Invoice 001</h1></body></html>");
            var result = await new FdiPdfBatchService().GenerateAndMergePdfsAsync(
                [new() { Id = "demo", FileName = "demo" }], "0000000001", "SOLD", temp.FullName, false);
            Assert.Empty(result.Warnings);
            Assert.Equal(1, result.RenderedCount);
            Assert.NotNull(result.MergedPdfPath);
            using var single = PdfReader.Open(Path.Combine(temp.FullName, "pdf", "demo.pdf"), PdfDocumentOpenMode.Import);
            using var duplex = PdfReader.Open(result.MergedPdfPath, PdfDocumentOpenMode.Import);
            Assert.Equal(1, single.PageCount);
            Assert.Equal(2, duplex.PageCount);
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public void OnlyReadableInvoicesAreCountedAndOddPagesArePadded()
    {
        var dir = Directory.CreateTempSubdirectory("thl-pdf-");
        try
        {
            foreach (int pages in new[] { 1, 2 })
            {
                using var document = new PdfDocument();
                for (int i = 0; i < pages; i++) document.AddPage();
                document.Save(Path.Combine(dir.FullName, $"{pages}.pdf"));
            }
            File.WriteAllText(Path.Combine(dir.FullName, "bad.pdf"), "invalid");
            List<string> warnings = [], verified = [];
            var merged = FdiPdfBatchService.MergeFolderPdfs(dir.FullName, "combined.pdf", null, warnings, verified);
            Assert.Contains("bad.pdf", Assert.Single(warnings));
            Assert.Equal(2, verified.Count);
            Assert.NotNull(merged);
            using var result = PdfReader.Open(merged, PdfDocumentOpenMode.Import);
            Assert.Equal(4, result.PageCount);
            Assert.Equal(result.Pages[0].Width.Point, result.Pages[1].Width.Point);
        }
        finally { dir.Delete(true); }
    }
}
