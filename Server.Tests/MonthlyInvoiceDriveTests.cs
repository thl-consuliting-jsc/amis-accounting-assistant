using System.Net;
using System.Text;
using System.Text.Json;
using AmisAssistant.Server.Modules.FdiEInvoice;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using ClosedXML.Excel;
using FdiEInvoice.Core.Models;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Server.Tests;

public class MonthlyInvoiceDriveTests
{
    [Fact]
    public async Task PartialMonthRebuildsBothPairsIncludingEmptyDirection()
    {
        const string mst = "0000000001";
        var files = new Dictionary<string, byte[]>();
        var date = new DateTime(2026, 1, 31);
        var add = false;
        Task Run(DateTime to) => MonthlyInvoiceDrive.WriteMonthsAsync(mst, date, to, filter =>
        {
            Assert.Equal(mst, filter.CompanyTaxCode);
            Assert.Equal(1, filter.DateFrom!.Value.Day);
            Assert.Equal(filter.DateFrom.Value.AddMonths(1).AddDays(-1), filter.DateTo);
            var rows = new List<FdiInvoiceEntity>();
            if (filter.InvoiceType == "SOLD" && filter.DateFrom == date.AddDays(-30))
            {
                rows.Add(new(){ CompanyTaxCode=mst, Nbmst=mst, Shdon=1, Tdlap=date.AddDays(-20), Nbten="Earlier" });
                if (add) rows.Add(new(){ CompanyTaxCode=mst, Nbmst=mst, Shdon=2, Tdlap=date, Nbten="Later" });
            }
            return Task.FromResult(rows);
        }, async (direction,key,name,stream) =>
        {
            Assert.Contains(direction, key);
            Assert.StartsWith(key.Contains("202601") ? "01_" : "02_", name);
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy);
            files[key] = copy.ToArray();
        });
        await Run(date.AddDays(1));
        Assert.Equal(8, files.Count);
        add = true;
        await Run(date);
        Assert.Equal(8, files.Count);
        using var book = new XLWorkbook(new MemoryStream(files[mst+"-202601-SOLD-summary"]));
        var text = book.Worksheet(1).CellsUsed().Select(c=>c.GetString()).ToArray();
        Assert.Contains("Earlier",text);
        Assert.Contains("Later",text);
    }

    [Fact]
    public async Task RepeatedDriveWriteUsesPatchAndKeepsFolders()
    {
        var fake = new DriveFake();
        var client = new GoogleDriveStorageClient(fake, new ConfigurationBuilder().Build());
        for (int pass=0; pass<2; pass++)
        {
            var folders = await client.EnsureAccountingFoldersAsync("test","root","0000000001",default);
            Assert.NotEqual(folders.Sold,folders.Purchase);
            await client.PutWorkbookAsync("test",folders.Sold,"monthly","01_test.xlsx",new MemoryStream([1]),default);
        }
        Assert.Equal(13,fake.Folders.Count);
        Assert.Contains("1. Hóa đơn đầu ra",fake.Folders);
        Assert.Contains("2. Hóa đơn đầu vào",fake.Folders);
        Assert.Equal(1,fake.Created);
        Assert.Equal(1,fake.Updated);
    }

    [Fact]
    public async Task YearSubfoldersOrganizeMonthlyWorkbooksByYearWithoutDuplicates()
    {
        var fake = new DriveFake();
        var client = new GoogleDriveStorageClient(fake, new ConfigurationBuilder().Build());
        var folders = await client.EnsureAccountingFoldersAsync("test", "root", "0000000001", default);

        Assert.True(MonthlyInvoiceDrive.TryExtractYearFromKey("0000000001-202512-SOLD-summary", out var y25));
        Assert.Equal(2025, y25);
        Assert.True(MonthlyInvoiceDrive.TryExtractYearFromKey("0000000001-202601-SOLD-summary", out var y26));
        Assert.Equal(2026, y26);

        var f25a = await client.EnsureChildFolderAsync("test", folders.Sold, $"Năm {y25}", default);
        var f25b = await client.EnsureChildFolderAsync("test", folders.Sold, $"Năm {y25}", default);
        var f26 = await client.EnsureChildFolderAsync("test", folders.Sold, $"Năm {y26}", default);

        Assert.Equal(f25a, f25b);
        Assert.NotEqual(f25a, f26);
        Assert.Contains("Năm 2025", fake.Folders);
        Assert.Contains("Năm 2026", fake.Folders);
    }

    [Fact]
    public async Task BankStatementsFolderOrganizesByStep2AndYearWithoutDuplicates()
    {
        var fake = new DriveFake();
        var client = new GoogleDriveStorageClient(fake, new ConfigurationBuilder().Build());

        var step2a = await client.EnsureBankStatementsBaseFolderAsync("test", "root", "0000000001", default);
        var step2b = await client.EnsureBankStatementsBaseFolderAsync("test", "root", "0000000001", default);
        Assert.Equal(step2a, step2b);

        var y26a = await client.EnsureChildFolderAsync("test", step2a, "Năm 2026", default);
        var y26b = await client.EnsureChildFolderAsync("test", step2a, "Năm 2026", default);
        Assert.Equal(y26a, y26b);

        Assert.Contains("Bước 2 - Tải sao kê ngân hàng", fake.Folders);
        Assert.Contains("Năm 2026", fake.Folders);
    }

    [Fact]
    public void Step3AndStep4NamingFollowMonthlyRule()
    {
        var b3 = AmisAssistant.Server.Modules.Identity.Domain.AccountingDocumentNaming.Inspect(
            "STEP3", "0111192875", "30.11.2026_TP_Bảng lương BHXH 2026_T11.2026.xlsx", 1024);
        Assert.Equal("BangLuong_BHXH", b3.DocType);
        Assert.Equal(2026, b3.Year);
        Assert.Equal(11, b3.Month);
        Assert.Equal("11_0111192875_BangLuong_BHXH_202611.xlsx", b3.SuggestedFileName);
        Assert.Equal("Bước 3 - Bảng lương, BHXH / Năm 2026 / 11_0111192875_BangLuong_BHXH_202611.xlsx", b3.TargetDrivePath);

        var b4 = AmisAssistant.Server.Modules.Identity.Domain.AccountingDocumentNaming.Inspect(
            "STEP4", "0111192875", "2026-10-01_HĐKT_BBHOUSE.pdf", 2048);
        Assert.Equal("HDKT", b4.DocType);
        Assert.Equal("BBHOUSE", b4.Partner);
        Assert.Equal(2026, b4.Year);
        Assert.Equal(10, b4.Month);
        Assert.Equal("10_0111192875_HDKT_BBHOUSE_202610.pdf", b4.SuggestedFileName);
        Assert.Equal("Bước 4 - Hồ sơ hợp đồng, nghiệm thu, quyết toán / Năm 2026 / 10_0111192875_HDKT_BBHOUSE_202610.pdf", b4.TargetDrivePath);
    }

    private sealed class DriveFake : HttpMessageHandler, IHttpClientFactory
    {
        public List<string> Folders = [];
        public int Created, Updated;
        public HttpClient CreateClient(string name) => new(this,false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
        {
            var uri = req.RequestUri!;
            var query = Uri.UnescapeDataString(uri.Query);
            string json = "{}";
            if (req.Method==HttpMethod.Get)
            {
                var id = query.Contains("thlMonthly") ? Created : Folders.FindIndex(n=>query.Contains($"name = '{n}'"))+1;
                json = id==0 ? "{\"files\":[]}" : JsonSerializer.Serialize(new {files=new[]{new{id=id.ToString()}}});
            }
            else if(uri.AbsolutePath.StartsWith("/upload"))
            {
                if(req.Method==HttpMethod.Patch){Assert.EndsWith("/1",uri.AbsolutePath); Updated++;}
                else Created++;
            }
            else
            {
                using var body = JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct));
                Folders.Add(body.RootElement.GetProperty("name").GetString()!);
                json = JsonSerializer.Serialize(new{id=Folders.Count.ToString()});
            }
            return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(json,Encoding.UTF8,"application/json")};
        }
    }
}
