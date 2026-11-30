using System.Diagnostics;
using System.Text;
using Dapper;
using FdiPostgresConnector.Models;
using Npgsql;

namespace FdiPostgresConnector.Services;

public class PostgresService
{
    private static string BuildConnectionString(ConnectorConfig cfg)
    {
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = string.IsNullOrWhiteSpace(cfg.Host) ? "127.0.0.1" : cfg.Host.Trim(),
            Port = cfg.Port > 0 ? cfg.Port : 54331,
            Database = string.IsNullOrWhiteSpace(cfg.Database) ? "postgres" : cfg.Database.Trim(),
            Username = string.IsNullOrWhiteSpace(cfg.Username) ? "postgres" : cfg.Username.Trim(),
            Password = cfg.Password ?? "",
            Timeout = 5,
            CommandTimeout = 30
        };
        return builder.ConnectionString;
    }

    private static NpgsqlConnection CreateConnection(ConnectorConfig cfg)
    {
        return new NpgsqlConnection(BuildConnectionString(cfg));
    }

    private static List<Dictionary<string, object?>> NormalizeRows(IEnumerable<dynamic> rows)
    {
        var list = new List<Dictionary<string, object?>>();
        foreach (IDictionary<string, object?> row in rows)
        {
            var dict = new Dictionary<string, object?>(row.Count);
            foreach (var kv in row)
            {
                if (kv.Value is DateTime dt)
                    dict[kv.Key] = dt.ToString("yyyy-MM-dd HH:mm:ss");
                else if (kv.Value is DateTimeOffset dto)
                    dict[kv.Key] = dto.ToString("yyyy-MM-dd HH:mm:ss");
                else
                    dict[kv.Key] = kv.Value;
            }
            list.Add(dict);
        }
        return list;
    }

    public async Task<object> TestConnectionAsync(ConnectorConfig cfg)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            await using var conn = CreateConnection(cfg);
            await conn.OpenAsync();
            sw.Stop();

            var version = await conn.ExecuteScalarAsync<string>("SELECT version();") ?? "PostgreSQL";
            var dbs = (await conn.QueryAsync<string>(
                "SELECT datname FROM pg_database WHERE datistemplate = false ORDER BY datname;"
            )).ToList();
            var tablesCount = await conn.ExecuteScalarAsync<long>(
                "SELECT count(*) FROM pg_tables WHERE schemaname = 'public';"
            );

            return new
            {
                success = true,
                latency_ms = Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                version,
                databases = dbs,
                tables_count = tablesCount,
                message = $"Kết nối thành công tới Máy A ({cfg.Host}:{cfg.Port}) trong {Math.Round(sw.Elapsed.TotalMilliseconds, 2)}ms."
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new
            {
                success = false,
                latency_ms = Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                message = $"Lỗi kết nối Máy A: {ex.Message}"
            };
        }
    }

    private static async Task<long> SafeCountAsync(NpgsqlConnection conn, string sql)
    {
        try
        {
            return await conn.ExecuteScalarAsync<long>(sql);
        }
        catch
        {
            return 0;
        }
    }

    public async Task<Dictionary<string, object?>> GetOverviewStatsAsync(ConnectorConfig cfg)
    {
        var stats = new Dictionary<string, object?>
        {
            ["connected"] = false,
            ["total_invoices"] = 0L,
            ["purchase_invoices"] = 0L,
            ["sold_invoices"] = 0L,
            ["total_tax_filings"] = 0L,
            ["total_partners"] = 0L,
            ["total_products"] = 0L,
            ["total_employees"] = 0L,
            ["total_cash_records"] = 0L,
            ["total_bank_records"] = 0L,
            ["recent_invoices"] = new List<Dictionary<string, object?>>()
        };

        try
        {
            await using var conn = CreateConnection(cfg);
            await conn.OpenAsync();
            stats["connected"] = true;

            stats["total_invoices"] = await SafeCountAsync(conn, "SELECT count(*) FROM \"Invoice\";");
            stats["purchase_invoices"] = await SafeCountAsync(conn, "SELECT count(*) FROM \"Invoice\" WHERE \"invoiceType\" = 'PURCHASE';");
            stats["sold_invoices"] = await SafeCountAsync(conn, "SELECT count(*) FROM \"Invoice\" WHERE \"invoiceType\" = 'SOLD';");
            stats["total_tax_filings"] = await SafeCountAsync(conn, "SELECT count(*) FROM \"ToKhaiMain\";");
            stats["total_partners"] = await SafeCountAsync(conn, "SELECT count(*) FROM \"Partner\";");
            stats["total_products"] = await SafeCountAsync(conn, "SELECT count(*) FROM \"Product\";");
            stats["total_employees"] = await SafeCountAsync(conn, "SELECT count(*) FROM \"Employee\";");
            stats["total_cash_records"] = await SafeCountAsync(conn, "SELECT count(*) FROM \"CashBook\";");
            stats["total_bank_records"] = await SafeCountAsync(conn, "SELECT count(*) FROM \"BankAccountTransaction\";");

            try
            {
                var recent = await conn.QueryAsync(@"
                    SELECT ""id"", ""invoiceType"", ""khhdon"", ""shdon"", ""tdlap"", ""nbanMst"", ""nbanTen"", ""nmuaMst"", ""nmuaTen"", ""tgttthue""
                    FROM ""Invoice""
                    ORDER BY ""tdlap"" DESC NULLS LAST, ""id"" DESC
                    LIMIT 5;");
                stats["recent_invoices"] = NormalizeRows(recent);
            }
            catch
            {
                // Ignore if table doesn't exist yet
            }
        }
        catch (Exception ex)
        {
            stats["error"] = ex.Message;
        }

        return stats;
    }

    public async Task<Dictionary<string, object?>> GetInvoicesAsync(
        ConnectorConfig cfg,
        string? invoiceType,
        string? taxCode,
        string? dateFrom,
        string? dateTo,
        string? search,
        int limit = 50,
        int offset = 0)
    {
        var result = new Dictionary<string, object?>
        {
            ["total"] = 0L,
            ["items"] = new List<Dictionary<string, object?>>()
        };

        try
        {
            await using var conn = CreateConnection(cfg);
            await conn.OpenAsync();

            var where = new StringBuilder("1=1");
            var p = new DynamicParameters();

            if (!string.IsNullOrWhiteSpace(invoiceType) &&
                (invoiceType.Equals("PURCHASE", StringComparison.OrdinalIgnoreCase) ||
                 invoiceType.Equals("SOLD", StringComparison.OrdinalIgnoreCase)))
            {
                where.Append(" AND \"invoiceType\" = @InvoiceType");
                p.Add("InvoiceType", invoiceType.ToUpperInvariant());
            }

            if (!string.IsNullOrWhiteSpace(taxCode))
            {
                where.Append(" AND (\"nbanMst\" ILIKE @TaxCode OR \"nmuaMst\" ILIKE @TaxCode)");
                p.Add("TaxCode", $"%{taxCode.Trim()}%");
            }

            if (!string.IsNullOrWhiteSpace(dateFrom) && DateTime.TryParse(dateFrom, out var dtFrom))
            {
                where.Append(" AND \"tdlap\" >= @DateFrom");
                p.Add("DateFrom", dtFrom);
            }

            if (!string.IsNullOrWhiteSpace(dateTo) && DateTime.TryParse(dateTo, out var dtTo))
            {
                where.Append(" AND \"tdlap\" <= @DateTo");
                p.Add("DateTo", dtTo.Date.AddDays(1).AddSeconds(-1));
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                where.Append(" AND (\"shdon\" ILIKE @Search OR \"khhdon\" ILIKE @Search OR \"nbanTen\" ILIKE @Search OR \"nmuaTen\" ILIKE @Search)");
                p.Add("Search", $"%{search.Trim()}%");
            }

            p.Add("Limit", limit);
            p.Add("Offset", offset);

            var countSql = $"SELECT count(*) FROM \"Invoice\" WHERE {where};";
            result["total"] = await conn.ExecuteScalarAsync<long>(countSql, p);

            var querySql = $@"
                SELECT ""id"", ""invoiceType"", ""khmshdon"", ""khhdon"", ""shdon"", ""tdlap"",
                       ""nbanMst"", ""nbanTen"", ""nbanDchi"", ""nmuaMst"", ""nmuaTen"", ""nmuaDchi"",
                       ""tgtcthue"", ""tgtthue"", ""tgttthue"", ""tthai""
                FROM ""Invoice""
                WHERE {where}
                ORDER BY ""tdlap"" DESC NULLS LAST, ""shdon"" DESC
                LIMIT @Limit OFFSET @Offset;";

            var rows = await conn.QueryAsync(querySql, p);
            result["items"] = NormalizeRows(rows);
        }
        catch (Exception ex)
        {
            result["error"] = ex.Message;
        }

        return result;
    }

    public async Task<Dictionary<string, object?>> GetInvoiceDetailAsync(ConnectorConfig cfg, string invoiceId)
    {
        var result = new Dictionary<string, object?>
        {
            ["invoice"] = null,
            ["items"] = new List<Dictionary<string, object?>>()
        };

        try
        {
            await using var conn = CreateConnection(cfg);
            await conn.OpenAsync();

            var invRows = await conn.QueryAsync("SELECT * FROM \"Invoice\" WHERE \"id\" = @Id;", new { Id = invoiceId });
            var normalizedInv = NormalizeRows(invRows);
            if (normalizedInv.Count > 0)
            {
                result["invoice"] = normalizedInv[0];
                var itemRows = await conn.QueryAsync(
                    "SELECT * FROM \"HdHhdVu\" WHERE \"invoiceId\" = @Id ORDER BY \"stt\" ASC, \"id\" ASC;",
                    new { Id = invoiceId });
                result["items"] = NormalizeRows(itemRows);
            }
        }
        catch (Exception ex)
        {
            result["error"] = ex.Message;
        }

        return result;
    }

    public async Task<Dictionary<string, object?>> GetTaxFilingsAsync(ConnectorConfig cfg, int limit = 50, int offset = 0)
    {
        var result = new Dictionary<string, object?>
        {
            ["total"] = 0L,
            ["items"] = new List<Dictionary<string, object?>>()
        };

        try
        {
            await using var conn = CreateConnection(cfg);
            await conn.OpenAsync();

            result["total"] = await conn.ExecuteScalarAsync<long>("SELECT count(*) FROM \"ToKhaiMain\";");
            var rows = await conn.QueryAsync(@"
                SELECT ""id"", ""toKhaiId"", ""userName"", ""tenTTHC"", ""maGiaoDich"", ""toKhai"",
                       ""kyTinhThue"", ""loaiToKhai"", ""ngayNop"", ""noiNop"", ""trangThai""
                FROM ""ToKhaiMain""
                ORDER BY ""ngayNop"" DESC NULLS LAST, ""id"" DESC
                LIMIT @Limit OFFSET @Offset;",
                new { Limit = limit, Offset = offset });
            result["items"] = NormalizeRows(rows);
        }
        catch (Exception ex)
        {
            result["error"] = ex.Message;
        }

        return result;
    }

    public async Task<Dictionary<string, object?>> GetCashAndBankAsync(ConnectorConfig cfg, string tab = "cash", int limit = 50, int offset = 0)
    {
        var result = new Dictionary<string, object?>
        {
            ["total"] = 0L,
            ["items"] = new List<Dictionary<string, object?>>()
        };

        try
        {
            await using var conn = CreateConnection(cfg);
            await conn.OpenAsync();

            if (tab == "cash")
            {
                result["total"] = await conn.ExecuteScalarAsync<long>("SELECT count(*) FROM \"CashBook\";");
                var rows = await conn.QueryAsync(@"
                    SELECT ""id"", ""userTaxCode"", ""recordedDate"", ""documentDate"", ""documentNumber"",
                           ""description"", ""receiptAmount"", ""paymentAmount"", ""partnerName""
                    FROM ""CashBook""
                    ORDER BY ""documentDate"" DESC NULLS LAST, ""documentNumber"" DESC
                    LIMIT @Limit OFFSET @Offset;",
                    new { Limit = limit, Offset = offset });
                result["items"] = NormalizeRows(rows);
            }
            else
            {
                result["total"] = await conn.ExecuteScalarAsync<long>("SELECT count(*) FROM \"BankAccountTransaction\";");
                var rows = await conn.QueryAsync(@"
                    SELECT ""id"", ""userTaxCode"", ""bankAccountId"", ""recordedDate"", ""documentNumber"",
                           ""documentDate"", ""description"", ""receiptAmount"", ""paymentAmount""
                    FROM ""BankAccountTransaction""
                    ORDER BY ""documentDate"" DESC NULLS LAST, ""documentNumber"" DESC
                    LIMIT @Limit OFFSET @Offset;",
                    new { Limit = limit, Offset = offset });
                result["items"] = NormalizeRows(rows);
            }
        }
        catch (Exception ex)
        {
            result["error"] = ex.Message;
        }

        return result;
    }

    public async Task<Dictionary<string, object?>> GetMasterDataAsync(ConnectorConfig cfg, string tab = "partner", int limit = 50, int offset = 0)
    {
        var result = new Dictionary<string, object?>
        {
            ["total"] = 0L,
            ["items"] = new List<Dictionary<string, object?>>()
        };

        try
        {
            await using var conn = CreateConnection(cfg);
            await conn.OpenAsync();

            if (tab == "partner")
            {
                result["total"] = await conn.ExecuteScalarAsync<long>("SELECT count(*) FROM \"Partner\";");
                var rows = await conn.QueryAsync(@"
                    SELECT ""id"", ""type"", ""name"", ""taxCode"", ""address"", ""legalRepresentative"", ""phoneNumber"", ""bankAccount""
                    FROM ""Partner""
                    ORDER BY ""name"" ASC
                    LIMIT @Limit OFFSET @Offset;",
                    new { Limit = limit, Offset = offset });
                result["items"] = NormalizeRows(rows);
            }
            else
            {
                result["total"] = await conn.ExecuteScalarAsync<long>("SELECT count(*) FROM \"Product\";");
                var rows = await conn.QueryAsync(@"
                    SELECT ""id"", ""productCode"", ""name"", ""unit"", ""unitPrice"", ""soldUnitPrice""
                    FROM ""Product""
                    ORDER BY ""productCode"" ASC
                    LIMIT @Limit OFFSET @Offset;",
                    new { Limit = limit, Offset = offset });
                result["items"] = NormalizeRows(rows);
            }
        }
        catch (Exception ex)
        {
            result["error"] = ex.Message;
        }

        return result;
    }
}
