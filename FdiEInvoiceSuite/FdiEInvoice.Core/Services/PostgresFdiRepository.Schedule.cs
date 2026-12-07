using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Dapper;
using FdiEInvoice.Core.Models;
using Npgsql;

namespace FdiEInvoice.Core.Services
{
    public partial class PostgresFdiRepository : ISyncScheduleRepository
    {
        private sealed class PgScheduleRow
        {
            public string Id { get; set; } = "";
            public string CompanyTaxCode { get; set; } = "";
            public string ConfigJson { get; set; } = "{}";
            public DateTime CreatedAt { get; set; }
            public DateTime UpdatedAt { get; set; }
        }

        public async Task<List<SyncScheduleEntity>> GetSchedulesAsync(string? companyTaxCode = null)
        {
            await EnsureSchemaAsync();
            await using var conn = new NpgsqlConnection(_connectionString);
            IEnumerable<PgScheduleRow> rows;
            if (!string.IsNullOrWhiteSpace(companyTaxCode))
            {
                rows = await conn.QueryAsync<PgScheduleRow>(
                    "SELECT \"id\" AS Id, \"companyTaxCode\" AS CompanyTaxCode, \"configJson\" AS ConfigJson, \"createdAt\" AS CreatedAt, \"updatedAt\" AS UpdatedAt FROM \"SyncSchedule\" WHERE LOWER(\"companyTaxCode\") = LOWER(@Tax) ORDER BY \"createdAt\";",
                    new { Tax = companyTaxCode.Trim() });
            }
            else
            {
                rows = await conn.QueryAsync<PgScheduleRow>(
                    "SELECT \"id\" AS Id, \"companyTaxCode\" AS CompanyTaxCode, \"configJson\" AS ConfigJson, \"createdAt\" AS CreatedAt, \"updatedAt\" AS UpdatedAt FROM \"SyncSchedule\" ORDER BY \"companyTaxCode\", \"createdAt\";");
            }

            return rows.Select(MapScheduleRow).ToList();
        }

        public async Task<SyncScheduleEntity?> GetScheduleByIdAsync(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            await EnsureSchemaAsync();
            await using var conn = new NpgsqlConnection(_connectionString);
            var row = await conn.QueryFirstOrDefaultAsync<PgScheduleRow>(
                "SELECT \"id\" AS Id, \"companyTaxCode\" AS CompanyTaxCode, \"configJson\" AS ConfigJson, \"createdAt\" AS CreatedAt, \"updatedAt\" AS UpdatedAt FROM \"SyncSchedule\" WHERE \"id\" = @Id;",
                new { Id = id.Trim() });
            return row == null ? null : MapScheduleRow(row);
        }

        public async Task<SyncScheduleEntity> UpsertScheduleAsync(SyncScheduleEntity schedule)
        {
            await EnsureSchemaAsync();
            schedule.CompanyTaxCode = schedule.CompanyTaxCode.Trim();
            if (string.IsNullOrWhiteSpace(schedule.Id))
                schedule.Id = Guid.NewGuid().ToString("N");
            schedule.UpdatedAt = DateTime.UtcNow;
            if (schedule.CreatedAt == default) schedule.CreatedAt = DateTime.UtcNow;

            string json = JsonSerializer.Serialize(schedule);
            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.ExecuteAsync(@"
                INSERT INTO ""SyncSchedule"" (""id"", ""companyTaxCode"", ""enabled"", ""configJson"", ""createdAt"", ""updatedAt"")
                VALUES (@Id, @CompanyTaxCode, @Enabled, CAST(@Json AS JSONB), @CreatedAt, @UpdatedAt)
                ON CONFLICT (""id"") DO UPDATE SET
                    ""companyTaxCode"" = EXCLUDED.""companyTaxCode"",
                    ""enabled"" = EXCLUDED.""enabled"",
                    ""configJson"" = EXCLUDED.""configJson"",
                    ""updatedAt"" = NOW();",
                new { schedule.Id, schedule.CompanyTaxCode, schedule.Enabled, Json = json, schedule.CreatedAt, schedule.UpdatedAt });

            return (await GetScheduleByIdAsync(schedule.Id)) ?? schedule;
        }

        public async Task<bool> DeleteScheduleAsync(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return false;
            await EnsureSchemaAsync();
            await using var conn = new NpgsqlConnection(_connectionString);
            int affected = await conn.ExecuteAsync(
                "DELETE FROM \"SyncSchedule\" WHERE \"id\" = @Id;",
                new { Id = id.Trim() });
            return affected > 0;
        }

