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
    public async Task AnnualSummaryWorkbooksMirrorBothFdiTypesWithOverviewFullYearAndTwelveMonths()
    {
        const string mst = "0111192875";
        var uploaded = new Dictionary<string, (string Name, byte[] Bytes)>();

        await MonthlyInvoiceDrive.WriteAnnualSummariesAsync(
            mst,
            new DateTime(2023, 3, 1),
            new DateTime(2023, 3, 31),
            filter =>
            {
                Assert.Equal(new DateTime(2023, 1, 1), filter.DateFrom);
                Assert.Equal(new DateTime(2023, 12, 31), filter.DateTo);
                var rows = new List<FdiInvoiceEntity>();
                if (filter.InvoiceType == "SOLD")
                {
                    rows.Add(new FdiInvoiceEntity
                    {
                        CompanyTaxCode = mst, InvoiceType = "SOLD", Nbmst = mst,
                        Khmshdon = 1, Khhdon = "C23TAA", Shdon = 1,
                        Tdlap = new DateTime(2023, 1, 15),
                        Nbten = "Cong ty A", Nmten = "Khach 1",
                        Tgtcthue = 10_000_000, Tgtthue = 1_000_000, Tgtttbso = 11_000_000,
                        Tthai = 1, Ttxly = 5,
                        Lines =
                        [
                            new()
                            {
                                Ten = "San pham A", Dvtinh = "Cai", Sluong = 2, Dgia = 5_000_000,
                                Thtien = 10_000_000, Tthue = 1_000_000, Tsuat = 10, Tchat = 1
                            }
                        ]
                    });
                    rows.Add(new FdiInvoiceEntity
                    {
                        CompanyTaxCode = mst, InvoiceType = "SOLD", Nbmst = mst,
                        Khmshdon = 1, Khhdon = "C23TAA", Shdon = 2,
                        Tdlap = new DateTime(2023, 1, 20),
                        Nbten = "Cong ty A", Nmten = "Khach 2",
                        Tgtcthue = 5_000_000, Tgtthue = 500_000, Tgtttbso = 5_500_000,
                        Tthai = 6, Ttxly = 5,
                        Lines =
                        [
                            new()
                            {
                                Ten = "San pham B", Dvtinh = "Cai", Sluong = 1, Dgia = 5_000_000,
                                Thtien = 5_000_000, Tthue = 500_000, Tsuat = 10, Tchat = 1
                            }
                        ]
                    });
                    rows.Add(new FdiInvoiceEntity
                    {
                        CompanyTaxCode = mst, InvoiceType = "SOLD", Nbmst = mst,
                        Khmshdon = 1, Khhdon = "C23TAA", Shdon = 10,
                        Tdlap = new DateTime(2023, 12, 10),
                        Nbten = "Cong ty A", Nmten = "Khach 12",
                        Tgtcthue = 20_000_000, Tgtthue = 2_000_000, Tgtttbso = 22_000_000,
                        Tthai = 1, Ttxly = 5,
                        Lines =
                        [
                            new()
                            {
                                Ten = "Dich vu C", Dvtinh = "Goi", Sluong = 1, Dgia = 20_000_000,
                                Thtien = 20_000_000, Tthue = 2_000_000, Tsuat = 10, Tchat = 1
                            }
                        ]
                    });
                }
                return Task.FromResult(rows);
            },
            async (direction, key, name, stream) =>
            {
                using var copy = new MemoryStream();
                await stream.CopyToAsync(copy);
                uploaded[key] = (name, copy.ToArray());
            });

        // 2 directions (SOLD + PURCHASE) x 2 file types (summary + detail lines) = 4 annual files
        Assert.Equal(4, uploaded.Count);
        Assert.Equal($"00_{mst}_HDCTBanRa 01-01-2023_31-12-2023.xlsx", uploaded[$"{mst}-2023-SOLD-annual-summary"].Name);
        Assert.Equal("00_Chi_tiet_HD_ban_ra_theo_tung_san_pham_01-01-2023_31-12-2023.xlsx", uploaded[$"{mst}-2023-SOLD-annual-lines"].Name);
        Assert.Equal($"00_{mst}_HDCTMuaVao 01-01-2023_31-12-2023.xlsx", uploaded[$"{mst}-2023-PURCHASE-annual-summary"].Name);
        Assert.Equal("00_Chi_tiet_HD_mua_vao_theo_tung_san_pham_01-01-2023_31-12-2023.xlsx", uploaded[$"{mst}-2023-PURCHASE-annual-lines"].Name);

        // 1) Verify annual SUMMARY workbook (HDCTBanRa)
        using (var wb = new XLWorkbook(new MemoryStream(uploaded[$"{mst}-2023-SOLD-annual-summary"].Bytes)))
        {
            Assert.Equal(14, wb.Worksheets.Count);
            Assert.Equal("Tổng hợp năm 2023", wb.Worksheet(1).Name);
            Assert.Equal("Danh sách hóa đơn", wb.Worksheet(2).Name);
            Assert.Equal("Tháng 01", wb.Worksheet(3).Name);
            Assert.Equal("Tháng 12", wb.Worksheet(14).Name);

            var overview = wb.Worksheet("Tổng hợp năm 2023");
            Assert.Equal(2, overview.Cell(6, 2).GetValue<int>());
            Assert.Equal(1, overview.Cell(6, 3).GetValue<int>());
            Assert.Equal(1, overview.Cell(6, 4).GetValue<int>());
            Assert.Equal(16_500_000d, overview.Cell(6, 9).GetDouble());
            Assert.Equal(0, overview.Cell(10, 2).GetValue<int>());
            Assert.Equal(0d, overview.Cell(10, 9).GetDouble());
            Assert.Equal(1, overview.Cell(17, 2).GetValue<int>());
            Assert.Equal(22_000_000d, overview.Cell(17, 9).GetDouble());
            Assert.Equal(3, overview.Cell(18, 2).GetValue<int>());
            Assert.Equal(38_500_000d, overview.Cell(18, 9).GetDouble());
            Assert.Equal(16_500_000d, overview.Cell(22, 9).GetDouble());
            Assert.Equal(22_000_000d, overview.Cell(25, 9).GetDouble());

            var fullYear = wb.Worksheet("Danh sách hóa đơn");
            Assert.True(fullYear.AutoFilter.IsEnabled);
            Assert.Equal("Khach 1", fullYear.Cell(7, 9).GetString());
            Assert.Equal("Khach 2", fullYear.Cell(8, 9).GetString());
            Assert.Equal("Khach 12", fullYear.Cell(9, 9).GetString());

            var jan = wb.Worksheet("Tháng 01");
            Assert.Equal("Khach 1", jan.Cell(7, 9).GetString());
            Assert.Equal("Khach 2", jan.Cell(8, 9).GetString());
        }

        // 2) Verify annual DETAIL workbook (Chi_tiet_HD_ban_ra_theo_tung_san_pham)
        using (var wb = new XLWorkbook(new MemoryStream(uploaded[$"{mst}-2023-SOLD-annual-lines"].Bytes)))
        {
            Assert.Equal(14, wb.Worksheets.Count);
            Assert.Equal("Tổng hợp năm 2023", wb.Worksheet(1).Name);
            Assert.Equal("Invoices", wb.Worksheet(2).Name);
            Assert.Equal("Tháng 01", wb.Worksheet(3).Name);
            Assert.Equal("Tháng 12", wb.Worksheet(14).Name);

            var overview = wb.Worksheet("Tổng hợp năm 2023");
            // Tháng 01: 2 invoices, 2 line items
            Assert.Equal(2, overview.Cell(6, 2).GetValue<int>());
            Assert.Equal(2, overview.Cell(6, 3).GetValue<int>());
            // Tháng 12: 1 invoice, 1 line item, 22,000,000 VND after tax
            Assert.Equal(1, overview.Cell(17, 2).GetValue<int>());
            Assert.Equal(1, overview.Cell(17, 3).GetValue<int>());
            Assert.Equal(22_000_000d, overview.Cell(17, 6).GetDouble());
            // Annual total: 3 invoices, 3 line items
            Assert.Equal(3, overview.Cell(18, 2).GetValue<int>());
            Assert.Equal(3, overview.Cell(18, 3).GetValue<int>());

            var fullYear = wb.Worksheet("Invoices");
            Assert.True(fullYear.AutoFilter.IsEnabled);
            var text = fullYear.CellsUsed().Select(c => c.GetString()).ToArray();
            Assert.Contains("San pham A", text);
            Assert.Contains("San pham B", text);
            Assert.Contains("Dich vu C", text);

            var dec = wb.Worksheet("Tháng 12");
            var decText = dec.CellsUsed().Select(c => c.GetString()).ToArray();
            Assert.Contains("Dich vu C", decText);
            Assert.DoesNotContain("San pham A", decText);
        }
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
        Assert.True(MonthlyInvoiceDrive.TryExtractYearFromKey("0000000001-2023-SOLD-annual-summary", out var y23s));
        Assert.Equal(2023, y23s);
        Assert.True(MonthlyInvoiceDrive.TryExtractYearFromKey("0000000001-2023-SOLD-annual-lines", out var y23l));
        Assert.Equal(2023, y23l);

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

    [Fact]
    public async Task MigrateLegacyMonthlyWorkbooksMovesFlatFilesTrashesDuplicatesAndSkipsManualUploads()
    {
        var fake = new MigrationDriveFake(
            baseFolderId: "sold-folder",
            existingFolders: new() { [("sold-folder", "Năm 2026")] = "year-2026" },
            files:
            [
                // Legacy flat 2023 file (no Năm 2023 folder yet) -> should create Năm 2023 and MOVE
                new("f-2023-01", "01_0111192875_HDCTBanRa_2023.xlsx", "sold-folder", "0111192875-202301-SOLD-summary"),
                // Legacy flat 2024 file -> should create Năm 2024 and MOVE
                new("f-2024-01", "01_0111192875_HDCTBanRa_2024.xlsx", "sold-folder", "0111192875-202401-SOLD-summary"),
                // Legacy flat 2026 file whose key ALREADY exists inside Năm 2026 -> should TRASH flat duplicate
                new("f-2026-01-old", "01_0111192875_HDCTBanRa_2026.xlsx", "sold-folder", "0111192875-202601-SOLD-summary"),
                new("f-2026-01-new", "01_0111192875_HDCTBanRa_2026.xlsx", "year-2026", "0111192875-202601-SOLD-summary"),
                // Manual user upload without thlMonthly -> MUST BE SKIPPED (never moved or trashed)
                new("f-manual", "Bao_cao_tu_tai_tay.xlsx", "sold-folder", null),
                // Duplicate flat files for same key in 2023 -> first moved, second trashed
                new("f-2023-01-dup", "01_0111192875_HDCTBanRa_2023_dup.xlsx", "sold-folder", "0111192875-202301-SOLD-summary"),
            ]);

        var client = new GoogleDriveStorageClient(fake, new ConfigurationBuilder().Build());
        var yearCache = new Dictionary<int, string>();
        var result = await client.MigrateLegacyMonthlyWorkbooksAsync("test", "sold-folder", yearCache, default);

        Assert.Equal(2, result.Moved);
        Assert.Equal(2, result.TrashedDuplicates);
        Assert.Equal(1, result.SkippedManual);

        // Year cache populated for 2023, 2024, 2026
        Assert.True(yearCache.ContainsKey(2023));
        Assert.True(yearCache.ContainsKey(2024));
        Assert.Equal("year-2026", yearCache[2026]);

        // Verify moved files are now inside Năm 2023 / Năm 2024
        Assert.Equal(yearCache[2023], fake.GetFile("f-2023-01").ParentId);
        Assert.Equal(yearCache[2024], fake.GetFile("f-2024-01").ParentId);

        // Verify duplicates were trashed, while canonical file in Năm 2026 is untouched
        Assert.True(fake.GetFile("f-2026-01-old").Trashed);
        Assert.True(fake.GetFile("f-2023-01-dup").Trashed);
        Assert.False(fake.GetFile("f-2026-01-new").Trashed);
        Assert.Equal("year-2026", fake.GetFile("f-2026-01-new").ParentId);

        // Verify manual user upload was completely untouched
        Assert.Equal("sold-folder", fake.GetFile("f-manual").ParentId);
        Assert.False(fake.GetFile("f-manual").Trashed);

        // Running a second pass is idempotent (0 moved, 0 trashed, 1 manual skipped)
        var second = await client.MigrateLegacyMonthlyWorkbooksAsync("test", "sold-folder", yearCache, default);
        Assert.Equal(0, second.Moved);
        Assert.Equal(0, second.TrashedDuplicates);
        Assert.Equal(1, second.SkippedManual);
    }

    private sealed class MigrationDriveFake : HttpMessageHandler, IHttpClientFactory
    {
        public sealed class FakeFile(string id, string name, string parentId, string? monthlyKey)
        {
            public string Id { get; } = id;
            public string Name { get; } = name;
            public string ParentId { get; set; } = parentId;
            public string? MonthlyKey { get; } = monthlyKey;
            public bool Trashed { get; set; }
        }

        private readonly Dictionary<(string ParentId, string Name), string> _folders;
        private readonly List<FakeFile> _files;
        private int _nextFolderSeq = 1;

        public MigrationDriveFake(
            string baseFolderId,
            Dictionary<(string ParentId, string Name), string> existingFolders,
            List<FakeFile> files)
        {
            _folders = existingFolders;
            _files = files;
            _ = baseFolderId;
        }

        public FakeFile GetFile(string id) => _files.Single(f => f.Id == id);
        public HttpClient CreateClient(string name) => new(this, false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var uri = req.RequestUri!;
            var query = Uri.UnescapeDataString(uri.Query);

            if (req.Method == HttpMethod.Get && uri.AbsolutePath.EndsWith("/drive/v3/files", StringComparison.Ordinal))
            {
                // Folder lookup: name = 'Năm YYYY' and '<parent>' in parents and mimeType = 'application/vnd.google-apps.folder'
                if (query.Contains("mimeType = 'application/vnd.google-apps.folder'", StringComparison.Ordinal))
                {
                    var nameMatch = System.Text.RegularExpressions.Regex.Match(query, @"name = '([^']+)'");
                    var parentMatch = System.Text.RegularExpressions.Regex.Match(query, @"'([^']+)' in parents");
                    if (nameMatch.Success && parentMatch.Success &&
                        _folders.TryGetValue((parentMatch.Groups[1].Value, nameMatch.Groups[1].Value), out var fid))
                    {
                        var foundJson = JsonSerializer.Serialize(new { files = new[] { new { id = fid, name = nameMatch.Groups[1].Value } } });
                        return Ok(foundJson);
                    }
                    return Ok("{\"files\":[]}");
                }

                // FindManagedFileAsync lookup: '<folderId>' in parents and trashed=false and appProperties has { key='thlMonthly' and value='<key>' }
                if (query.Contains("appProperties has", StringComparison.Ordinal))
                {
                    var parentMatch = System.Text.RegularExpressions.Regex.Match(query, @"'([^']+)' in parents");
                    var valMatch = System.Text.RegularExpressions.Regex.Match(query, @"value='([^']+)'");
                    var matches = _files
                        .Where(f => !f.Trashed &&
                                    f.ParentId == parentMatch.Groups[1].Value &&
                                    f.MonthlyKey == valMatch.Groups[1].Value)
                        .Select(f => new
                        {
                            id = f.Id,
                            name = f.Name,
                            size = "1024",
                            appProperties = new Dictionary<string, string> { ["thlMonthly"] = f.MonthlyKey! }
                        })
                        .ToArray();
                    return Ok(JsonSerializer.Serialize(new { files = matches }));
                }

                // List non-folder files directly inside baseFolderId
                var listParent = System.Text.RegularExpressions.Regex.Match(query, @"'([^']+)' in parents").Groups[1].Value;
                var listed = _files
                    .Where(f => !f.Trashed && f.ParentId == listParent)
                    .Select(f => new
                    {
                        id = f.Id,
                        name = f.Name,
                        appProperties = f.MonthlyKey == null
                            ? null
                            : new Dictionary<string, string> { ["thlMonthly"] = f.MonthlyKey }
                    })
                    .ToArray();
                return Ok(JsonSerializer.Serialize(new { files = listed }));
            }

            if (req.Method == HttpMethod.Post && uri.AbsolutePath.EndsWith("/drive/v3/files", StringComparison.Ordinal))
            {
                using var body = JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct));
                var name = body.RootElement.GetProperty("name").GetString()!;
                var parent = body.RootElement.GetProperty("parents")[0].GetString()!;
                var id = $"created-folder-{_nextFolderSeq++}";
                _folders[(parent, name)] = id;
                return Ok(JsonSerializer.Serialize(new { id }));
            }

            if (req.Method == HttpMethod.Patch && uri.AbsolutePath.Contains("/drive/v3/files/", StringComparison.Ordinal))
            {
                var fileId = uri.AbsolutePath.Split('/').Last();
                var target = GetFile(fileId);
                var bodyStr = await req.Content!.ReadAsStringAsync(ct);
                if (bodyStr.Contains("\"trashed\":true", StringComparison.Ordinal))
                {
                    target.Trashed = true;
                    return Ok(JsonSerializer.Serialize(new { id = target.Id, trashed = true }));
                }

                var addParent = System.Text.RegularExpressions.Regex.Match(query, @"addParents=([^&]+)").Groups[1].Value;
                var removeParent = System.Text.RegularExpressions.Regex.Match(query, @"removeParents=([^&]+)").Groups[1].Value;
                Assert.Equal(target.ParentId, removeParent);
                target.ParentId = addParent;
                return Ok(JsonSerializer.Serialize(new { id = target.Id, parents = new[] { addParent } }));
            }

            throw new InvalidOperationException($"Unexpected request: {req.Method} {uri}");
        }

        private static HttpResponseMessage Ok(string json) =>
            new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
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
