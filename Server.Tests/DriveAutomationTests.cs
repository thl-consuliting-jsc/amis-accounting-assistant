using System.Net;
using System.Text.Json;
using AmisAssistant.Server.Modules.Identity.Contracts;
using AmisAssistant.Server.Modules.Identity.Endpoints;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Server.Tests;

public class DriveAutomationTests
{
    [Fact]
    public void T04_NoManualRenameOrQuotaAction()
    {
        Assert.Null(typeof(DriveController).GetMethod("NormalizeFolderName"));
        Assert.Null(typeof(DriveController).GetMethod("RefreshQuota"));
    }

    [Theory]
    [InlineData("blank.pdf", 0)]
    [InlineData("large.xlsx", 25 * 1024 * 1024 + 1)]
    [InlineData("script.exe", 12)]
    [InlineData("invoice.pdf.exe", 12)]
    [InlineData("../doc.csv", 12)]
    [InlineData(".xlsx", 12)]
    public async Task T06_InvalidUploadStopsBeforeNetworkOrDatabase(string name, int size)
    {
        var controller = new DriveController(null!, null!, null!, null!);
        var file = new FormFile(Stream.Null, 0, size, "file", name);
        Assert.IsType<BadRequestObjectResult>(await controller.Upload("123", file));
    }
    [Theory]
    [InlineData("malformed")]
    [InlineData("quota-timeout")]
    public async Task T03_CoalesceReadsAndPreserveLastGoodQuotaOnFailure(string failure)
    {
        using var fake = new Provider();
        using var refresh = fake.Refresh();
        var requests = Enumerable.Range(0, 16).Select(_ => refresh.RefreshVaultWithDetailsAsync(
            fake.Org, fake.Vault, DateTime.UtcNow.AddHours(-5)));
        var outcomes = await Task.WhenAll(requests);
        Assert.Single(outcomes, o => o.Attempted);
        Assert.Equal(1, fake.QuotaReads);
        Assert.Equal(111L, fake.SavedUsage);
        fake.Failure = failure;
        refresh.MarkChanged(fake.Vault.Id);
        refresh.MarkChanged(fake.Vault.Id);
        Assert.Equal(0, await refresh.RefreshAllStaleVaultsAsync(TimeSpan.FromHours(2), onlyChanged: true));
        var failed = await refresh.RefreshVaultWithDetailsAsync(fake.Org, fake.Vault, DateTime.UtcNow);
        Assert.False(failed.Succeeded);
        Assert.False(failed.Attempted);
        Assert.NotNull(failed.ErrorMessage);
        Assert.Equal(111L, fake.SavedUsage);
        fake.Failure = "";
        fake.Usage = 222;
        refresh.MarkChanged(fake.Vault.Id);
        Assert.Equal(1, await refresh.RefreshAllStaleVaultsAsync(TimeSpan.FromHours(2), onlyChanged: true));
        Assert.Equal(222L, fake.SavedUsage);
        Assert.Equal(3, fake.QuotaReads);
        Assert.Equal(0, fake.Patches);
    }

