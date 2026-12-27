using System.Text.Json;
using Npgsql;

namespace AmisAssistant.Server.Modules.AccountingFlow.Infrastructure;

/// <summary>Các mục người dùng đã báo "tháng này không có", ví dụ không phát sinh bảng lương.</summary>
public interface IMonthSkipRepository
{
    Task<HashSet<(int Month, string Row)>> GetAsync(string companyTaxCode, int year, CancellationToken ct = default);
    Task SetAsync(string companyTaxCode, int year, int month, string row, bool skipped, string actor, CancellationToken ct = default);
}

public sealed class LocalJsonMonthSkipRepository(string? filePath = null) : IMonthSkipRepository
{
    private readonly string _path = string.IsNullOrWhiteSpace(filePath)
        ? Path.Combine(AppContext.BaseDirectory, "Data", "accounting_flow_month_skips.json")
        : filePath;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private async Task<HashSet<string>> LoadAsync(CancellationToken ct) =>
        File.Exists(_path)
            ? JsonSerializer.Deserialize<HashSet<string>>(await File.ReadAllTextAsync(_path, ct)) ?? []
            : [];

    public async Task<HashSet<(int Month, string Row)>> GetAsync(string companyTaxCode, int year, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var prefix = $"{companyTaxCode.Trim()}|{year}|";
            return (await LoadAsync(ct))
                .Where(k => k.StartsWith(prefix, StringComparison.Ordinal))
                .Select(k => k.Split('|'))
                .Select(p => (int.Parse(p[2]), p[3]))
                .ToHashSet();
        }
        finally { _gate.Release(); }
    }

    public async Task SetAsync(string companyTaxCode, int year, int month, string row, bool skipped, string actor, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var all = await LoadAsync(ct);
            var key = $"{companyTaxCode.Trim()}|{year}|{month}|{row}";
            if (skipped) all.Add(key); else all.Remove(key);
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            await File.WriteAllTextAsync(_path, JsonSerializer.Serialize(all), ct);
        }
        finally { _gate.Release(); }
    }
}

public sealed class PostgresMonthSkipRepository(string connectionString) : IMonthSkipRepository
{
    private volatile bool _schemaReady;

    private async Task<NpgsqlConnection> OpenAsync(CancellationToken ct)
    {
        var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        if (_schemaReady) return conn;
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE SCHEMA IF NOT EXISTS accounting_flow;
            CREATE TABLE IF NOT EXISTS accounting_flow.month_skips (
                company_tax_code TEXT NOT NULL,
                year INTEGER NOT NULL,
                month INTEGER NOT NULL,
                row_code TEXT NOT NULL,
                created_by TEXT NOT NULL,
                created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                PRIMARY KEY (company_tax_code, year, month, row_code)
            );
            """;
        await cmd.ExecuteNonQueryAsync(ct);
        _schemaReady = true;
        return conn;
    }

    public async Task<HashSet<(int Month, string Row)>> GetAsync(string companyTaxCode, int year, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT month, row_code FROM accounting_flow.month_skips WHERE company_tax_code = @mst AND year = @y;";
        cmd.Parameters.AddWithValue("@mst", companyTaxCode.Trim());
        cmd.Parameters.AddWithValue("@y", year);
        var result = new HashSet<(int, string)>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) result.Add((reader.GetInt32(0), reader.GetString(1)));
        return result;
    }

    public async Task SetAsync(string companyTaxCode, int year, int month, string row, bool skipped, string actor, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = skipped
            ? """
              INSERT INTO accounting_flow.month_skips (company_tax_code, year, month, row_code, created_by)
              VALUES (@mst, @y, @m, @row, @actor) ON CONFLICT DO NOTHING;
              """
            : "DELETE FROM accounting_flow.month_skips WHERE company_tax_code = @mst AND year = @y AND month = @m AND row_code = @row;";
        cmd.Parameters.AddWithValue("@mst", companyTaxCode.Trim());
        cmd.Parameters.AddWithValue("@y", year);
        cmd.Parameters.AddWithValue("@m", month);
        cmd.Parameters.AddWithValue("@row", row);
        if (skipped) cmd.Parameters.AddWithValue("@actor", actor);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
