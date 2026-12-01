using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ClosedXML.Excel;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Xunit;

namespace FdiEInvoice.Tests;

public class RelatedInvoiceExportTests
{
    [Fact]
    public async Task PortalLookup_FetchesReplacementOutsideRequestedMonth()
    {
        using var http = new HttpClient(new RelativeHandler());
        var client = new GdtPortalClient(http, new XmlInvoiceParser());
        var (invoices, _) = await client.FetchInvoicesAsync("test-token", "0111154196",
            new DateTime(2026, 9, 1), new DateTime(2026, 9, 30), "SOLD",
            includeLineDetails: false, downloadXml: false, storageDir: null);

        var original = Assert.Single(invoices, x => x.Shdon == 84);
        var replacement = Assert.Single(invoices, x => x.Shdon == 87);
        Assert.Equal(new DateTime(2026, 10, 12), replacement.Tdlap?.Date);
        Assert.Equal(original.RelativeInvoiceGroupId, replacement.RelativeInvoiceGroupId);
        Assert.Contains(original.RelativeInvoices, x => x.Shdon == 87);
    }

    [Fact]
    public async Task Export_SeparatesRelatedOutsideInvoiceFromPeriodSummary()
    {
        const string taxCode = "0111154196";
        string folder = Path.Combine(Path.GetTempPath(), "fdi-related-" + Guid.NewGuid().ToString("N"));
        try
        {
            var original = Invoice(84, new DateTime(2026, 9, 30));
            var replacement = Invoice(87, new DateTime(2026, 10, 12));
            replacement.Shdgoc = 84;
            replacement.Tthai = 2;
            var result = await new FdiExportPipelineService().ExecuteFullExportAsync(
                taxCode, "SOLD", new DateTime(2026, 9, 1), new DateTime(2026, 9, 30),
                folder, false, false, false, new(), new() { original },
                relatedSoldInvoices: new() { original, replacement });

            Assert.Equal(4, result.ExcelFiles.Count);
            using var period = new XLWorkbook(Path.Combine(result.CompanyDir,
                "0111154196_HDCTBanRa 01-09-2026_30-09-2026.xlsx"));
            Assert.Equal(84, period.Worksheet("Danh sách hóa đơn").Cell("D7").GetValue<int>());
            Assert.True(period.Worksheet("Danh sách hóa đơn").Cell("D8").IsEmpty());
            using var related = new XLWorkbook(Path.Combine(result.CompanyDir,
                "0111154196_Hoa_don_lien_quan_ngoai_ky_ban_ra_01-09-2026_30-09-2026.xlsx"));
            Assert.Equal(87, related.Worksheet("Danh sách hóa đơn").Cell("D7").GetValue<int>());
            Assert.Contains("không cộng vào phát sinh trong kỳ",
                related.Worksheet("Danh sách hóa đơn").Cell("A4").GetString());
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task LocalStore_PreservesGroupWithoutMergingAnotherSellerInvoice()
    {
        const string taxCode = "0111154196";
        string folder = Path.Combine(Path.GetTempPath(), "fdi-related-store-" + Guid.NewGuid().ToString("N"));
        try
        {
            string dbPath = Path.Combine(folder, "db.json");
            var repo = new LocalJsonFdiRepository(dbPath);
            var original = Entity("a", "1201689310", 125, new DateTime(2026, 9, 30));
            var otherSeller = Entity("b", "9999999999", 125, new DateTime(2026, 9, 30));
            var replacement = Entity("c", "1201689310", 146, new DateTime(2026, 11, 30));
            replacement.Shdgoc = 125;
            replacement.Tthai = 2;
            await repo.UpsertInvoicesAsync(taxCode, new[] { original, otherSeller, replacement });

            var reloaded = new LocalJsonFdiRepository(dbPath);
            var related = await reloaded.QueryRelatedInvoicesAsync(taxCode, "PURCHASE", new[] { "a" });
            Assert.Equal(2, related.Count);
            Assert.Contains(related, x => x.Shdon == 146);
            Assert.DoesNotContain(related, x => x.Nbmst == "9999999999");
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    private static FdiInvoiceEntity Entity(string id, string seller, int number, DateTime date) => new()
    {
        Id = id, CompanyTaxCode = "0111154196", InvoiceType = "PURCHASE",
        Khmshdon = 1, Khhdon = "C26TND", Shdon = number, Tdlap = date,
        Nbmst = seller, Nmmst = "0111154196", Tthai = 1, Ttxly = 5
    };

    private static FdiInvoiceDto Invoice(int number, DateTime date) => new()
    {
        CompanyTaxCode = "0111154196", InvoiceType = "SOLD", Khmshdon = 1,
        Khhdon = "C26TND", Shdon = number, Tdlap = date,
        Nbmst = "0111154196", Nmmst = "0123456789", Tthai = 1,
        Hdhhdvu = new List<FdiInvoiceItemDto>
        {
            new() { Stt = 1, Tchat = 1, Ten = "Dịch vụ", Thtien = 100 }
        }
    };

    private sealed class RelativeHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string path = request.RequestUri!.AbsolutePath;
            string json = path.EndsWith("/invoices/sold") && !path.Contains("sco-query")
                ? "{\"datas\":[{\"shdon\":84,\"khmshdon\":1,\"khhdon\":\"C26TND\",\"nbmst\":\"0111154196\",\"tdlap\":\"2026-09-30\",\"tthai\":4}]}"
                : path.EndsWith("/invoices/relative")
                    ? "[{\"shdon\":84,\"khmshdon\":1,\"khhdon\":\"C26TND\",\"nbmst\":\"0111154196\",\"tdlap\":\"2026-09-30\",\"tthai\":4},{\"shdon\":87,\"khmshdon\":1,\"khhdon\":\"C26TND\",\"nbmst\":\"0111154196\",\"tdlap\":\"2026-10-12\",\"tthai\":2,\"shdgoc\":84}]"
                    : "{\"datas\":[]}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }
}
