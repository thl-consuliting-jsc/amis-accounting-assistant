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
                    Id = "orig-2025",
                    CompanyTaxCode = "0101234567", InvoiceType = "SOLD",
                    Khmshdon = 1, Khhdon = "C25TAA", Shdon = 5,
                    Nbmst = "0101234567", Nmmst = "0201234567",
                    Tdlap = new DateTime(2025, 11, 20), Tthai = 3, Ttxly = 5,
                    RelativeInvoiceGroupId = "grp-5-12"
                },
                new FdiInvoiceEntity
                {
                    Id = "rep-2026",
                    CompanyTaxCode = "0101234567", InvoiceType = "SOLD",
                    Khmshdon = 1, Khhdon = "C26TAA", Shdon = 12,
                    Nbmst = "0101234567", Nmmst = "0201234567",
                    Tdlap = new DateTime(2026, 12, 1), Tthai = 2, Ttxly = 5,
                    Shdgoc = 5, Khhdgoc = "C25TAA", Khmshdgoc = "1",
                    RelativeInvoiceGroupId = "grp-5-12"
                }
            });
            var (directory, zip, result) = await service.ExportAsync("0101234567", new FdiExportRequest
            {
                Type = "SOLD", From = new DateTime(2026, 12, 1),
                To = new DateTime(2026, 12, 1),
                IncludeHtml = false, IncludeXml = false, IncludePdf = false
            }, CancellationToken.None);
            exportDirectory = directory;
            Assert.Equal(2, result.ExcelFiles.Count);
            using var archive = ZipFile.OpenRead(zip);
            Assert.Equal(2, archive.Entries.Count);
            Assert.Contains(archive.Entries, x => x.FullName.EndsWith("_HDCTBanRa 01-12-2026_01-12-2026.xlsx", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(archive.Entries, x => x.FullName.EndsWith("Chi_tiet_HD_ban_ra_theo_tung_san_pham_01-12-2026_01-12-2026.xlsx", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(archive.Entries, x => x.FullName.Contains("Hoa_don_lien_quan_ngoai_ky", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(archive.Entries, x => x.FullName.EndsWith("ket-qua.json", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (exportDirectory != null && Directory.Exists(exportDirectory)) Directory.Delete(exportDirectory, true);
        }
    }

    [Fact]
    public async Task SaveCompanyPersistsInvoiceAndDeclarationAccountsAndPreservesExistingName()
    {
        var path = Path.Combine(Path.GetTempPath(), "fdi-suite-company-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var repo = new LocalJsonFdiRepository(path);
            var service = new FdiSuiteService(repo, new TestHttpFactory(), new ConfigurationBuilder().Build());

            var savedDn = await service.SaveCompanyAsync(
                "0111154196",
                "Công ty TNHH Thử Nghiệm",
                companyType: "DN",
                gdtUsername: null,
                gdtPassword: "GdtSecret#1",
                tdtUsername: null,
                tdtPassword: "TdtSecret#1");

            Assert.Equal("0111154196", savedDn.TaxCode);
            Assert.Equal("Công ty TNHH Thử Nghiệm", savedDn.CompanyName);
            Assert.Equal("DN", savedDn.CompanyType);
            Assert.Equal("0111154196", savedDn.GdtUsername);
            Assert.Equal("GdtSecret#1", savedDn.GdtPassword);
            Assert.Equal("0111154196-ql", savedDn.TdtUsername);
            Assert.Equal("TdtSecret#1", savedDn.TdtPassword);

            // Partial credential update without companyName must not overwrite existing companyName
            var updated = await service.SaveCompanyCredentialsAsync(
                "0111154196",
                companyName: null,
                companyType: "DN",
                gdtUsername: null,
                gdtPassword: null,
                tdtUsername: "0111154196-ql",
                tdtPassword: "TdtSecret#2");

            Assert.Equal("Công ty TNHH Thử Nghiệm", updated.CompanyName);
            Assert.Equal("GdtSecret#1", updated.GdtPassword);
            Assert.Equal("0111154196-ql", updated.TdtUsername);
            Assert.Equal("TdtSecret#2", updated.TdtPassword);

            // Personal / HKD account defaults TdtUsername to plain MST when password is set
            var savedCn = await service.SaveCompanyAsync(
                "0305090826",
                "Hộ kinh doanh Ánh Sao",
                companyType: "CN",
                gdtUsername: "0305090826",
                gdtPassword: "CnGdt#1",
                tdtUsername: null,
                tdtPassword: "CnTdt#1");

            Assert.Equal("CN", savedCn.CompanyType);
            Assert.Equal("0305090826", savedCn.TdtUsername);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private sealed class TestHttpFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }
}
