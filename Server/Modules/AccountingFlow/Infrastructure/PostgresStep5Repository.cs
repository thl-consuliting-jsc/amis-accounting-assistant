using System.Text.Json;
using AmisAssistant.Server.Modules.AccountingFlow.Contracts;
using Npgsql;

namespace AmisAssistant.Server.Modules.AccountingFlow.Infrastructure;

/// <summary>
/// Lưu trữ kết quả phân loại Bước 5, 13 kiểm tra Cổng 2 và duyệt Cổng 3 trên PostgreSQL
/// (schema accounting_flow.*) cùng kết nối FdiEInvoicePostgres với phân hệ ETax.
/// </summary>
public sealed class PostgresStep5Repository(string connectionString) : IStep5Repository
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };
    private volatile bool _schemaReady;
    private readonly SemaphoreSlim _schemaLock = new(1, 1);

    private async Task EnsureSchemaAsync(CancellationToken ct)
    {
        if (_schemaReady) return;
        await _schemaLock.WaitAsync(ct);
        try
        {
            if (_schemaReady) return;
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE SCHEMA IF NOT EXISTS accounting_flow;

                CREATE TABLE IF NOT EXISTS accounting_flow.step5_periods (
                    company_tax_code TEXT NOT NULL,
                    year INTEGER NOT NULL,
                    month INTEGER NOT NULL,
                    payload_json JSONB NOT NULL,
                    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    PRIMARY KEY (company_tax_code, year, month)
                );
                """;
            await cmd.ExecuteNonQueryAsync(ct);
            _schemaReady = true;
        }
        finally { _schemaLock.Release(); }
    }

    public async Task<Step5PeriodSnapshotDto?> GetSnapshotAsync(string companyTaxCode, int month, int year, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct);
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT payload_json::text FROM accounting_flow.step5_periods WHERE company_tax_code = @mst AND year = @y AND month = @m;";
        cmd.Parameters.AddWithValue("@mst", companyTaxCode.Trim());
        cmd.Parameters.AddWithValue("@y", year);
        cmd.Parameters.AddWithValue("@m", month);
        var raw = await cmd.ExecuteScalarAsync(ct) as string;
        return string.IsNullOrWhiteSpace(raw) ? null : JsonSerializer.Deserialize<Step5PeriodSnapshotDto>(raw, JsonOpts);
    }

    public async Task SaveSnapshotAsync(Step5PeriodSnapshotDto snapshot, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct);
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO accounting_flow.step5_periods (company_tax_code, year, month, payload_json, updated_at)
            VALUES (@mst, @y, @m, @json::jsonb, NOW())
            ON CONFLICT (company_tax_code, year, month)
            DO UPDATE SET payload_json = EXCLUDED.payload_json, updated_at = NOW();
            """;
        cmd.Parameters.AddWithValue("@mst", snapshot.CompanyTaxCode.Trim());
        cmd.Parameters.AddWithValue("@y", snapshot.Year);
        cmd.Parameters.AddWithValue("@m", snapshot.Month);
        cmd.Parameters.AddWithValue("@json", JsonSerializer.Serialize(snapshot, JsonOpts));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<Step5EntryDto?> UpdateEntryAsync(
        string companyTaxCode,
        int month,
        int year,
        string entryId,
        Func<Step5EntryDto, Step5EntryDto> updater,
        CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct);
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        string? raw;
        await using (var select = conn.CreateCommand())
        {
            select.Transaction = tx;
            select.CommandText = "SELECT payload_json::text FROM accounting_flow.step5_periods WHERE company_tax_code = @mst AND year = @y AND month = @m FOR UPDATE;";
            select.Parameters.AddWithValue("@mst", companyTaxCode.Trim());
            select.Parameters.AddWithValue("@y", year);
            select.Parameters.AddWithValue("@m", month);
            raw = await select.ExecuteScalarAsync(ct) as string;
        }
        if (string.IsNullOrWhiteSpace(raw)) return null;

        var snap = JsonSerializer.Deserialize<Step5PeriodSnapshotDto>(raw, JsonOpts);
        if (snap == null) return null;

        var idx = snap.Entries.FindIndex(e => e.EntryId.Equals(entryId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return null;

        var updated = updater(snap.Entries[idx]);
        snap.Entries[idx] = updated;
        var nextSnap = snap with { Summary = LocalJsonStep5Repository.RecomputeSummary(snap.Entries, snap.MissingInvoices.Count) };

        await using (var save = conn.CreateCommand())
        {
            save.Transaction = tx;
            save.CommandText = """
                UPDATE accounting_flow.step5_periods
                SET payload_json = @json::jsonb, updated_at = NOW()
                WHERE company_tax_code = @mst AND year = @y AND month = @m;
                """;
            save.Parameters.AddWithValue("@mst", companyTaxCode.Trim());
            save.Parameters.AddWithValue("@y", year);
            save.Parameters.AddWithValue("@m", month);
            save.Parameters.AddWithValue("@json", JsonSerializer.Serialize(nextSnap, JsonOpts));
            await save.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return updated;
    }
}
