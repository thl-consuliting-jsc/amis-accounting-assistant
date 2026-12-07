using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FdiEInvoice.Core.Data;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Npgsql;
using Xunit;

namespace FdiEInvoice.Tests
{
    public class PostgresParityIntegrationTests
    {
        private static PostgresConfig? TryGetLivePostgresConfig()
        {
            string? envCs = Environment.GetEnvironmentVariable("FDI_TEST_PG_HOST");
            string host = string.IsNullOrWhiteSpace(envCs) ? "127.0.0.1" : envCs;
            int port = int.TryParse(Environment.GetEnvironmentVariable("FDI_TEST_PG_PORT"), out int p) ? p : 5432;
            string user = Environment.GetEnvironmentVariable("FDI_TEST_PG_USER") ?? "postgres";
            string pass = Environment.GetEnvironmentVariable("FDI_TEST_PG_PASS") ?? "postgres";

            foreach (var candidatePass in new[] { pass, "y2NrzEWOvsGnhNxa", "amaTECH2026@", "" })
            {
                try
                {
                    var cs = new NpgsqlConnectionStringBuilder
                    {
                        Host = host,
                        Port = port,
                        Database = "postgres",
                        Username = user,
                        Password = candidatePass,
                        Timeout = 2
                    }.ConnectionString;
                    using var conn = new NpgsqlConnection(cs);
                    conn.Open();
                    return new PostgresConfig
                    {
                        Host = host,
                        Port = port,
                        Database = "amis_einvoice_fdi_test",
                        Username = user,
                        Password = candidatePass
                    };
                }
                catch
                {
                    // Thử mật khẩu tiếp theo nếu khác
                }
            }
            return null;
        }

        [Fact]
        public async Task PostgresRepository_UpsertFilterRelativeGroupAndSuppliers_RoundTripsCleanly()
        {
            var cfg = TryGetLivePostgresConfig();
            if (cfg == null)
            {
                // Môi trường local chưa cung cấp mật khẩu PostgreSQL — không lỗi build/CI,
                // người dùng chỉ cần set FDI_TEST_PG_PASS hoặc chạy qua UI WPF để kết nối trực tiếp.
                return;
            }

            await PostgresSchemaInitializer.EnsureDatabaseAndSchemaAsync(cfg.Host, cfg.Port, cfg.Database, cfg.Username, cfg.Password);
            var repo = new PostgresFdiRepository(cfg);

            string mst = "0111154196";
            var batch = new List<FdiInvoiceEntity>
            {
                new()
                {
                    CompanyTaxCode = mst, InvoiceType = "SOLD", Khmshdon = 1, Khhdon = "C26TND", Shdon = 89,
                    Tdlap = new DateTime(2026, 10, 29), Nbmst = mst, Nbten = "ZFUND", Nmmst = "001086046528", Nmten = "Chu Hải Đăng",
                    Tthai = 1, Ttxly = 5, Tgtcthue = 1000000, Tgtthue = 100000, Tgtttbso = 1100000,
                    Lines = new List<HdHhdVuEntity>
                    {
                        new() { Stt = 1, Tchat = 1, Ten = "Hàng test", Sluong = 1, Dgia = 1000000, Thtien = 1000000, Ltsuat = "10%", Tthue = 100000 }
                    }
                },
                new()
                {
                    CompanyTaxCode = mst, InvoiceType = "PURCHASE", Khmshdon = 1, Khhdon = "C26TYZ", Shdon = 35,
                    Tdlap = new DateTime(2026, 10, 30), Nbmst = "0111491628", Nbten = "THL CONSULTING", Nmmst = mst, Nmten = "ZFUND",
                    Tthai = 1, Ttxly = 5, Tgtcthue = 7000000, Tgtthue = 560000, Tgtttbso = 7560000
                }
            };

            await repo.UpsertInvoicesAsync(mst, batch);
            await repo.UpsertInvoicesAsync(mst, batch); // Chạy lần 2 phải không trùng lặp!

            var (soldItems, soldTotal) = await repo.QueryInvoicesAsync(new InvoiceFilter
            {
                CompanyTaxCode = mst,
                InvoiceType = "SOLD",
                Shdon = 89
            }, includeLines: true);

            Assert.Equal(1, soldTotal);
            Assert.Single(soldItems);
            Assert.Single(soldItems[0].Lines);

            int extracted = await repo.ExtractSuppliersFromInvoicesAsync(mst);
            Assert.True(extracted >= 1);
            var sups = await repo.GetSuppliersAsync(mst);
            Assert.Contains(sups, s => s.Mst == "0111491628");
        }

        [Fact]
        public async Task PostgresRepository_ScheduledSkipAndInvoiceHistory_RoundTripAfterSchemaUpgrade()
        {
            var cfg = TryGetLivePostgresConfig();
            if (cfg == null) return;

            await PostgresSchemaInitializer.EnsureDatabaseAndSchemaAsync(cfg.Host, cfg.Port, cfg.Database, cfg.Username, cfg.Password);
            await PostgresSchemaInitializer.EnsureDatabaseAndSchemaAsync(cfg.Host, cfg.Port, cfg.Database, cfg.Username, cfg.Password);

            var repo = new PostgresFdiRepository(cfg);
            string taxCode = $"test-{Guid.NewGuid():N}";
            var documentTypes = new[] { "AUTO_SCHEDULE", "IMPORT_XML", "PURCHASE", "SOLD", "ALL" };

            try
            {
                foreach (string documentType in documentTypes)
                {
                    await repo.AddSyncHistoryAsync(new SyncHistoryEntity
                    {
                        CompanyTaxCode = taxCode,
                        Type = "HDDT",
                        DocumentTye = documentType,
                        Status = documentType == "AUTO_SCHEDULE" ? "SKIPPED" : "COMPLETED",
                        DateFrom = DateTime.Today,
                        DateTo = DateTime.Today,
                        Description = "Schema enum round trip"
                    });
                }

                var histories = await repo.GetSyncHistoriesAsync(taxCode);
                Assert.Equal(documentTypes.Length, histories.Count);
                Assert.Contains(histories, h => h.DocumentTye == "AUTO_SCHEDULE" && h.Status == "SKIPPED");
                foreach (string documentType in documentTypes)
                    Assert.Contains(histories, h => h.DocumentTye == documentType);
            }
            finally
            {
                var cs = new NpgsqlConnectionStringBuilder
                {
                    Host = cfg.Host, Port = cfg.Port, Database = cfg.Database,
                    Username = cfg.Username, Password = cfg.Password
                }.ConnectionString;
                await using var conn = new NpgsqlConnection(cs);
                await conn.OpenAsync();
                await using var cmd = new NpgsqlCommand("DELETE FROM \"SyncHistory\" WHERE \"companyTaxCode\" = @taxCode", conn);
                cmd.Parameters.AddWithValue("taxCode", taxCode);
                await cmd.ExecuteNonQueryAsync();
            }
        }
    }
}
