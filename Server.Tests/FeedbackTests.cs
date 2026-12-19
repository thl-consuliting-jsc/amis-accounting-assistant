using System.Text;
using AmisAssistant.Server.Modules.Identity.Application;
using AmisAssistant.Server.Modules.Identity.Contracts;
using AmisAssistant.Server.Modules.Identity.Endpoints;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Server.Tests;

public sealed class FeedbackTests
{
    // 1x1 transparent PNG
    private static readonly byte[] SamplePngBytes = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");

    [Fact]
    public void FeedbackPayloadCodec_CompressesTextAndRoundTripsImage()
    {
        var textBytes = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("Hóa đơn điện tử THL - báo lỗi đồng bộ tờ khai 0111491628.\n", 80)));
        var (textEnc, textData) = FeedbackPayloadCodec.Encode(textBytes);

        Assert.Equal(FeedbackPayloadCodec.GzipBase64, textEnc);
        Assert.True(textData.Length < textBytes.Length / 4, $"Expected strong GZIP_B64 compression, got {textData.Length} chars for {textBytes.Length} bytes.");
        Assert.Equal(textBytes, FeedbackPayloadCodec.Decode(textEnc, textData));

        var (imgEnc, imgData) = FeedbackPayloadCodec.Encode(SamplePngBytes);
        Assert.Equal(SamplePngBytes, FeedbackPayloadCodec.Decode(imgEnc, imgData));
    }

    [Fact]
    public async Task FeedbackController_EndToEndUploadEncodeAndSuperAdminDecode_WithLocalDb()
    {
        var instance = Environment.GetEnvironmentVariable("THL_TEST_LOCALDB_INSTANCE");
        if (string.IsNullOrWhiteSpace(instance))
            return;

        const string dbName = "HUNG_DB3";
        string masterCs = $@"Server=(localdb)\{instance};Database=master;Integrated Security=true;TrustServerCertificate=true;Connect Timeout=15";
        string cs = $@"Server=(localdb)\{instance};Database={dbName};Integrated Security=true;TrustServerCertificate=true;Connect Timeout=15";
        string dbDir = Path.Combine(Path.GetTempPath(), $"thl-fb-db-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dbDir);
        string mdfPath = Path.Combine(dbDir, $"{dbName}.mdf").Replace("'", "''");
        string ldfPath = Path.Combine(dbDir, $"{dbName}_log.ldf").Replace("'", "''");

        try
        {
            await ExecSqlAsync(masterCs, $"""
                IF DB_ID(N'{dbName}') IS NULL
                CREATE DATABASE [{dbName}]
                ON PRIMARY (NAME = N'{dbName}', FILENAME = N'{mdfPath}')
                LOG ON (NAME = N'{dbName}_log', FILENAME = N'{ldfPath}');
                """);

            var cfg = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:IdentityDb"] = cs
                })
                .Build();

            var dp = DataProtectionProvider.Create("THL.Tests.Feedback");
            var repo = new SqlIdentityRepository(cfg, NullLogger<SqlIdentityRepository>.Instance);
            await repo.EnsureInitializedAsync();

            await ExecSqlAsync(cs, """
                IF COL_LENGTH('core.OrganizationMembers', 'IsSuperAdmin') IS NULL
                    ALTER TABLE core.OrganizationMembers ADD IsSuperAdmin BIT NOT NULL CONSTRAINT DF_fb_OrgMembers_IsSuperAdmin DEFAULT (0);
                """);

            var orgId = Guid.NewGuid();
            const string superSub = "sub-super-admin-1";
            const string staffSub = "sub-staff-1";

            await ExecSqlAsync(cs, $"""
                INSERT INTO core.Organizations (OrgId, OrgCode, OrgName, OrgType, MaxSeats)
                VALUES ('{orgId}', 'THL_TEST', N'THL Consulting', 'ACCOUNTING_FIRM', 50);
                INSERT INTO core.OrganizationMembers (MemberId, OrgId, GoogleSub, Email, DisplayName, PrimaryRoleCode, Status, IsSuperAdmin)
                VALUES
                    (NEWID(), '{orgId}', '{superSub}', 'super@thl.vn', N'Super Admin THL', 'OWNER', 'ACTIVE', 1),
                    (NEWID(), '{orgId}', '{staffSub}', 'nv1@thl.vn', N'Nhân viên A', 'ACCOUNTANT', 'ACTIVE', 0);
                """);

            var vault = new CompanyVaultService(new StubQuotaClient(), dp);
            var auth = new GoogleAuthService(cfg, new DummyHttpFactory(), vault, dp);

            // 1. Employee submits feedback with a message + PNG image + TXT report
            var staffCookie = auth.ProtectSession(staffSub, "nv1@thl.vn", "Nhân viên A", null);
            var staffController = CreateController(repo, auth, orgId, staffSub, "ACCOUNTANT", staffCookie);

            var txtBytes = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("Chi tiết lỗi tờ khai MST 0111192875 - dòng log mẫu.\n", 50)));
            var pngFormFile = new FormFile(new MemoryStream(SamplePngBytes), 0, SamplePngBytes.Length, "files", "screenshot.png")
            {
                Headers = new HeaderDictionary(),
                ContentType = "image/png"
            };
            var txtFormFile = new FormFile(new MemoryStream(txtBytes), 0, txtBytes.Length, "files", "log-loi.txt")
            {
                Headers = new HeaderDictionary(),
                ContentType = "text/plain"
            };

            var submitRes = await staffController.Submit(
                message: "Em gửi ảnh chụp và file log lỗi đồng bộ.",
                category: "BUG",
                taxCode: "0111192875",
                files: [pngFormFile, txtFormFile]);
            Assert.IsType<OkObjectResult>(submitRes);

            // 2. Regular employee cannot view inbox (403)
            var staffListRes = await staffController.List(CancellationToken.None);
            var staffObj = Assert.IsType<ObjectResult>(staffListRes);
            Assert.Equal(403, staffObj.StatusCode);

            // 3. Super Admin checks access, lists feedback, decodes image & file, updates status
            var superCookie = auth.ProtectSession(superSub, "super@thl.vn", "Super Admin THL", null);
            var superController = CreateController(repo, auth, orgId, superSub, "OWNER", superCookie);

            var listRes = Assert.IsType<OkObjectResult>(await superController.List(CancellationToken.None));
            var items = Assert.IsAssignableFrom<IReadOnlyList<EmployeeFeedbackDto>>(listRes.Value);
            Assert.Single(items);

            var fb = items[0];
            Assert.Equal("nv1@thl.vn", fb.SenderEmail);
            Assert.Equal("BUG", fb.Category);
            Assert.Equal("NEW", fb.Status);
            Assert.Equal(2, fb.Attachments.Count);

            var txtAtt = fb.Attachments.Single(a => a.FileName == "log-loi.txt");
            Assert.Equal(FeedbackPayloadCodec.GzipBase64, txtAtt.Encoding);
            Assert.True(txtAtt.EncodedChars < txtBytes.Length / 4);

            var pngAtt = fb.Attachments.Single(a => a.FileName == "screenshot.png");

            // Decode & verify exact original bytes for both attachments
            var pngDownload = Assert.IsType<FileContentResult>(
                await superController.DownloadFile(pngAtt.FileId, inline: true, CancellationToken.None));
            Assert.Equal("image/png", pngDownload.ContentType);
            Assert.Equal(SamplePngBytes, pngDownload.FileContents);

            var txtDownload = Assert.IsType<FileContentResult>(
                await superController.DownloadFile(txtAtt.FileId, inline: false, CancellationToken.None));
            Assert.Equal(txtBytes, txtDownload.FileContents);

            // Update status to RESOLVED
            var patchRes = Assert.IsType<OkObjectResult>(
                await superController.UpdateStatus(fb.FeedbackId, new UpdateFeedbackStatusRequest("RESOLVED"), CancellationToken.None));
            Assert.NotNull(patchRes.Value);

            var refreshed = Assert.IsAssignableFrom<IReadOnlyList<EmployeeFeedbackDto>>(
                Assert.IsType<OkObjectResult>(await superController.List(CancellationToken.None)).Value);
            Assert.Equal("RESOLVED", refreshed[0].Status);
        }
        finally
        {
            try
            {
                await ExecSqlAsync(masterCs, $"""
                    IF DB_ID(N'{dbName}') IS NOT NULL
                    BEGIN
                        ALTER DATABASE [{dbName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                        DROP DATABASE [{dbName}];
                    END;
                    """);
            }
            catch { }
            try { if (Directory.Exists(dbDir)) Directory.Delete(dbDir, recursive: true); } catch { }
        }
    }

    private static FeedbackController CreateController(
        SqlIdentityRepository repo,
        GoogleAuthService auth,
        Guid orgId,
        string actorSub,
        string role,
        string sessionCookie)
    {
        var controller = new FeedbackController(repo, auth);
        var ctx = new DefaultHttpContext();
        ctx.Request.Headers.Cookie = $"{GoogleAuthService.SessionCookieName}={sessionCookie}";
        ctx.Items[typeof(Workspace)] = new Workspace(orgId, "THL Consulting", role, new(), new());
        ctx.Items["actor"] = actorSub;
        controller.ControllerContext = new ControllerContext { HttpContext = ctx };
        return controller;
    }

    private static async Task ExecSqlAsync(string cs, string sql)
    {
        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }

    private sealed class DummyHttpFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    private sealed class StubQuotaClient : IGoogleDriveQuotaClient
    {
        public Task<QuotaEvaluationResult> EvaluateQuotaAsync(
            string? accessToken, long? reportedLimitBytes, long? reportedUsageBytes, CancellationToken ct = default)
            => Task.FromResult(new QuotaEvaluationResult(15L * 1024 * 1024 * 1024, 0, 15L * 1024 * 1024 * 1024, true, QuotaVerificationStatus.Sufficient10Gb, "OK"));
    }
}
