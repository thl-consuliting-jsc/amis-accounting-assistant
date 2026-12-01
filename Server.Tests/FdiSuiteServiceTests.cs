using AmisAssistant.Server.Modules.FdiEInvoice;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using System.IO.Compression;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Server.Tests;

public sealed class FdiSuiteServiceTests
{
    [Fact]
    public async Task QueryAndFlagsStayInsideTheSelectedCompany()
    {
        var path = Path.Combine(Path.GetTempPath(), "fdi-suite-test-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var repo = new LocalJsonFdiRepository(path);
            var service = new FdiSuiteService(repo, new TestHttpFactory(), new ConfigurationBuilder().Build());
            Assert.Empty(await service.CompaniesAsync());
            await service.SaveCompanyAsync("0101234567", "Công ty A");
            await service.SaveCompanyAsync("0201234567", "Công ty B");

            await repo.UpsertInvoicesAsync("0101234567", new[]
            {
                new FdiInvoiceEntity
                {
                    CompanyTaxCode = "0101234567", InvoiceType = "SOLD",
                    Khmshdon = 1, Khhdon = "C26TAA", Shdon = 12,
                    Nbmst = "0101234567", Nmmst = "0201234567",
                    Tdlap = new DateTime(2026, 12, 1), Tthai = 2, Ttxly = 5
                }
            });

            var filter = new FdiQueryRequest
            {
                Type = "SOLD", From = new DateTime(2026, 12, 1),
                To = new DateTime(2026, 12, 1), InvoiceState = 2,
                PartnerTaxCode = "0201234567"
            };
            var (items, total) = await service.InvoicesAsync("0101234567", filter);
            Assert.Single(items);
            Assert.Equal(1, total);
            Assert.Empty((await service.InvoicesAsync("0201234567", filter)).Items);
            Assert.False(await service.UpdateFlagsAsync("0201234567", items[0].Id, true, null, null));
            Assert.True(await service.UpdateFlagsAsync("0101234567", items[0].Id, true, null, null));
            Assert.True((await service.InvoiceAsync("0101234567", items[0].Id))!.IsTuChoiKeKhai);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task ExportCreatesFdiWorkbookZipWithoutUsingExistingServerInvoices()
    {
        var path = Path.Combine(Path.GetTempPath(), "fdi-suite-export-" + Guid.NewGuid().ToString("N") + ".json");
        string? exportDirectory = null;
        try
        {
            var repo = new LocalJsonFdiRepository(path);
            var service = new FdiSuiteService(repo, new TestHttpFactory(), new ConfigurationBuilder().Build());
            await service.SaveCompanyAsync("0101234567", "Công ty A");
            await repo.UpsertInvoicesAsync("0101234567", new[]
            {
                new FdiInvoiceEntity
                {
                    CompanyTaxCode = "0101234567", InvoiceType = "SOLD",
                    Khmshdon = 1, Khhdon = "C26TAA", Shdon = 12,
                    Nbmst = "0101234567", Nmmst = "0201234567",
                    Tdlap = new DateTime(2026, 12, 1), Tthai = 1, Ttxly = 5
                }
            });
            var (directory, zip, result) = await service.ExportAsync("0101234567", new FdiExportRequest
            {
                Type = "SOLD", From = new DateTime(2026, 12, 1),
                To = new DateTime(2026, 12, 1),
                IncludeHtml = false, IncludeXml = false, IncludePdf = false
            }, CancellationToken.None);
            exportDirectory = directory;
            Assert.NotEmpty(result.ExcelFiles);
            using var archive = ZipFile.OpenRead(zip);
            Assert.Contains(archive.Entries, x => x.FullName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(archive.Entries, x => x.FullName.EndsWith("ket-qua.json", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (exportDirectory != null && Directory.Exists(exportDirectory)) Directory.Delete(exportDirectory, true);
        }
    }

    private sealed class TestHttpFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }
}
