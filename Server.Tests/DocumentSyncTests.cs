using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using AmisAssistant.Server.Modules.Bank.Application;
using AmisAssistant.Server.Modules.Bank.Contracts;
using AmisAssistant.Server.Modules.Bank.Infrastructure;
using AmisAssistant.Server.Modules.CFlow.Application;
using AmisAssistant.Server.Modules.CFlow.Contracts;
using AmisAssistant.Server.Modules.CFlow.Infrastructure;
using AmisAssistant.Server.Modules.FdiEInvoice.Contracts;
using AmisAssistant.Server.Modules.FdiEInvoice;
using AmisAssistant.Server.Modules.Identity.Contracts;
using AmisAssistant.Server.Modules.Identity.Domain;
using AmisAssistant.Server.Modules.Identity.Endpoints;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using ClosedXML.Excel;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Server.Tests;

/// <summary>Tài liệu người dùng gửi phải nằm đủ ở ba nơi: dữ liệu máy chủ, Drive và gói đồng bộ PGlite.</summary>
public sealed class DocumentSyncTests
{
    private const string Mst = "0123456789";
    private static readonly DateTime Stamp = new(2026, 5, 2, 0, 0, 0, DateTimeKind.Utc);

    private static ContractRowDto Contract(string? driveId, string sha) => new(
        "C1", Mst, "CT1", "PURCHASE", "HDKT", "HD-01", "Thi cong", Stamp, "0109999999", "Cong ty Mau", "", "", "Ha Noi",
        100, 8, 8, 108, "VND", "30 ngay", null, "APPROVED", driveId, "scan.pdf", sha, "MANUAL", "HIGH", "{\"localOcrText\":\"rat dai\"}", "[]", "a", Stamp, Stamp, Stamp);

