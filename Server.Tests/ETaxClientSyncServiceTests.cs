using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using AmisAssistant.Server.BuildingBlocks.Architecture;
using AmisAssistant.Server.Modules.FdiEInvoice;
using AmisAssistant.Server.Modules.FdiEInvoice.Contracts;
using AmisAssistant.Server.Modules.FdiEInvoice.Manifest;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Server.Tests;

public sealed class ETaxClientSyncServiceTests
{
    [Theory]
    [InlineData("file")]
    [InlineData("notice")]
    [InlineData("attachment")]
    public async Task DeclarationEditsInvalidateTheClientEvenWhenCountsAreUnchanged(string field)
    {
        var path = Path.Combine(Path.GetTempPath(), $"thl-declarations-{Guid.NewGuid():N}.json");
        try
        {
            var repo = new LocalJsonFdiRepository(path);
            var service = new ETaxClientSyncService(repo, repo, new ZeroRetentionETaxSyncRelay());
            const string mst = "0111192875";
            const string stream = ETaxClientStreamKeys.Declarations;
            var doc = new ToKhaiMainEntity
            {
                Id = "test", MaGiaoDich = "tx", FileUrl = "old.pdf",
                ThongBao = [new() { Id = "notice", TieuDe = "Original" }],
                ToKhaiAttachments = [new() { Id = "att", TenTep = "first.xml" }]
            };
            async Task<ETaxStreamRevisionDto> State() =>
                (await service.GetSyncStateAsync(mst, new HashSet<string> { stream })).Streams[stream];
            await repo.UpsertToKhaiAsync(mst, [doc]);
            var before = await State();
            Assert.Equal(1, before.RowCount);
            Assert.Equal(before.Revision, (await State()).Revision);
            if (field == "file") doc.FileUrl = "new.pdf";
            if (field == "notice") doc.ThongBao[0].TieuDe = "Updated";
            if (field == "attachment") doc.ToKhaiAttachments[0].TenTep = "new.xml";
            await repo.UpsertToKhaiAsync(mst, [doc]);
            var after = await State();
            Assert.Equal(before.RowCount, after.RowCount);
            Assert.NotEqual(before.Revision, after.Revision);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task SyncStateAndBootstrapScopeStreamsByPermissionsAndPreserveFullEntityColumns()
    {
        var path = Path.Combine(Path.GetTempPath(), "etax-client-sync-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var repo = new LocalJsonFdiRepository(path);
            var relay = new ZeroRetentionETaxSyncRelay();
            var syncService = new ETaxClientSyncService(repo, repo, relay);

            const string mst = "0111192875";
            await repo.UpsertCompanyAsync(new CompanyAccountEntity
            {
                TaxCode = mst,
                CompanyName = "Công ty CP Xây dựng TP",
                TdtUsername = $"{mst}-ql"
            });

            await repo.UpsertInvoicesAsync(mst, new[]
            {
                new FdiInvoiceEntity
                {
                    Id = "inv-1",
                    CompanyTaxCode = mst,
                    InvoiceType = "PURCHASE",
                    Khmshdon = 1,
                    Khhdon = "C26TAA",
                    Shdon = 101,
                    Tdlap = new DateTime(2026, 12, 10),
                    Nky = "2026-12-10T09:15:00Z",
                    Mhdon = "MHD-001",
                    Dvtte = "USD",
                    Tgia = 25450,
                    Nbmst = "0100233583",
                    Nbten = "VPBank",
                    Nbdchi = "89 Láng Hạ, Đống Đa, Hà Nội",
                    Nbstkhoan = "1903888999",
                    Nbtnhang = "VPBank Hội Sở",
                    Nmmst = mst,
                    Nmten = "Công ty CP Xây dựng TP",
                    Nmdchi = "Cầu Giấy, Hà Nội",
                    Nmstkhoan = "0011009999",
                    Tgtcthue = 1_000_000,
                    Tgtthue = 100_000,
                    Ttcktmai = 50_000,
                    Tgtphi = 10_000,
                    Tgtttbso = 1_100_000,
                    Thttoan = "TM/CK",
                    Cqt = "10105",
                    Khmshdgoc = "1",
                    Khhdgoc = "C26T00",
                    Shdgoc = 88,
                    RelativeInvoiceGroupId = "grp-88",
                    TraCuuUrl = "https://hoadondientu.gdt.gov.vn",
                    TraCuuKey = "KEY-101",
                    TrangThaiHoatDongNNT = "NNT đang hoạt động",
                    Lines = new List<HdHhdVuEntity>
                    {
                        new()
                        {
                            Id = "line-1",
                            Stt = 1,
                            Tchat = 1,
                            Mhhdvu = "DV-NH-01",
                            Ten = "Dịch vụ ngân hàng",
                            Dvtinh = "Gói",
                            Sluong = 1,
                            Dgia = 1_050_000,
                            Tlckhau = 4.76,
                            Stckhau = 50_000,
                            Thtien = 1_000_000,
                            Ltsuat = "10%",
                            Tsuat = 10,
                            Tthue = 100_000
                        }
                    }
                }
            });
            await repo.ExtractSuppliersFromInvoicesAsync(mst);
            await repo.AddSyncHistoryAsync(new SyncHistoryEntity
            {
                Id = "hist-1",
                CompanyTaxCode = mst,
                DateFrom = new DateTime(2026, 12, 1),
                DateTo = new DateTime(2026, 12, 15),
                Description = "Đồng bộ hóa đơn mua vào T12/2026",
                TotalDocument = 1,
                SyncedDocument = 1,
                Status = "COMPLETED",
                DocumentTye = "PURCHASE_INVOICE",
                Type = "HDDT",
                CreatedAt = DateTime.UtcNow
            });

            await repo.UpsertToKhaiAsync($"{mst}-ql", new[]
            {
                new ToKhaiMainEntity
                {
                    Id = "tk-1",
                    ToKhaiId = "G12-001",
                    UserName = $"{mst}-ql",
                    TenTTHC = "Khai thuế GTGT",
                    MaGiaoDich = "G12-001",
                    ToKhai = "01/GTGT",
                    KyTinhThue = "Q4/2025",
                    LoaiToKhai = "Chính thức",
                    LanNop = "1",
                    LanBoSung = "0",
                    NgayNop = new DateTime(2026, 1, 13),
                    NoiNop = "Chi cục Thuế Khu vực I",
                    TrangThai = "Đã chấp nhận",
                    FileUrl = "vault://tk-1.xml",
                    Source = ToKhaiSourceConstants.DichVuCong,
                    ThongBao = new List<ThongBaoEntity>
                    {
                        new()
                        {
                            Id = "tb-1",
                            Stt = "1",
                            SoThongBao = "TB-2026-01",
                            TieuDe = "Thông báo chấp nhận hồ sơ khai thuế",
                            NgayGui = "13/01/2026",
                            NguoiGui = "TCT",
                            FileUrl = "vault://tb-1.xml"
                        }
                    },
                    ToKhaiAttachments = new List<ToKhaiAttachmentEntity>
                    {
                        new()
                        {
                            Id = "att-1",
                            MaTep = "PL01",
                            MaHso = "HS01",
                            TenTep = "PhuLuc_01_2_GTGT.xlsx",
                            DinhDangTep = "xlsx",
                            EcmId = "ECM-99",
                            FileUrl = "vault://att-1.xlsx"
                        }
                    }
                }
            });

            await repo.UpsertGiayNopTienAsync($"{mst}-ql", new[]
            {
                new GiayNopTienEntity
                {
                    Id = "gnt-1",
                    UserName = $"{mst}-ql",
                    MaGiaoDich = "GNT-001",
                    MaGiaoDichDs = "DS-001",
                    LanNop = "1",
                    SoGnt = "9901",
                    SoTien = "5500000",
                    LoaiTien = "VND",
                    TrangThai = "Nộp thuế thành công",
                    SoChungTu = "CT-9901",
                    NgayLapGNT = new DateTime(2026, 4, 20),
                    NganHang = "MBBank",
                    TaiKhoanNganHang = "05511223344",
                    CtuId = "CTU-01",
                    FileUrl = "vault://gnt-1.pdf"
                }
            });

            // Nhân sự chỉ có quyền ETAX:VIEW chỉ thấy declarations + sync_histories, tuyệt đối không rò rỉ invoices/suppliers/payment_vouchers
            var etaxOnlyStreams = ETaxClientSyncService.ResolveAllowedStreams(new HashSet<string> { "ETAX:VIEW" });
            var partialState = await syncService.GetSyncStateAsync(mst, etaxOnlyStreams);
            Assert.Equal(2, partialState.Streams.Count);
            Assert.True(partialState.Streams.ContainsKey(ETaxClientStreamKeys.Declarations));
            Assert.True(partialState.Streams.ContainsKey(ETaxClientStreamKeys.SyncHistories));
            Assert.False(partialState.Streams.ContainsKey(ETaxClientStreamKeys.Invoices));
            Assert.False(partialState.Streams.ContainsKey(ETaxClientStreamKeys.PaymentVouchers));

            // Nhân sự có đủ 3 quyền VIEW nhận đủ cả 5 luồng dữ liệu
            var fullStreams = ETaxClientSyncService.ResolveAllowedStreams(
                new HashSet<string> { "EINVOICE:VIEW", "ETAX:VIEW", "GNT:VIEW" });
            var fullState = await syncService.GetSyncStateAsync(mst, fullStreams);
            Assert.Equal(5, fullState.Streams.Count);
            Assert.Equal(4, fullState.SchemaVersion);

            var boot = await syncService.BuildBootstrapPackageAsync(mst, fullStreams);
            var gzBytes = Convert.FromBase64String(boot.CompressedPayloadBase64);
            var actualSha = Convert.ToHexString(SHA256.HashData(gzBytes)).ToLowerInvariant();
            Assert.Equal(boot.PayloadSha256, actualSha);

            using var ms = new MemoryStream(gzBytes);
            using var gz = new GZipStream(ms, CompressionMode.Decompress);
            using var doc = await JsonDocument.ParseAsync(gz);
            var streamsEl = doc.RootElement.GetProperty("streams");

            var invEl = streamsEl.GetProperty("invoices").GetProperty("rows")[0];
            Assert.Equal("89 Láng Hạ, Đống Đa, Hà Nội", invEl.GetProperty("nbdchi").GetString());
            Assert.Equal("1903888999", invEl.GetProperty("nbstkhoan").GetString());
            Assert.Equal("grp-88", invEl.GetProperty("relativeInvoiceGroupId").GetString());
            Assert.Equal(50_000, invEl.GetProperty("ttcktmai").GetDouble());
            var lineEl = invEl.GetProperty("lines")[0];
            Assert.Equal(50_000, lineEl.GetProperty("stckhau").GetDouble());
            Assert.Equal(10, lineEl.GetProperty("tsuat").GetDouble());

            var declEl = streamsEl.GetProperty("declarations").GetProperty("rows")[0];
            Assert.Single(declEl.GetProperty("notifications").EnumerateArray());
            Assert.Single(declEl.GetProperty("attachments").EnumerateArray());
            Assert.Equal("ECM-99", declEl.GetProperty("attachments")[0].GetProperty("ecmId").GetString());

            var gntEl = streamsEl.GetProperty("payment_vouchers").GetProperty("rows")[0];
            Assert.Equal("05511223344", gntEl.GetProperty("taiKhoanNganHang").GetString());

            Assert.Equal(1, streamsEl.GetProperty("suppliers").GetProperty("rows").GetArrayLength());
            Assert.Equal(1, streamsEl.GetProperty("sync_histories").GetProperty("rows").GetArrayLength());
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task MultiUserRelayKeepsDeltaPackagesAfterFirstUserAcknowledgesAndUpdatesRevisionOnFlagChange()
    {
        var path = Path.Combine(Path.GetTempPath(), "etax-delta-sync-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var repo = new LocalJsonFdiRepository(path);
            var relay = new ZeroRetentionETaxSyncRelay();
            var syncService = new ETaxClientSyncService(repo, repo, relay);
            var suite = new FdiSuiteService(
                repo,
                new StubHttpFactory(),
                new ConfigurationBuilder().Build(),
                syncRelay: relay,
                clientSync: syncService);

            const string mst = "0111192875";
            await repo.UpsertInvoicesAsync(mst, new[]
            {
                new FdiInvoiceEntity
                {
                    Id = "inv-flag-1",
                    CompanyTaxCode = mst,
                    InvoiceType = "SOLD",
                    Khmshdon = 1,
                    Khhdon = "C26TBB",
                    Shdon = 15,
                    Tdlap = new DateTime(2026, 12, 15),
                    Tgtttbso = 2_200_000
                }
            });

            var allowed = ETaxClientSyncService.ResolveAllowedStreams(new HashSet<string> { "EINVOICE:VIEW" });
            var beforeState = await syncService.GetSyncStateAsync(mst, allowed);
            var beforeRev = beforeState.Streams[ETaxClientStreamKeys.Invoices].Revision;

            Assert.True(await suite.UpdateFlagsAsync(mst, "inv-flag-1", rejected: true, nonDeductible: null, notForDeclaration: null));

            var afterState = await syncService.GetSyncStateAsync(mst, allowed);
            var afterRev = afterState.Streams[ETaxClientStreamKeys.Invoices].Revision;
            Assert.NotEqual(beforeRev, afterRev);
            Assert.Equal(1, afterState.LatestSequence);

            await relay.AcknowledgeClientAsync(mst, "user-a", 1);

            var pendingForUserB = await relay.GetPendingManifestAsync(mst, 0);
            Assert.Single(pendingForUserB);
            var pkgForUserB = await relay.PullStagingPackageAsync(mst, pendingForUserB[0].SequenceNumber);
            Assert.NotNull(pkgForUserB);
            Assert.Equal(afterRev, pkgForUserB!.Revision);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task MasterSchemaRegistryCoversAllSevenModulesAndPushesIncrementalMigrationsToClients()
    {
        var store = new InMemoryMasterSchemaStore();
        var coreDesc = new CorePlatformModuleDescriptor();
        var etaxDesc = new ETaxModuleDescriptor();
        IModuleDescriptor[] modules =
        [
            coreDesc,
            etaxDesc,
            new BankModuleDescriptor(),
            new AmisModuleDescriptor(),
            new AuditModuleDescriptor(),
            new CashflowModuleDescriptor(),
            new PortalModuleDescriptor()
        ];
        IClientMigrationProvider[] providers = [etaxDesc, coreDesc];

        var registry = new SystemArchitectureRegistry(
            modules,
            providers,
            new ConfigurationBuilder().Build(),
            store);

        await registry.InitializeMasterAsync();

        var manifestV4 = registry.GetManifest();
        Assert.Equal(4, manifestV4.DbSchemaVersion);
        Assert.Equal(7, manifestV4.Modules.Count);

        var status = await registry.GetMasterStatusAsync();
        Assert.Equal(7, status.TotalModules);
        Assert.Equal(4, status.TotalMigrations);
        Assert.True(status.TotalTables >= 29);

        // Khi Server Master DB đăng ký cấu trúc bảng/tác vụ mới (v5), phiên bản tự động tăng và đẩy delta DDL cho Client
        var added = await registry.RegisterCustomMigrationAsync(
            new RegisterClientMigrationRequest(
                ModuleId: "bank",
                Name: "bank_statement_ocr_batches",
                PostgresSql: "CREATE TABLE IF NOT EXISTS bank.statement_ocr_batches (id TEXT PRIMARY KEY, company_tax_code TEXT NOT NULL);",
                Description: "Thêm bảng lô đọc sao kê mới"),
            actor: "hungtrann2420@gmail.com");

        Assert.Equal(5, added.Version);
        Assert.Equal(5, registry.CurrentDbSchemaVersion);

        var deltaForExistingClient = registry.GetMigrationsAfter(4);
        Assert.Single(deltaForExistingClient);
        Assert.Equal("005_bank_statement_ocr_batches", deltaForExistingClient[0].Name);

        // ETaxClientSyncService tự động phản ánh SchemaVersion = 5 từ Server Master Registry
        var path = Path.Combine(Path.GetTempPath(), "etax-master-ver-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var repo = new LocalJsonFdiRepository(path);
            var syncService = new ETaxClientSyncService(repo, repo, new ZeroRetentionETaxSyncRelay(), registry);
            var state = await syncService.GetSyncStateAsync(
                "0111192875",
                ETaxClientSyncService.ResolveAllowedStreams(new HashSet<string> { "EINVOICE:VIEW" }));
            Assert.Equal(5, state.SchemaVersion);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private sealed class LocalDbFactAttribute : FactAttribute
    {
        public LocalDbFactAttribute()
        {
            if (!OperatingSystem.IsWindows() ||
                !((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
                    .Any(p => File.Exists(Path.Combine(p, "SqlLocalDB.exe")))))
                Skip = "SQL Server LocalDB is unavailable on this host.";
        }
    }

    private sealed class LiveMasterFactAttribute : FactAttribute
    {
        public LiveMasterFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("PROVISION_HUNG_DB4") != "1")
                Skip = "Live database provisioning requires explicit opt-in.";
        }
    }

    [LocalDbFact]
    public async Task SqlServerMasterSchemaRepositoryAutoCreatesDatabaseAndGeneratesPostgresDiffWhenMasterAltered()
    {
        string testDbName = "HUNG_DB4_TEST_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        string localMasterCs = $"Server=(localdb)\\MSSQLLocalDB;Initial Catalog=master;Trusted_Connection=True;TrustServerCertificate=True;Connect Timeout=60;";
        string testDbCs = $"Server=(localdb)\\MSSQLLocalDB;Initial Catalog={testDbName};Trusted_Connection=True;TrustServerCertificate=True;Connect Timeout=60;";

        try
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:MasterDb"] = testDbCs
                })
                .Build();

            var capturedLogs = new List<string>();
            var store = new SqlMasterSchemaRepository(config, new CapturingLogger<SqlMasterSchemaRepository>(capturedLogs));

            var coreDesc = new CorePlatformModuleDescriptor();
            var etaxDesc = new ETaxModuleDescriptor();
            IModuleDescriptor[] modules =
            [
                coreDesc,
                etaxDesc,
                new BankModuleDescriptor(),
                new AmisModuleDescriptor(),
                new AuditModuleDescriptor(),
                new CashflowModuleDescriptor(),
                new PortalModuleDescriptor()
            ];
            IClientMigrationProvider[] providers = [etaxDesc, coreDesc];

            var registry = new SystemArchitectureRegistry(modules, providers, config, store);
            await registry.InitializeMasterAsync();

            Assert.True(store.IsConnected, string.Join(" | ", capturedLogs));
            Assert.Equal(4, registry.CurrentDbSchemaVersion);

            var status = await registry.GetMasterStatusAsync();
            Assert.True(status.IsPersistenceConnected);
            Assert.Equal(7, status.TotalModules);
            Assert.Equal(4, status.TotalMigrations);
            Assert.True(status.TotalTables >= 28);

            // Mô phỏng DBA / Developer thêm cột mới vào etax.invoices và thêm bảng mới vào bank trên DB Master (main server)
            await using (var conn = new Microsoft.Data.SqlClient.SqlConnection(testDbCs))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    ALTER TABLE etax.invoices ADD accounting_review_note NVARCHAR(256) NULL;
                    CREATE TABLE bank.statement_ocr_jobs (
                        id NVARCHAR(64) NOT NULL PRIMARY KEY,
                        company_tax_code NVARCHAR(32) NOT NULL,
                        file_name NVARCHAR(256) NOT NULL DEFAULT (N''),
                        extra_json NVARCHAR(MAX) NOT NULL DEFAULT (N'{}'),
                        created_at DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME()
                    );";
                await cmd.ExecuteNonQueryAsync();
            }

            var (changed, prevVer, curVer, diffs) = await registry.SyncWithMasterDatabaseAsync("TEST_DBA");
            Assert.True(changed);
            Assert.Equal(4, prevVer);
            Assert.Equal(6, curVer);
            Assert.Equal(2, diffs.Count);

            var newMigrationsForClient = registry.GetMigrationsAfter(4);
            Assert.Equal(2, newMigrationsForClient.Count);
            Assert.Contains(newMigrationsForClient, m =>
                m.ModuleId == "etax" &&
                m.PostgresSql.Contains("ALTER TABLE \"etax\".\"invoices\" ADD COLUMN IF NOT EXISTS \"accounting_review_note\" TEXT", StringComparison.Ordinal));
            Assert.Contains(newMigrationsForClient, m =>
                m.ModuleId == "bank" &&
                m.PostgresSql.Contains("CREATE TABLE IF NOT EXISTS \"bank\".\"statement_ocr_jobs\"", StringComparison.Ordinal) &&
                m.PostgresSql.Contains("\"extra_json\" JSONB", StringComparison.Ordinal));
        }
        finally
        {
            try
            {
                await using var cleanup = new Microsoft.Data.SqlClient.SqlConnection(localMasterCs);
                await cleanup.OpenAsync();
                await using var dropCmd = cleanup.CreateCommand();
                dropCmd.CommandText = $@"
                    IF DB_ID(N'{testDbName}') IS NOT NULL
                    BEGIN
                        ALTER DATABASE [{testDbName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                        DROP DATABASE [{testDbName}];
                    END;";
                await dropCmd.ExecuteNonQueryAsync();
            }
            catch
            {
                // Ignore cleanup failure
            }
        }
    }

    [LiveMasterFact]
    public async Task LiveMasterDatabaseProvisioningSeedsHungDb4WhenEnabled()
    {
        if (Environment.GetEnvironmentVariable("PROVISION_HUNG_DB4") != "1")
            throw new InvalidOperationException("Provisioning was not enabled.");

        string appSettingsPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Server", "appsettings.json"));
        Assert.True(File.Exists(appSettingsPath));

        var config = new ConfigurationBuilder()
            .AddJsonFile(appSettingsPath, optional: false)
            .Build();

        using var loggerFactory = Microsoft.Extensions.Logging.LoggerFactory.Create(_ => { });
        var capturedLogs = new List<string>();
        var logger = new CapturingLogger<SqlMasterSchemaRepository>(capturedLogs);
        var store = new SqlMasterSchemaRepository(config, logger);

        var coreDesc = new CorePlatformModuleDescriptor();
        var etaxDesc = new ETaxModuleDescriptor();
        IModuleDescriptor[] modules =
        [
            coreDesc,
            etaxDesc,
            new BankModuleDescriptor(),
            new AmisModuleDescriptor(),
            new AuditModuleDescriptor(),
            new CashflowModuleDescriptor(),
            new PortalModuleDescriptor()
        ];
        IClientMigrationProvider[] providers = [etaxDesc, coreDesc];

        var registry = new SystemArchitectureRegistry(modules, providers, config, store);
        await registry.InitializeMasterAsync();

        Assert.True(store.IsConnected, string.Join(" | ", capturedLogs));
        Assert.Equal("HUNG_DB4", store.MasterDatabaseName);
        Assert.True(registry.CurrentDbSchemaVersion >= 4);

        var status = await registry.GetMasterStatusAsync();
        Assert.True(status.IsPersistenceConnected);
        Assert.Equal(7, status.TotalModules);
        Assert.True(status.TotalMigrations >= 4);
        Assert.True(status.TotalTables >= 28);
        Assert.Equal(5, status.Streams.Count);
    }

    [Fact]
    public async Task DriveSnapshotFilterStrictlyScopesStreamsByCallerPermissionsAndPreservesIntegrity()
    {
        var envelope = new
        {
            envelopeVersion = 3,
            minSchemaVersion = 4,
            moduleId = "etax",
            companyTaxCode = "0111192875",
            rowCount = 4,
            rows = new[] { new { id = "inv-1" } },
            streams = new Dictionary<string, object>
            {
                ["invoices"] = new { operation = "REPLACE_STREAM", rows = new[] { new { id = "inv-1" } } },
                ["declarations"] = new { operation = "REPLACE_STREAM", rows = new[] { new { id = "tk-1" } } },
                ["payment_vouchers"] = new { operation = "REPLACE_STREAM", rows = new[] { new { id = "gnt-1" } } },
                ["suppliers"] = new { operation = "REPLACE_STREAM", rows = new[] { new { mst = "0100233583" } } },
                ["sync_histories"] = new { operation = "REPLACE_STREAM", rows = new[] { new { id = "h-1" } } }
            }
        };

        byte[] gzBytes;
        using (var ms = new MemoryStream())
        {
            using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            {
                var utf8 = JsonSerializer.SerializeToUtf8Bytes(envelope);
                gz.Write(utf8, 0, utf8.Length);
            }
            gzBytes = ms.ToArray();
        }

        // Quyền đầy đủ (tất cả 5 luồng): giữ nguyên gói gốc zero-copy
        var fullAllowed = ETaxClientSyncService.ResolveAllowedStreams(
            new HashSet<string> { "EINVOICE:VIEW", "ETAX:VIEW", "GNT:VIEW" });
        var fullRes = AmisAssistant.Server.Modules.Identity.Infrastructure.DriveSnapshotService.FilterSnapshotStreamsGzip(
            gzBytes, fullAllowed);
        Assert.Equal(gzBytes, fullRes.GzipBytes);
        Assert.Equal(5, fullRes.RowCount);
        Assert.Equal(4, fullRes.SchemaVersion);

        // Nhân sự chỉ có ETAX:VIEW: tự động gỡ sạch invoices, suppliers, payment_vouchers và legacy rows
        var etaxOnly = ETaxClientSyncService.ResolveAllowedStreams(new HashSet<string> { "ETAX:VIEW" });
        var scopedRes = AmisAssistant.Server.Modules.Identity.Infrastructure.DriveSnapshotService.FilterSnapshotStreamsGzip(
            gzBytes, etaxOnly);
        Assert.Equal(2, scopedRes.RowCount);
        Assert.Equal(
            Convert.ToHexString(SHA256.HashData(scopedRes.GzipBytes)).ToLowerInvariant(),
            scopedRes.Sha256);

        using var outMs = new MemoryStream(scopedRes.GzipBytes);
        using var outGz = new GZipStream(outMs, CompressionMode.Decompress);
        using var doc = await JsonDocument.ParseAsync(outGz);
        Assert.False(doc.RootElement.TryGetProperty("rows", out _));
        var streams = doc.RootElement.GetProperty("streams");
        Assert.True(streams.TryGetProperty("declarations", out _));
        Assert.True(streams.TryGetProperty("sync_histories", out _));
        Assert.False(streams.TryGetProperty("invoices", out _));
        Assert.False(streams.TryGetProperty("suppliers", out _));
        Assert.False(streams.TryGetProperty("payment_vouchers", out _));
    }

    [Fact]
    public void RetryQueuePersists429SlicesAndMissingXmlThenPausesOn401AndAutoClearsOnSuccess()
    {
        string queueFile = Path.Combine(Path.GetTempPath(), $"thl-retry-queue-{Guid.NewGuid():N}.json");
        try
        {
            var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection().BuildServiceProvider();
            var scopeFactory = services.GetRequiredService<Microsoft.Extensions.DependencyInjection.IServiceScopeFactory>();
            var gate = new FdiCompanySyncGate();
            var logger = new CapturingLogger<FdiSyncRetryQueueService>([]);
            var queue = new FdiSyncRetryQueueService(scopeFactory, gate, logger, queueFile);

            const string mst = "0111192875";
            var failedResult = new GdtDetailedFetchResult
            {
                Warnings =
                [
                    "sco-query/invoices/purchase (01/02/2023-28/02/2023): HTTP 429",
                    "Không tải được XML gốc của 2/10 hóa đơn; dữ liệu chưa đầy đủ."
                ],
                Invoices =
                [
                    new FdiInvoiceEntity { Id = "inv-1", CompanyTaxCode = mst, InvoiceType = "PURCHASE", Tdlap = new DateTime(2026, 11, 5), FileName = null },
                    new FdiInvoiceEntity { Id = "inv-2", CompanyTaxCode = mst, InvoiceType = "PURCHASE", Tdlap = new DateTime(2026, 11, 12), FileName = null }
                ],
                StreamOutcomes =
                [
                    new GdtStreamFetchOutcome { Stream = FdiSyncStreamConstants.PurchaseSco, Succeeded = false, ErrorMessage = "HTTP 429" }
                ]
            };

            queue.RecordSyncResult(mst, new DateTime(2023, 2, 1), new DateTime(2026, 12, 19), wantXml: true, wantLines: true, failedResult);
            var listed = queue.ListForCompany(mst);
            Assert.Equal(2, listed.Count);
            Assert.Contains(listed, x => x.Kind == "FAILED_SLICE" && x.Stream == FdiSyncStreamConstants.PurchaseSco && x.Status == "PENDING");
            Assert.Contains(listed, x => x.Kind == "MISSING_XML" && x.InvoiceCount == 2 && x.Status == "PENDING");

            // Khởi tạo lại service từ file đĩa phải giữ nguyên 2 mục chờ retry
            var reloaded = new FdiSyncRetryQueueService(scopeFactory, gate, logger, queueFile);
            Assert.Equal(2, reloaded.ListForCompany(mst).Count);

            // Gặp HTTP 401 -> tự dừng thành WAITING_AUTH (không retry mù)
            reloaded.RecordSyncResult(mst, new DateTime(2026, 11, 1), new DateTime(2026, 11, 30), wantXml: true, wantLines: true,
                new GdtDetailedFetchResult { Warnings = ["query/invoices/purchase (01/11/2026-30/11/2026): HTTP 401"] });
            Assert.All(reloaded.ListForCompany(mst), x => Assert.Equal("WAITING_AUTH", x.Status));

            // Đăng nhập lại -> tự chuyển lại PENDING
            reloaded.NotifyTokenRefreshed(mst);
            Assert.All(reloaded.ListForCompany(mst), x => Assert.Equal("PENDING", x.Status));

            // Đồng bộ lại thành công toàn phần -> tự gạch bỏ khỏi hàng đợi
            reloaded.RecordSyncResult(mst, new DateTime(2023, 1, 1), new DateTime(2026, 12, 31), wantXml: true, wantLines: true,
                new GdtDetailedFetchResult
                {
                    Warnings = ["OK query/invoices/purchase"],
                    StreamOutcomes = [new GdtStreamFetchOutcome { Stream = FdiSyncStreamConstants.PurchaseSco, Succeeded = true }]
                });
            Assert.Empty(reloaded.ListForCompany(mst));
        }
        finally
        {
            if (File.Exists(queueFile)) File.Delete(queueFile);
        }
    }

    private sealed class StubHttpFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    private sealed class CapturingLogger<T>(List<string> logs) : Microsoft.Extensions.Logging.ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        public void Log<TState>(
            Microsoft.Extensions.Logging.LogLevel logLevel,
            Microsoft.Extensions.Logging.EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            logs.Add($"{logLevel}: {formatter(state, exception)} {(exception != null ? $"[{exception.GetType().Name}: {exception.Message}]" : "")}");
    }
}
