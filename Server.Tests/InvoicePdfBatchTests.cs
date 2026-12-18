using FdiEInvoice.Core.Services;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Xunit;

namespace Server.Tests;

public class InvoicePdfBatchTests
{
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