    private static byte[] Gzip(string json)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Fastest, true)) gz.Write(Encoding.UTF8.GetBytes(json));
        return ms.ToArray();
    }

    private static JsonObject Read(byte[] gz)
    {
        using var s = new GZipStream(new MemoryStream(gz), CompressionMode.Decompress);
        return JsonNode.Parse(s)!.AsObject();
    }

    private static string[] Ids(JsonObject package, string stream) =>
        package["streams"]![stream]?["rows"]?.AsArray().Select(r => (string)r!["id"]!).ToArray() ?? [];

    private static string TaxOnly(string id) =>
        $$"""{"envelopeVersion":3,"minSchemaVersion":4,"moduleId":"etax","companyTaxCode":"{{Mst}}","rowCount":1,"rows":[],"streams":{"invoices":{"operation":"REPLACE_STREAM","rows":[{"id":"{{id}}"}]} } }""";

    [Fact]
    public void ReplacingOneStreamKeepsTheOthersAndTheTaxRowCount()
    {
        var bank = new Dictionary<string, JsonObject>
        {
            [ETaxClientStreamKeys.BankTransactions] = SnapshotStream.Replace(new[] { new { Id = "t1" }, new { Id = "t2" } })
        };
        var (bytes, count) = DriveSnapshotService.MergeStreams(Gzip(TaxOnly("inv1")), bank);
        var package = Read(bytes);
        Assert.Equal(["inv1"], Ids(package, "invoices"));
        Assert.Equal(["t1", "t2"], Ids(package, "bank_transactions"));
        Assert.Equal(1, count); // trình duyệt so số này với số dòng thuế

        var (_, bankOnly) = DriveSnapshotService.MergeStreams(Gzip("""{"streams":{}}"""), bank);
        Assert.Equal(2, bankOnly);
    }

    [Fact]
    public void OnlyDocumentsNobodyHasReadAreWaiting()
    {
        static StoredFileRef File(string name, string drive, string sha) => new(Guid.NewGuid(), name, drive, sha, Stamp);
        var milestone = new ContractMilestoneRowDto("C1:BBNT:CCCCCCCCCC", "C1", Mst, "BBNT", "", Stamp, null, 1, 0, 1, null, null, null, "nt.pdf", "APPROVED", Stamp, Stamp);
        var waiting = WaitingDocuments.Find(
        [
            File("04_M_HDKT_A_202604.pdf", "d1", "aaaaaaaaaaaa"),   // đã nối theo mã Drive
            File("04_M_HDKT_B_202604.pdf", "d2", "bbbbbbbbbbbb"),   // cùng nội dung hợp đồng đã duyệt
            File("04_M_BBNT_C_202604.pdf", "d3", "cccccccccccc"),   // biên bản đã duyệt
            File("04_M_HDKT_D_202604.pdf", "d4", "dddddddddddd"),
            File("04_M_BG_E_202604.pdf", "d5", "eeeeeeeeeeee"),     // báo giá không cần duyệt
            File("04_M_HDKT_F_202604.docx", "d6", "ffffffffffff")   // web không đọc được loại này
        ], [Contract("d1", "BBBBBBBBBBBB")], [milestone]);
        Assert.Equal("d4", Assert.Single(waiting).DriveFileId);
    }

    [Fact]
    public void ContractRightsFollowTheCompanyAndTheAction()
    {
        static bool Allows(string method, string action, params string[] rights)
        {
            var http = new DefaultHttpContext();
            http.Request.Method = method;
            http.Request.RouteValues["taxCode"] = Mst;
            var w = new Workspace(Guid.NewGuid(), "A", "ACCOUNTANT", new HashSet<string>(),
                new Dictionary<string, HashSet<string>> { [Mst] = [.. rights] });
            return WorkspaceGate.Allows(w, http.Request, new ControllerActionDescriptor { ControllerName = "CFlow", ActionName = action });
        }
        Assert.True(Allows("GET", "ListWaiting", "DRIVE:READ"));
        Assert.False(Allows("GET", "ListWaiting"));
        Assert.True(Allows("POST", "PreviewBatch", "DRIVE:WRITE"));
        Assert.True(Allows("POST", "ApproveBatch", "DRIVE:WRITE"));
        Assert.False(Allows("POST", "ApproveBatch", "DRIVE:READ"));

        Assert.Contains(ETaxClientStreamKeys.Contracts, ETaxClientSyncService.ResolveAllowedStreams(new HashSet<string> { "DRIVE:READ" }));
        Assert.DoesNotContain(ETaxClientStreamKeys.Contracts, ETaxClientSyncService.ResolveAllowedStreams(new HashSet<string>()));
    }

    /// <summary>Drive giả trong bộ nhớ, giữ đúng nội dung từng file theo khóa quản lý.</summary>
    public class FakeDrive : DispatchProxy
    {
        public readonly Dictionary<string, (string Id, string Name, byte[] Bytes, string Category)> Files = [];
        public bool FailDownload;

        protected override object? Invoke(MethodInfo? m, object?[]? a)
        {
            switch (m!.Name)
            {
                case "FindManagedFileAsync":
                    return Task.FromResult(Files.TryGetValue(a![2] + "|" + a[3], out var f)
                        ? new ManagedDriveFileMeta(f.Id, f.Name, f.Bytes.Length, Stamp, new Dictionary<string, string>()) : null);
                case "UpsertManagedFileAsync":
                    var key = a![3] + "|" + a[4];
                    using (var ms = new MemoryStream())
                    {
                        ((Stream)a[7]!).CopyTo(ms);
                        var id = Files.TryGetValue(key, out var old) ? old.Id : "file" + (Files.Count + 1);
                        Files[key] = (id, (string)a[5]!, ms.ToArray(), (string)a[2]!);
                        return Task.FromResult(new DriveVaultFileDto(id, (string)a[5]!, (string)a[6]!, ms.Length, (string)a[2]!, Stamp, null));
                    }
                case "DownloadFileAsync":
                    if (FailDownload) return Task.FromException<(Stream, string, string)>(new HttpRequestException("mang loi"));
                    var hit = Files.Values.First(x => x.Id == (string)a![1]!);
                    return Task.FromResult<(Stream Content, string FileName, string ContentType)>((new MemoryStream(hit.Bytes), hit.Name, "application/gzip"));
            }
            if (m.ReturnType == typeof(Task<string>)) return Task.FromResult("x");
            throw new NotSupportedException(m.Name);
        }
        public byte[] Package => Files.Single(x => x.Key.StartsWith(DriveSnapshotService.SnapshotAppPropertyKey)).Value.Bytes;
    }

    private sealed class Quota : IGoogleDriveQuotaClient
    {
        public Task<QuotaEvaluationResult> EvaluateQuotaAsync(string? accessToken, long? reportedLimitBytes, long? reportedUsageBytes, CancellationToken ct = default) =>
            Task.FromResult(new QuotaEvaluationResult(100, 1, 99, true, "OK", ""));
    }

    private static byte[] MbStatement()
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Sheet1");
        ws.Cell("H1").Value = "NGÂN HÀNG TMCP QUÂN ĐỘI";
        ws.Cell("C2").Value = "Từ ngày/From:01/04/2026 00:00:00 Đến ngày/To:30/04/2026 23:59:59";
        ws.Cell("H4").Value = "Tài khoản/Account No: 5862568888\nLoại tiền/Currency: VND";
        string[] head = ["STT", "NGÀY GIAO DỊCH", "NGÀY HẠCH TOÁN", "PHÁT SINH NỢ", "PHÁT SINH CÓ", "SỐ DƯ", "ĐƠN VỊ THỤ HƯỞNG/ĐƠN VỊ CHUYỂN", "NỘI DUNG", "BÚT TOÁN"];
        for (var i = 0; i < head.Length; i++) ws.Cell(7, i + 1).Value = head[i];
        ws.Cell("A8").Value = 1; ws.Cell("B8").Value = "05/04/2026 09:00:00"; ws.Cell("C8").Value = "05/04/2026";
        ws.Cell("D8").Value = 0; ws.Cell("E8").Value = 5000000; ws.Cell("F8").Value = 15000000;
        ws.Cell("G8").Value = "KHACH HANG B"; ws.Cell("H8").Value = "THU TIEN HANG"; ws.Cell("I8").Value = "FT1";
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    [LocalDbFact]
    public async Task StatementsAndContractsReachDriveAndSurviveEveryPackageWrite()
    {
        var instance = "THL_DocSync_" + Guid.NewGuid().ToString("N");
        var dir = Directory.CreateTempSubdirectory("doc-sync-").FullName;
        RunLocalDb("create", instance);
        try
        {
            RunLocalDb("start", instance);
            var cs = $@"Server=(localdb)\{instance};Database=HUNG_DB3;Integrated Security=true;TrustServerCertificate=true;Pooling=false;Connect Timeout=60";
            await using (var master = new SqlConnection(cs.Replace("=HUNG_DB3;", "=master;")))
            {
                await master.OpenAsync();
                using var create = master.CreateCommand();
                create.CommandText = $"CREATE DATABASE HUNG_DB3 ON (NAME='d',FILENAME=N'{dir}\\d.mdf') LOG ON (NAME='l',FILENAME=N'{dir}\\l.ldf')";
                await create.ExecuteNonQueryAsync();
            }
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:IdentityDb"] = cs }).Build();
            var repo = new SqlIdentityRepository(config, NullLogger<SqlIdentityRepository>.Instance);
            await repo.EnsureInitializedAsync();
            var org = Guid.NewGuid();
            var dp = new EphemeralDataProtectionProvider();
            await using (var conn = new SqlConnection(cs))
            {
                await conn.OpenAsync();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    DECLARE @acc uniqueidentifier=NEWID(), @vault uniqueidentifier=NEWID();
                    INSERT core.Organizations(OrgId,OrgCode,OrgName) VALUES(@org,'A','A');
                    INSERT core.Companies(OrgId,TaxCode,CompanyName) VALUES(@org,@mst,'A');
                    INSERT storage.DriveAccounts(DriveAccountId,OrgId,GoogleSub,OwnerEmail,EncryptedRefreshToken) VALUES(@acc,@org,'v','v@example.test',@cipher);
                    INSERT storage.DriveVaults(VaultId,OrgId,DriveAccountId,VaultName,DriveRootFolderId) VALUES(@vault,@org,@acc,'t','root');
                    INSERT storage.CompanyVaults(OrgId,CompanyTaxCode,VaultId,DriveRootFolderId) VALUES(@org,@mst,@vault,'root');
                    """;
                cmd.Parameters.AddWithValue("@org", org);
                cmd.Parameters.AddWithValue("@mst", Mst);
                cmd.Parameters.AddWithValue("@cipher", dp.CreateProtector("THL.Drive.v1", org.ToString()).Protect("fake"));
                await cmd.ExecuteNonQueryAsync();
            }

            var storage = DispatchProxy.Create<IGoogleDriveStorageClient, FakeDrive>();
            var drive = (FakeDrive)(object)storage;
            var bank = new LocalJsonBankStatementRepository(Path.Combine(dir, "bank.json"));
            var cflow = new LocalJsonCFlowRepository(Path.Combine(dir, "cflow.json"));
            var snapshots = new DriveSnapshotService(repo, storage, new Quota(), dp, NullLogger<DriveSnapshotService>.Instance, modules: [new BankSnapshotStreams(bank), new ContractSnapshotStreams(cflow)]);
            var vault = (await repo.ResolveDrive(org, Mst, null, default))!.Value.Key;
            var bankService = new BankStatementDriveService(repo, storage, new Quota(), dp, bank, snapshots);

            // Gói thuế có sẵn, rồi gửi sao kê: cả hai phần cùng nằm trong gói.
            await snapshots.PublishServerSnapshotAsync(org, vault, Mst, Gzip(TaxOnly("inv1")), 1, 4, null);
            var good = await bankService.UploadBatchAsync(org, "a", Mst, [("Sao ke 5862568888 T04.2026.xlsx", "", MbStatement(), null)]);
            Assert.Equal((1, 0), (good.Succeeded, good.Failed));
            Assert.Equal(["inv1"], Ids(Read(drive.Package), "invoices"));
            Assert.Single(Ids(Read(drive.Package), "bank_transactions"));

            // PDF cùng kỳ bị từ chối, giao dịch và số file trên Drive giữ nguyên.
            var before = drive.Files.Count;
            var bad = await bankService.UploadBatchAsync(org, "a", Mst,
                [("MB 5862568888 T04.2026.pdf", "", [1, 2, 3], new BankStatementOverrideDto(BankCode: "MB", AccountNumber: "5862568888", Year: 2026, Month: 4))]);
            Assert.Equal((0, 1), (bad.Succeeded, bad.Failed));
            Assert.Contains("Excel", bad.Items[0].Error);
            Assert.Equal(before, drive.Files.Count);
            Assert.Single(await bank.GetTransactionsAsync(Mst));

            // Gửi hợp đồng: cùng tên khác nội dung thì hai file, gửi lại cùng nội dung thì dùng lại file cũ.
            var ctrl = new DriveController(repo, storage, new Quota(), dp) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
            ctrl.HttpContext.Items[typeof(Workspace)] = new Workspace(org, "A", "OWNER", new HashSet<string>(), new Dictionary<string, HashSet<string>>());
            ctrl.HttpContext.Items["actor"] = "a";
            async Task<StepDocumentUploadItemResult> Send(byte[] bytes)
            {
                var file = new FormFile(new MemoryStream(bytes), 0, bytes.Length, "files", "scan.pdf") { Headers = new HeaderDictionary(), ContentType = "application/pdf" };
                var ok = Assert.IsType<OkObjectResult>(await ctrl.UploadStepDocuments(Mst, "STEP4", [file],
                    """[{"docType":"HDKT","year":2026,"month":4,"fromContract":true}]"""));
                return Assert.IsType<StepDocumentBatchUploadResult>(ok.Value).Items[0];
            }
            var first = await Send([1]);
            var second = await Send([2]);
            var again = await Send([1]);
            Assert.NotEqual(first.DriveFileId, second.DriveFileId);
            Assert.Equal(first.DriveFileId, again.DriveFileId);
            var stored = await repo.StoredFilesAsync(org, Mst, "04_HoSoHopDong", default);
            Assert.Equal(2, stored.Count);
            Assert.Equal(2, WaitingDocuments.Find(stored, [], []).Count);

            // Duyệt xong: hợp đồng vào gói, không còn nằm trong danh sách chờ.
            await cflow.UpsertContractAsync(Contract(first.DriveFileId, ""));
            await snapshots.RefreshModuleStreamsAsync(org, "a", Mst);
            Assert.Equal(["C1"], Ids(Read(drive.Package), "cflow_contracts"));
            Assert.DoesNotContain("rat dai", Read(drive.Package).ToJsonString());
            Assert.Equal(second.DriveFileId, Assert.Single(WaitingDocuments.Find(stored, await cflow.GetContractsAsync(Mst), [])).DriveFileId);

            // Đồng bộ hóa đơn và trình duyệt ghi lại gói: trước đây hai việc này làm mất phần sao kê.
            await snapshots.PublishServerSnapshotAsync(org, vault, Mst, Gzip(TaxOnly("inv2")), 1, 4, null);
            AssertComplete("inv2");
            await snapshots.UploadSnapshotAsync(org, "a", Mst, Gzip(TaxOnly("inv3")), 1, 4, null);
            AssertComplete("inv3");

            // Drive lỗi lúc đọc gói cũ thì báo lỗi, không ghi đè gói bằng bản thiếu phần thuế.
            var kept = drive.Package;
            drive.FailDownload = true;
            try { await snapshots.RefreshModuleStreamsAsync(org, "a", Mst); } catch (HttpRequestException) { }
            Assert.Equal(kept, drive.Package);

            void AssertComplete(string invoice)
            {
                var package = Read(drive.Package);
                Assert.Equal([invoice], Ids(package, "invoices"));
                Assert.Single(Ids(package, "bank_transactions"));
                Assert.Equal(["C1"], Ids(package, "cflow_contracts"));
            }
        }
        finally
        {
            RunLocalDb("stop", instance);
            RunLocalDb("delete", instance);
            Directory.Delete(dir, true);
        }
    }

    private sealed class LocalDbFactAttribute : FactAttribute
    {
        public LocalDbFactAttribute()
        {
            if (!OperatingSystem.IsWindows() || !(Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Any(d => File.Exists(Path.Combine(d, "SqlLocalDB.exe"))))
                Skip = "SQL Server LocalDB is unavailable on this host.";
        }
    }

    private static void RunLocalDb(string command, string instance)
    {
        using var proc = Process.Start(new ProcessStartInfo("SqlLocalDB.exe") { ArgumentList = { command, instance }, UseShellExecute = false, CreateNoWindow = true })!;
        Assert.True(proc.WaitForExit(120000));
        Assert.Equal(0, proc.ExitCode);
    }
}
