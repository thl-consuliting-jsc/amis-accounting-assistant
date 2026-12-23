using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using AmisAssistant.Server.Modules.Identity.Application;
using AmisAssistant.Server.Modules.Identity.Contracts;
using AmisAssistant.Server.Modules.Identity.Endpoints;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

public sealed class DriveArchiveTests
{
    private static bool Allows(Workspace workspace, string mst = "111", string method = "DELETE")
    {
        var request = new DefaultHttpContext().Request;
        request.Method = method;
        request.RouteValues["taxCode"] = mst;
        request.Headers["X-Email"] = "root@example.test";
        return WorkspaceGate.Allows(workspace, request,
            new ControllerActionDescriptor { ControllerName = "Drive", ActionName = "Archive" });
    }

    [Fact]
    public async Task T08_UnauthenticatedRequestIsRejectedBeforeRepositoryLookup()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "DELETE";
        context.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(
            new ControllerActionDescriptor { ControllerName = "Drive", ActionName = "Archive" }), "Archive"));
        var auth = new GoogleAuthService(new ConfigurationBuilder().Build(), new DriveHandler(), null!,
            new EphemeralDataProtectionProvider());
        var gate = new WorkspaceGate(_ => throw new InvalidOperationException("Unexpected dispatch"));
        await gate.InvokeAsync(context, auth, null!);
        Assert.Equal(StatusCodes.Status401Unauthorized,context.Response.StatusCode);
    }

    [Fact]
    public void T08_OnlyOrganizationRootCanArchiveInAssignedCompany()
    {
        var owner = new Workspace(Guid.NewGuid(), "A", "OWNER", [], new() { ["111"] = ["DRIVE:READ", "DRIVE:WRITE"] });
        Assert.False(Allows(owner));
        var root = owner with { IsDriveRoot = true };
        Assert.True(Allows(root));
        Assert.False(Allows(root, "222"));
        Assert.False(Allows(root, method: "GET"));
        Assert.False(Allows(root with { Companies = new() { ["111"] = ["DRIVE:READ"] } }));
    }

    [Theory]
    [InlineData("item")]
    [InlineData("archive")]
    public async Task T10_SharedOrUnverifiableResourcesAreNotMoved(string shared)
    {
        var fake = new DriveHandler { Shared = shared };
        var drive = new GoogleDriveStorageClient(fake, new ConfigurationBuilder().Build());
        await Assert.ThrowsAsync<DriveArchiveConflict>(() =>
            drive.MoveToArchiveAsync("fake", "item", "original", "archive", default));
        Assert.Equal(0, fake.Moves);
    }

    [Fact]
    public async Task T11_AmbiguousResponseRechecksParentBeforeRetry()
    {
        var fake = new DriveHandler { FailAfterMove = true };
        var drive = new GoogleDriveStorageClient(fake, new ConfigurationBuilder().Build());
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            drive.MoveToArchiveAsync("fake", "item", "original", "archive", default));
        await drive.MoveToArchiveAsync("fake", "item", "original", "archive", default);
        Assert.Equal(1, fake.Moves);
        Assert.Equal("archive", fake.Parent);
    }

    // This fixture always creates its own instance. Never use the application's configured database.
    [LocalDbFact]
    public async Task T08_To_T11_ControllerAndSqlArchiveLifecycle()
    {
        var instance = "THL_Archive_" + Guid.NewGuid().ToString("N");
        RunLocalDb("create", instance);
        try
        {
            RunLocalDb("start", instance);
            var cs = $@"Server=(localdb)\{instance};Database=HUNG_DB3;Integrated Security=true;TrustServerCertificate=true;Pooling=false";
            await using (var master = new SqlConnection(cs.Replace("=HUNG_DB3;", "=master;")))
            {
                await master.OpenAsync();
                var files = Path.Combine(Path.GetTempPath(), instance).Replace("'", "''");
                using var create = master.CreateCommand();
                create.CommandText = $"CREATE DATABASE HUNG_DB3 ON (NAME='archive',FILENAME=N'{files}.mdf') LOG ON (NAME='archive_log',FILENAME=N'{files}.ldf')";
                await create.ExecuteNonQueryAsync();
            }
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:IdentityDb"] = cs, ["GoogleOAuth:ClientId"] = "fake", ["GoogleOAuth:ClientSecret"] = "fake"
            }).Build();
            var repo = new SqlIdentityRepository(config, NullLogger<SqlIdentityRepository>.Instance);
            await repo.EnsureInitializedAsync();
            var org = Guid.NewGuid();
            var vault = Guid.NewGuid();
            var dp = new EphemeralDataProtectionProvider();
            var cipher = dp.CreateProtector("THL.Drive.v1", org.ToString()).Protect("fake");
            await using var conn = new SqlConnection(cs);
            await conn.OpenAsync();
            async Task<int> Sql(string sql)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = sql;
                cmd.Parameters.AddWithValue("@org", org);
                cmd.Parameters.AddWithValue("@vault", vault);
                cmd.Parameters.AddWithValue("@cipher", cipher);
                return Convert.ToInt32(await cmd.ExecuteScalarAsync());
            }
            await Sql("""
                DECLARE @acc uniqueidentifier=NEWID(), @other uniqueidentifier=NEWID();
                INSERT core.Organizations(OrgId,OrgCode,OrgName) VALUES(@org,'A','A'),(@other,'B','B');
                INSERT core.Companies(OrgId,TaxCode,CompanyName) VALUES(@org,'111','A'),(@org,'112','A2'),(@other,'222','B');
                INSERT core.OrganizationMembers(OrgId,GoogleSub,Email,DisplayName,Status,PrimaryRoleCode,IsSuperAdmin)
                VALUES(@org,'root','root@example.test','Root','ACTIVE','OWNER',1),
                      (@org,'admin','admin@example.test','Admin','ACTIVE','OWNER',0),
                      (@other,'other','other@example.test','Other','ACTIVE','OWNER',1);
                INSERT storage.DriveAccounts(DriveAccountId, OrgId, GoogleSub, OwnerEmail, EncryptedRefreshToken, StorageQuotaUsageBytes)
                VALUES(@acc,@org,'vault','vault@example.test',@cipher,123456);
                INSERT storage.DriveVaults(VaultId,OrgId,DriveAccountId,VaultName,DriveRootFolderId)
                VALUES(@vault,@org,@acc,'test','root');
                INSERT storage.CompanyVaults(OrgId,CompanyTaxCode,VaultId,DriveRootFolderId) VALUES(@org,'111',@vault,'root');
                """);
            var file = new DriveVaultFileDto("item","sample.pdf","application/pdf",42,DriveVaultCategories.RawInput,null,null);
            await repo.RecordDocument(org, "admin", "111", vault, file, "hash", default);
            var doc = Assert.Single(await repo.Documents(org,"111",default));
            var fake = new DriveHandler();
            var storage = new GoogleDriveStorageClient(fake,config);
            var worker = new DriveArchiveService(repo,storage,dp,NullLogger<DriveArchiveService>.Instance);
            var ctrl = new DriveController(repo,storage,null!,dp) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
            async Task<Workspace> Authenticate(string actor, string? email=null)
            {
                var scopes = await repo.AccessAsync(new(actor,email ?? actor+"@example.test","",null,null,null),false,default);
                var current = Assert.Single(scopes);
                ctrl.HttpContext.Items[typeof(Workspace)] = current;
                ctrl.HttpContext.Items["actor"] = actor;
                return current;
            }
            Assert.False(Allows(await Authenticate("admin")));
            Assert.Equal(403, Assert.IsType<StatusCodeResult>(await ctrl.Archive("111",doc.Id,worker,default)).StatusCode);
            Assert.False(Assert.Single(Assert.IsAssignableFrom<IEnumerable<StoredDocument>>(
                Assert.IsType<OkObjectResult>(await ctrl.List("111")).Value)).CanArchive);
            Assert.False(Allows(await Authenticate("root","wrong@example.test")));
            Assert.False(Allows(await Authenticate("other")));
            Assert.IsType<NotFoundResult>(await ctrl.Archive("222",doc.Id,worker,default));
            Assert.True(Allows(await Authenticate("root")));
            Assert.True(Assert.Single(Assert.IsAssignableFrom<IEnumerable<StoredDocument>>(
                Assert.IsType<OkObjectResult>(await ctrl.List("111")).Value)).CanArchive);
            Assert.IsType<NotFoundResult>(await ctrl.Archive("112",doc.Id,worker,default));
            Assert.Equal(0,fake.Moves);
            fake.Shared = "item";
            Assert.IsType<ConflictObjectResult>(await ctrl.Archive("111",doc.Id,worker,default));
            Assert.Single(await repo.Documents(org,"111",default));
            fake.Shared = null;
            fake.FailBeforeMove = true;
            Assert.IsType<ObjectResult>(await ctrl.Archive("111",doc.Id,worker,default));
            Assert.Equal(0,fake.Moves);
            Assert.Empty(await repo.Documents(org,"111",default));
            fake.FailBeforeMove = false;
            // Simulate DB failure after the external write, then restart reconciliation.
            await Sql("ALTER TABLE storage.FileManifests ADD CONSTRAINT SimulatedFailure CHECK(ArchivedAtUtc IS NULL)");
            await worker.ReconcileAsync(default);
            Assert.Equal(1, fake.Moves);
            Assert.Equal(1,await Sql("SELECT COUNT(*) FROM storage.FileManifests WHERE ArchiveError='SqlException' AND ArchivedAtUtc IS NULL"));
            await Sql("ALTER TABLE storage.FileManifests DROP CONSTRAINT SimulatedFailure");
            await worker.ReconcileAsync(default);
            Assert.Equal(1,fake.Moves);
            Assert.Equal("archive",fake.Parent);
            Assert.IsType<NoContentResult>(await ctrl.Archive("111",doc.Id,worker,default));
            Assert.IsType<NotFoundResult>(await ctrl.Download("111",doc.Id));
            Assert.IsType<NotFoundResult>(await ctrl.Preview("111",doc.Id));
            Assert.Empty(await repo.Documents(org,"111",default));
            Assert.False(await repo.Exists(org,"111","hash",default));
            Assert.Equal(1, await Sql("SELECT COUNT(*) FROM audit.StorageLogs WHERE Action='ARCHIVE_FILE' AND ActorSub='root'"));
            Assert.Equal(1, await Sql("SELECT COUNT(*) FROM storage.FileManifests WHERE ArchivedAtUtc IS NOT NULL AND ArchiveOriginalParent='original' AND ArchiveFolderId='archive'"));
            Assert.Equal(123456, await Sql("SELECT StorageQuotaUsageBytes FROM storage.DriveAccounts WHERE OrgId=@org"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                repo.RecordDocument(org,"admin","111",vault,file,"hash",default));
            await Assert.ThrowsAsync<SqlException>(() =>
                repo.UpsertManagedDocumentAsync(org,"admin","111",vault,file,"hash","SYNC","test",default));
            Assert.Empty(await repo.Documents(org,"111",default));
            await repo.RecordDocument(org,"admin","111",vault,file with { FileId="replacement" },"hash",default);
            var replacement = Assert.Single(await repo.Documents(org,"111",default));
            Assert.NotEqual(doc.Id,replacement.Id);
            fake.Parent = "original";
            var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
                ctrl.Archive("111",replacement.Id,worker,default)));
            Assert.All(results, result => Assert.IsType<NoContentResult>(result));
            Assert.Equal(2,fake.Moves);
            Assert.Equal(2,await Sql("SELECT COUNT(*) FROM audit.StorageLogs WHERE Action='ARCHIVE_FILE'"));
            await repo.RecordDocument(org,"admin","111",vault,
                file with { FileId="backup", FolderCategory=DriveVaultCategories.PgliteSnapshots },"other",default);
            var backup = Assert.Single(Assert.IsAssignableFrom<IEnumerable<StoredDocument>>(
                Assert.IsType<OkObjectResult>(await ctrl.List("111")).Value));
            Assert.False(backup.CanArchive);
            Assert.IsType<NotFoundResult>(await ctrl.Archive("111",backup.Id,worker,default));
            await Sql("UPDATE core.OrganizationMembers SET ExpiresAtUtc=DATEADD(day,-1,SYSUTCDATETIME()) WHERE GoogleSub='root'");
            Assert.Empty(await repo.AccessAsync(new("root","root@example.test","",null,null,null),false,default));
        }
        finally
        {
            RunLocalDb("stop", instance);
            RunLocalDb("delete", instance);
            File.Delete(Path.Combine(Path.GetTempPath(), instance + ".mdf"));
            File.Delete(Path.Combine(Path.GetTempPath(), instance + ".ldf"));
        }
    }

    private sealed class LocalDbFactAttribute : FactAttribute
    {
        public LocalDbFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("THL_TEST_LOCALDB") != "1" || !OperatingSystem.IsWindows() || !(Environment.GetEnvironmentVariable("PATH") ?? "")
                .Split(';').Any(d => File.Exists(Path.Combine(d, "SqlLocalDB.exe"))))
                Skip = "Set THL_TEST_LOCALDB=1 to run the SQL Server Express LocalDB integration test.";
        }
    }

    private static void RunLocalDb(string command, string instance)
    {
        using var proc = Process.Start(new ProcessStartInfo("SqlLocalDB.exe")
        {
            ArgumentList = {command, instance}, UseShellExecute = false, CreateNoWindow = true
        })!;
        Assert.True(proc.WaitForExit(60000));
        Assert.Equal(0,proc.ExitCode);
    }

    private sealed class DriveHandler : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, false);
        public string? Shared;
        public string Parent = "original";
        public int Moves;
        public bool FailAfterMove, FailBeforeMove;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken cancellationToken)
        {
            static Task<HttpResponseMessage> Reply(object value) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = JsonContent.Create(value) });
            var uri = req.RequestUri!;
            if (uri.Host == "oauth2.googleapis.com") return Reply(new { access_token = "test" });
            if (uri.AbsolutePath.EndsWith("/files")) return Reply(new { files = new[] { new { id="archive" } } });
            var id = uri.Segments[^1];
            if (req.Method == HttpMethod.Patch)
            {
                Assert.True(id is "item" or "replacement");
                Assert.Contains("addParents=archive",uri.Query);
                Assert.Contains("removeParents=original",uri.Query);
                if(FailBeforeMove) throw new HttpRequestException();
                Parent = "archive";
                Moves++;
                if (FailAfterMove) throw new HttpRequestException();
            }
            else Assert.Equal(HttpMethod.Get,req.Method);
            return Reply(new {
                id, ownedByMe=true, shared=Shared==id, trashed=false,
                mimeType = id is "item" or "replacement" ? "application/pdf" : "application/vnd.google-apps.folder",
                permissions = new[] { new { role = "owner" } },
                parents = new[] { id switch { "item" or "replacement"=>Parent, "original"=>"root", _=>"my-drive" } }
            });
        }
    }
}