        public async Task<List<SyncCoverageEntry>> GetCoverageAsync(string companyTaxCode, string? stream = null)
        {
            if (string.IsNullOrWhiteSpace(companyTaxCode)) return new();
            await EnsureSchemaAsync();
            await using var conn = new NpgsqlConnection(_connectionString);

            if (!string.IsNullOrWhiteSpace(stream))
            {
                string norm = FdiSyncStreamConstants.Normalize(stream);
                return (await conn.QueryAsync<SyncCoverageEntry>(@"
                    SELECT ""id"" AS Id, ""companyTaxCode"" AS CompanyTaxCode, ""stream"" AS Stream,
                           ""dateFrom"" AS DateFrom, ""dateTo"" AS DateTo, ""syncDepth"" AS SyncDepth,
                           ""status"" AS Status, ""fetchedCount"" AS FetchedCount,
                           ""errorMessage"" AS ErrorMessage, ""updatedAt"" AS UpdatedAt
                    FROM ""SyncCoverageLedger""
                    WHERE LOWER(""companyTaxCode"") = LOWER(@Tax) AND ""stream"" = @Stream
                    ORDER BY ""dateFrom"";",
                    new { Tax = companyTaxCode.Trim(), Stream = norm })).ToList();
            }

            return (await conn.QueryAsync<SyncCoverageEntry>(@"
                SELECT ""id"" AS Id, ""companyTaxCode"" AS CompanyTaxCode, ""stream"" AS Stream,
                       ""dateFrom"" AS DateFrom, ""dateTo"" AS DateTo, ""syncDepth"" AS SyncDepth,
                       ""status"" AS Status, ""fetchedCount"" AS FetchedCount,
                       ""errorMessage"" AS ErrorMessage, ""updatedAt"" AS UpdatedAt
                FROM ""SyncCoverageLedger""
                WHERE LOWER(""companyTaxCode"") = LOWER(@Tax)
                ORDER BY ""stream"", ""dateFrom"";",
                new { Tax = companyTaxCode.Trim() })).ToList();
        }

        public Task UpsertCoverageAsync(SyncCoverageEntry entry) =>
            UpsertCoverageBatchAsync(new[] { entry });

        public async Task UpsertCoverageBatchAsync(IEnumerable<SyncCoverageEntry> entries)
        {
            await EnsureSchemaAsync();
            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();
            await using var tx = await conn.BeginTransactionAsync();

            foreach (var entry in entries)
            {
                string id = string.IsNullOrWhiteSpace(entry.Id) ? Guid.NewGuid().ToString("N") : entry.Id;
                string tax = entry.CompanyTaxCode.Trim();
                string stream = FdiSyncStreamConstants.Normalize(entry.Stream);
                DateTime from = entry.DateFrom.Date;
                DateTime to = entry.DateTo.Date;
                string depth = FdiSyncDepthConstants.Normalize(entry.SyncDepth);

                if (entry.Status.Equals("COMPLETED", StringComparison.OrdinalIgnoreCase))
                {
                    await conn.ExecuteAsync(@"
                        DELETE FROM ""SyncCoverageLedger""
                        WHERE LOWER(""companyTaxCode"") = LOWER(@Tax)
                          AND ""stream"" = @Stream
                          AND ""dateFrom"" >= @From
                          AND ""dateTo"" <= @To;",
                        new { Tax = tax, Stream = stream, From = from, To = to }, transaction: tx);
                }
                else
                {
                    await conn.ExecuteAsync(@"
                        DELETE FROM ""SyncCoverageLedger""
                        WHERE LOWER(""companyTaxCode"") = LOWER(@Tax)
                          AND ""stream"" = @Stream
                          AND ""dateFrom"" = @From
                          AND ""dateTo"" = @To
                          AND ""status"" <> 'COMPLETED';",
                        new { Tax = tax, Stream = stream, From = from, To = to }, transaction: tx);
                }

                await conn.ExecuteAsync(@"
                    INSERT INTO ""SyncCoverageLedger"" (
                        ""id"", ""companyTaxCode"", ""stream"", ""dateFrom"", ""dateTo"",
                        ""syncDepth"", ""status"", ""fetchedCount"", ""errorMessage"", ""updatedAt""
                    ) VALUES (
                        @Id, @Tax, @Stream, @From, @To, @Depth, @Status, @FetchedCount, @ErrorMessage, NOW()
                    );",
                    new
                    {
                        Id = id,
                        Tax = tax,
                        Stream = stream,
                        From = from,
                        To = to,
                        Depth = depth,
                        entry.Status,
                        entry.FetchedCount,
                        entry.ErrorMessage
                    }, transaction: tx);
            }

            await tx.CommitAsync();
        }

        private static SyncScheduleEntity MapScheduleRow(PgScheduleRow row)
        {
            var entity = JsonSerializer.Deserialize<SyncScheduleEntity>(row.ConfigJson) ?? new SyncScheduleEntity();
            entity.Id = row.Id;
            entity.CompanyTaxCode = row.CompanyTaxCode;
            return entity;
        }
    }
}