    [Fact]
    public async Task T04_ScheduledScanNormalizesOnceOnSameIdRegardlessOfQuotaFreshness()
    {
        using var fake = new Provider();
        using var refresh = fake.Refresh();
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => refresh.RefreshAllStaleVaultsAsync(TimeSpan.FromHours(2))));
        Assert.Equal("Org A", fake.RootName);
        Assert.Equal(1, fake.Patches);
        Assert.Equal(0, fake.QuotaReads);
        Assert.Equal(0, fake.FileWrites);
        fake.RootName = "123-Previous";
        await refresh.RefreshAllStaleVaultsAsync(TimeSpan.FromHours(2));
        Assert.Equal("123-Company", fake.RootName);
        Assert.Equal(2, fake.Patches);
    }

    [Theory]
    [InlineData("conflict")]
    [InlineData("forbidden")]
    [InlineData("wrong-id")]
    [InlineData("unowned")]
    [InlineData("ambiguous")]
    public async Task T04_RejectUnsafeRootsAndLeaveContentsUntouched(string failure)
    {
        using var fake = new Provider { Failure = failure };
        using var refresh = fake.Refresh();
        await refresh.RefreshAllStaleVaultsAsync(TimeSpan.FromHours(2));
        Assert.Equal(0, fake.Patches);
        Assert.Equal(0, fake.FileWrites);
        Assert.Equal("Legacy", fake.RootName);
    }

    [Fact]
    public async Task T06_RejectUnknownDestinationAndSendExactly25MiB()
    {
        using var fake = new Provider();
        using var refresh = fake.Refresh();
        var file = File(new byte[25 * 1024 * 1024]);
        Assert.NotNull(DriveFileUpload.ValidationError(file, "wrong"));
        Assert.Null(DriveFileUpload.ValidationError(file, DriveVaultCategories.RawInput));
        var outcome = await fake.Send(file, refresh);
        Assert.False(outcome!.Duplicate);
        Assert.Equal(1, fake.ManifestWrites);
        Assert.Equal(1, fake.FileWrites);
        Assert.Equal(25L * 1024 * 1024, fake.SavedBytes);
    }

    [Fact]
    public async Task T07_ConcurrentUploadWritesOneFileAndOneManifest()
    {
        using var fake = new Provider();
        using var refresh = fake.Refresh();
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => fake.Send(File([5]), refresh)));
        Assert.Equal(5, results.Count(x => x!.Duplicate));
        Assert.Equal(1, fake.ManifestWrites);
        Assert.Equal(1, fake.FileWrites);
        fake.Usage = 333;
        Assert.Equal(1, await refresh.RefreshAllStaleVaultsAsync(TimeSpan.FromHours(2), onlyChanged: true));
        Assert.Equal(333L, fake.SavedUsage);
    }

    [Fact]
    public async Task T07_RecoveryAfterLostDriveResponseReusesSameFile()
    {
        using var fake = new Provider { Failure = "timeout" };
        using var refresh = fake.Refresh();
        await Assert.ThrowsAsync<TimeoutException>(() => fake.Send(File([5]), refresh));
        Assert.Equal(0, fake.ManifestWrites);
        fake.Failure = "";
        Assert.False((await fake.Send(File([5]), refresh))!.Duplicate);
        Assert.True((await fake.Send(File([5]), refresh))!.Duplicate);
        Assert.Equal(1, fake.ManifestWrites);
        Assert.Equal(1, fake.FileWrites);
    }

    private static FormFile File(byte[] bytes) => new(new MemoryStream(bytes), 0, bytes.Length, "file", "input.PDF");

    private sealed class Provider : HttpMessageHandler, IHttpClientFactory, IDriveMaintenanceStore
    {
        private readonly EphemeralDataProtectionProvider _protector = new();
        private readonly IConfiguration _config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["GoogleOAuth:ClientId"] = "id", ["GoogleOAuth:ClientSecret"] = "secret" }).Build();
        private readonly GoogleDriveStorageClient _storage;
        private readonly GoogleDriveQuotaClient _quota;
        public Guid Org { get; } = Guid.NewGuid();
        public VaultKey Vault { get; }
        public string RootName = "Legacy";
        public string Failure = "";
        public int QuotaReads, FileWrites, Patches, ManifestWrites;
        public long SavedUsage, SavedBytes, Usage = 111;
        private string? _manifestHash, _remoteHash;

        public Provider()
        {
            Vault = new(Guid.NewGuid(), "vault-root", _protector.CreateProtector("THL.Drive.v1", Org.ToString()).Protect("refresh"));
            _storage = new GoogleDriveStorageClient(this, _config);
            _quota = new GoogleDriveQuotaClient(this);
        }

        public DriveVaultQuotaRefreshService Refresh() => new(this, _storage, _quota, _protector, _config,
            NullLogger<DriveVaultQuotaRefreshService>.Instance);
        public HttpClient CreateClient(string name) => new(this, false);
        public Task<DriveUploadOutcome?> Send(IFormFile file, DriveVaultQuotaRefreshService refresh) =>
            new DriveFileUpload(this, _storage, _quota, refresh).SendAsync(Org, "actor", "123", file,
                DriveVaultCategories.RawInput, (_, _) => Task.FromResult("auth"), default);

        public Task<List<ActiveVaultRefreshTarget>> ListActiveVaultRefreshTargetsAsync(CancellationToken ct) =>
            Task.FromResult<List<ActiveVaultRefreshTarget>>([new(Org, Vault.Id, Vault.Root, Vault.Cipher, DateTime.UtcNow,
                Failure == "ambiguous" ? null : "Org A", "123", "Company")]);

        public Task SaveQuota(Guid org, Guid vault, QuotaEvaluationResult value, CancellationToken ct)
        {
            Assert.Equal(Org, org);
            Assert.Equal(Vault.Id, vault);
            SavedUsage = value.UsageBytes;
            return Task.CompletedTask;
        }

        public Task<(VaultKey Key, string FileId)?> ResolveDrive(Guid org, string mst, Guid? document, CancellationToken ct) =>
            Task.FromResult<(VaultKey, string)?>((Vault, ""));
        public Task<bool> Exists(Guid org, string mst, string hash, CancellationToken ct) => Task.FromResult(hash == _manifestHash);
        public Task RecordDocument(Guid org, string actor, string mst, Guid vault, DriveVaultFileDto file, string hash, CancellationToken ct)
        {
            Assert.Equal("file-id", file.FileId);
            Assert.Equal(_remoteHash, hash);
            _manifestHash = hash;
            SavedBytes = file.SizeBytes;
            ManifestWrites++;
            return Task.CompletedTask;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            static HttpResponseMessage Json(object data) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(data)) };
            var uri = req.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/token")) return Json(new { access_token = "auth" });
            Assert.Equal("auth", req.Headers.Authorization!.Parameter);
            if (uri.AbsolutePath.EndsWith("/about"))
            {
                Interlocked.Increment(ref QuotaReads);
                await Task.Yield();
                if (Failure == "quota-timeout") throw new TimeoutException();
                if (Failure == "malformed") return Json(new { storageQuota = new { } });
                return Json(new { storageQuota = new { limit = "99999999999", usage = Usage.ToString() } });
            }

            if (uri.AbsolutePath.EndsWith("/vault-root"))
            {
                if (req.Method == HttpMethod.Patch)
                {
                    using var metadata = JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct));
                    RootName = metadata.RootElement.GetProperty("name").GetString()!;
                    Patches++;
                    return Json(new { id = "vault-root", name = RootName });
                }
                if (Failure == "forbidden") return new(HttpStatusCode.Forbidden);
                return Json(new { id = Failure == "wrong-id" ? "other" : "vault-root", name = RootName,
                    parents = new[] { "parent" }, ownedByMe = Failure != "unowned", trashed = false,
                    mimeType = "application/vnd.google-apps.folder" });
            }

            if (req.Method == HttpMethod.Post && uri.AbsolutePath.StartsWith("/upload/"))
            {
                var parts = ((MultipartContent)req.Content!).ToArray();
                using var metadata = JsonDocument.Parse(await parts[0].ReadAsStringAsync(ct));
                _remoteHash = metadata.RootElement.GetProperty("appProperties").GetProperty("thlSha256").GetString();
                FileWrites++;
                if (Failure == "timeout") throw new TimeoutException();
                return Json(new { id = "file-id", name = "input.PDF", size = parts[1].Headers.ContentLength.ToString() });
            }
            var q = Uri.UnescapeDataString(uri.Query);
            if (q.Contains("'parent' in parents"))
                return Json(new { files = Failure == "conflict" ? new[] { new { id = "another" } } : [] });
            if (q.Contains("thlSha256"))
                return Json(new { files = _remoteHash != null
                    ? new[] { new { id = "file-id", name = "input.PDF", size = "1", sha256Checksum = _remoteHash } } : [] });
            if (q.Contains("in parents")) return Json(new { files = new[] { new { id = "child" } } });
            throw new InvalidOperationException("unexpected Drive request");
        }
    }
}
