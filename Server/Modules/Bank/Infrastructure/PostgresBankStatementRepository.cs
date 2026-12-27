using System.Security.Cryptography;
using System.Text;
using AmisAssistant.Server.Modules.Bank.Contracts;
using Npgsql;

namespace AmisAssistant.Server.Modules.Bank.Infrastructure;

/// <summary>
/// Lưu trữ sao kê ngân hàng & chi tiết giao dịch trực tiếp vào PostgreSQL (schema bank.*)
/// khớp 1-1 với bảng bank.bank_accounts, bank.bank_statements, bank.bank_transactions trên PGlite máy khách.
/// </summary>
public sealed class PostgresBankStatementRepository(string connectionString) : IBankStatementRepository
{
    private volatile bool _schemaReady;
    private readonly SemaphoreSlim _schemaLock = new(1, 1);

    public string BackendName => "POSTGRES";

    public async Task EnsureSchemaAsync(CancellationToken ct = default)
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
                CREATE SCHEMA IF NOT EXISTS bank;

                CREATE TABLE IF NOT EXISTS bank.bank_accounts (
                    id TEXT PRIMARY KEY,
                    company_tax_code TEXT NOT NULL,
                    bank_code TEXT NOT NULL DEFAULT '',
                    bank_name TEXT NOT NULL DEFAULT '',
                    account_number TEXT NOT NULL,
                    account_holder TEXT NOT NULL DEFAULT '',
                    currency_code TEXT NOT NULL DEFAULT 'VND',
                    gl_account_code TEXT NOT NULL DEFAULT '1121',
                    is_active BOOLEAN NOT NULL DEFAULT TRUE,
                    extra_json JSONB NOT NULL DEFAULT '{}'::jsonb,
                    source_type TEXT NOT NULL DEFAULT 'IMPORT',
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );
                CREATE INDEX IF NOT EXISTS idx_bank_accounts_company
                    ON bank.bank_accounts (company_tax_code, bank_code, account_number);

                CREATE TABLE IF NOT EXISTS bank.bank_statements (
                    id TEXT PRIMARY KEY,
                    company_tax_code TEXT NOT NULL,
                    bank_account_id TEXT,
                    bank_code TEXT NOT NULL DEFAULT '',
                    account_number TEXT NOT NULL DEFAULT '',
                    period_from DATE,
                    period_to DATE,
                    opening_balance NUMERIC(18, 2) NOT NULL DEFAULT 0,
                    closing_balance NUMERIC(18, 2) NOT NULL DEFAULT 0,
                    total_debit NUMERIC(18, 2) NOT NULL DEFAULT 0,
                    total_credit NUMERIC(18, 2) NOT NULL DEFAULT 0,
                    tx_count INTEGER NOT NULL DEFAULT 0,
                    file_name TEXT NOT NULL DEFAULT '',
                    drive_file_id TEXT,
                    extra_json JSONB NOT NULL DEFAULT '{}'::jsonb,
                    source_type TEXT NOT NULL DEFAULT 'EXCEL_IMPORT',
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );
                CREATE INDEX IF NOT EXISTS idx_bank_statements_company_period
                    ON bank.bank_statements (company_tax_code, period_from DESC, account_number);

                CREATE TABLE IF NOT EXISTS bank.bank_transactions (
                    id TEXT PRIMARY KEY,
                    statement_id TEXT NOT NULL REFERENCES bank.bank_statements(id) ON DELETE CASCADE,
                    company_tax_code TEXT NOT NULL,
                    account_number TEXT NOT NULL DEFAULT '',
                    tx_date TIMESTAMPTZ NOT NULL,
                    value_date DATE,
                    ref_no TEXT NOT NULL DEFAULT '',
                    debit_amount NUMERIC(18, 2) NOT NULL DEFAULT 0,
                    credit_amount NUMERIC(18, 2) NOT NULL DEFAULT 0,
                    running_balance NUMERIC(18, 2),
                    currency_code TEXT NOT NULL DEFAULT 'VND',
                    description TEXT NOT NULL DEFAULT '',
                    counterparty_name TEXT NOT NULL DEFAULT '',
                    counterparty_account TEXT NOT NULL DEFAULT '',
                    counterparty_bank TEXT NOT NULL DEFAULT '',
                    counterparty_tax_code TEXT NOT NULL DEFAULT '',
                    matched_status TEXT NOT NULL DEFAULT 'UNMATCHED',
                    debit_gl_account TEXT NOT NULL DEFAULT '',
                    credit_gl_account TEXT NOT NULL DEFAULT '',
                    extra_json JSONB NOT NULL DEFAULT '{}'::jsonb,
                    source_type TEXT NOT NULL DEFAULT 'EXCEL_IMPORT',
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );
                CREATE INDEX IF NOT EXISTS idx_bank_tx_company_date
                    ON bank.bank_transactions (company_tax_code, tx_date DESC, account_number);
                """;
            await cmd.ExecuteNonQueryAsync(ct);
            _schemaReady = true;
        }
        finally
        {
            _schemaLock.Release();
        }
    }

    public async Task UpsertStatementPackageAsync(
        BankAccountRowDto account,
        BankStatementRowDto statement,
        IReadOnlyList<BankTransactionRowDto> transactions,
        CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct);
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        // 1. Upsert bank.bank_accounts
        await using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO bank.bank_accounts
                    (id, company_tax_code, bank_code, bank_name, account_number, account_holder,
                     currency_code, gl_account_code, is_active, extra_json, source_type, created_at, updated_at)
                VALUES
                    (@id, @mst, @bankCode, @bankName, @accNo, @holder,
                     @currency, @glAcc, @isActive, @extra::jsonb, @src, @createdAt, @updatedAt)
                ON CONFLICT (id) DO UPDATE SET
                    bank_code = EXCLUDED.bank_code,
                    bank_name = EXCLUDED.bank_name,
                    account_holder = COALESCE(NULLIF(EXCLUDED.account_holder, ''), bank.bank_accounts.account_holder),
                    currency_code = EXCLUDED.currency_code,
                    extra_json = EXCLUDED.extra_json,
                    updated_at = EXCLUDED.updated_at;
                """;
            cmd.Parameters.AddWithValue("@id", account.Id);
            cmd.Parameters.AddWithValue("@mst", account.CompanyTaxCode);
            cmd.Parameters.AddWithValue("@bankCode", account.BankCode);
            cmd.Parameters.AddWithValue("@bankName", account.BankName);
            cmd.Parameters.AddWithValue("@accNo", account.AccountNumber);
            cmd.Parameters.AddWithValue("@holder", account.AccountHolder ?? "");
            cmd.Parameters.AddWithValue("@currency", account.CurrencyCode);
            cmd.Parameters.AddWithValue("@glAcc", account.GlAccountCode);
            cmd.Parameters.AddWithValue("@isActive", account.IsActive);
            cmd.Parameters.AddWithValue("@extra", string.IsNullOrWhiteSpace(account.ExtraJson) ? "{}" : account.ExtraJson);
            cmd.Parameters.AddWithValue("@src", account.SourceType);
            cmd.Parameters.AddWithValue("@createdAt", EnsureUtc(account.CreatedAtUtc));
            cmd.Parameters.AddWithValue("@updatedAt", EnsureUtc(account.UpdatedAtUtc));
            await cmd.ExecuteNonQueryAsync(ct);
        }

        // 2. Upsert bank.bank_statements
        await using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO bank.bank_statements
                    (id, company_tax_code, bank_account_id, bank_code, account_number, period_from, period_to,
                     opening_balance, closing_balance, total_debit, total_credit, tx_count,
                     file_name, drive_file_id, extra_json, source_type, created_at, updated_at)
                VALUES
                    (@id, @mst, @accId, @bankCode, @accNo, @pFrom, @pTo,
                     @openBal, @closeBal, @totDebit, @totCredit, @txCount,
                     @fileName, @driveId, @extra::jsonb, @src, @createdAt, @updatedAt)
                ON CONFLICT (id) DO UPDATE SET
                    bank_account_id = EXCLUDED.bank_account_id,
                    bank_code = EXCLUDED.bank_code,
                    account_number = EXCLUDED.account_number,
                    period_from = EXCLUDED.period_from,
                    period_to = EXCLUDED.period_to,
                    opening_balance = EXCLUDED.opening_balance,
                    closing_balance = EXCLUDED.closing_balance,
                    total_debit = EXCLUDED.total_debit,
                    total_credit = EXCLUDED.total_credit,
                    tx_count = EXCLUDED.tx_count,
                    file_name = EXCLUDED.file_name,
                    drive_file_id = COALESCE(EXCLUDED.drive_file_id, bank.bank_statements.drive_file_id),
                    extra_json = EXCLUDED.extra_json,
                    updated_at = EXCLUDED.updated_at;
                """;
            cmd.Parameters.AddWithValue("@id", statement.Id);
            cmd.Parameters.AddWithValue("@mst", statement.CompanyTaxCode);
            cmd.Parameters.AddWithValue("@accId", (object?)statement.BankAccountId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@bankCode", statement.BankCode);
            cmd.Parameters.AddWithValue("@accNo", statement.AccountNumber);
            cmd.Parameters.AddWithValue("@pFrom", (object?)statement.PeriodFrom?.Date ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@pTo", (object?)statement.PeriodTo?.Date ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@openBal", statement.OpeningBalance);
            cmd.Parameters.AddWithValue("@closeBal", statement.ClosingBalance);
            cmd.Parameters.AddWithValue("@totDebit", statement.TotalDebit);
            cmd.Parameters.AddWithValue("@totCredit", statement.TotalCredit);
            cmd.Parameters.AddWithValue("@txCount", statement.TxCount);
            cmd.Parameters.AddWithValue("@fileName", statement.FileName);
            cmd.Parameters.AddWithValue("@driveId", (object?)statement.DriveFileId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@extra", string.IsNullOrWhiteSpace(statement.ExtraJson) ? "{}" : statement.ExtraJson);
            cmd.Parameters.AddWithValue("@src", statement.SourceType);
            cmd.Parameters.AddWithValue("@createdAt", EnsureUtc(statement.CreatedAtUtc));
            cmd.Parameters.AddWithValue("@updatedAt", EnsureUtc(statement.UpdatedAtUtc));
            await cmd.ExecuteNonQueryAsync(ct);
        }

        // 3. Replace bank.bank_transactions for this statement_id
        await using (var delCmd = conn.CreateCommand())
        {
            delCmd.Transaction = tx;
            delCmd.CommandText = "DELETE FROM bank.bank_transactions WHERE statement_id = @sid;";
            delCmd.Parameters.AddWithValue("@sid", statement.Id);
            await delCmd.ExecuteNonQueryAsync(ct);
        }

        if (transactions.Count > 0)
        {
            await using var insCmd = conn.CreateCommand();
            insCmd.Transaction = tx;
            insCmd.CommandText = """
                INSERT INTO bank.bank_transactions
                    (id, statement_id, company_tax_code, account_number, tx_date, value_date, ref_no,
                     debit_amount, credit_amount, running_balance, currency_code, description,
                     counterparty_name, counterparty_account, counterparty_bank, counterparty_tax_code,
                     matched_status, debit_gl_account, credit_gl_account, extra_json, source_type, created_at, updated_at)
                VALUES
                    (@id, @sid, @mst, @accNo, @txDate, @valDate, @refNo,
                     @debit, @credit, @bal, @currency, @desc,
                     @cpName, @cpAcc, @cpBank, @cpMst,
                     @matched, @debitGl, @creditGl, @extra::jsonb, @src, @createdAt, @updatedAt);
                """;
            foreach (var t in transactions)
            {
                insCmd.Parameters.Clear();
                insCmd.Parameters.AddWithValue("@id", t.Id);
                insCmd.Parameters.AddWithValue("@sid", t.StatementId);
                insCmd.Parameters.AddWithValue("@mst", t.CompanyTaxCode);
                insCmd.Parameters.AddWithValue("@accNo", t.AccountNumber);
                insCmd.Parameters.AddWithValue("@txDate", EnsureUtc(t.TxDate));
                insCmd.Parameters.AddWithValue("@valDate", (object?)t.ValueDate?.Date ?? DBNull.Value);
                insCmd.Parameters.AddWithValue("@refNo", t.RefNo ?? "");
                insCmd.Parameters.AddWithValue("@debit", t.DebitAmount);
                insCmd.Parameters.AddWithValue("@credit", t.CreditAmount);
                insCmd.Parameters.AddWithValue("@bal", (object?)t.RunningBalance ?? DBNull.Value);
                insCmd.Parameters.AddWithValue("@currency", t.CurrencyCode);
                insCmd.Parameters.AddWithValue("@desc", t.Description ?? "");
                insCmd.Parameters.AddWithValue("@cpName", t.CounterpartyName ?? "");
                insCmd.Parameters.AddWithValue("@cpAcc", t.CounterpartyAccount ?? "");
                insCmd.Parameters.AddWithValue("@cpBank", t.CounterpartyBank ?? "");
                insCmd.Parameters.AddWithValue("@cpMst", t.CounterpartyTaxCode ?? "");
                insCmd.Parameters.AddWithValue("@matched", t.MatchedStatus);
                insCmd.Parameters.AddWithValue("@debitGl", t.DebitGlAccount ?? "");
                insCmd.Parameters.AddWithValue("@creditGl", t.CreditGlAccount ?? "");
                insCmd.Parameters.AddWithValue("@extra", string.IsNullOrWhiteSpace(t.ExtraJson) ? "{}" : t.ExtraJson);
                insCmd.Parameters.AddWithValue("@src", t.SourceType);
                insCmd.Parameters.AddWithValue("@createdAt", EnsureUtc(t.CreatedAtUtc));
                insCmd.Parameters.AddWithValue("@updatedAt", EnsureUtc(t.UpdatedAtUtc));
                await insCmd.ExecuteNonQueryAsync(ct);
            }
        }

        await tx.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<BankAccountRowDto>> GetAccountsAsync(string companyTaxCode, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct);
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, company_tax_code, bank_code, bank_name, account_number, account_holder,
                   currency_code, gl_account_code, is_active, extra_json::text, source_type, created_at, updated_at
            FROM bank.bank_accounts
            WHERE company_tax_code = @mst
            ORDER BY bank_code ASC, account_number ASC;
            """;
        cmd.Parameters.AddWithValue("@mst", companyTaxCode);
        var list = new List<BankAccountRowDto>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new BankAccountRowDto(
                r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5),
                r.GetString(6), r.GetString(7), r.GetBoolean(8), r.GetString(9), r.GetString(10),
                r.GetDateTime(11), r.GetDateTime(12)));
        }
        return list;
    }

    public async Task<IReadOnlyList<BankStatementRowDto>> GetStatementsAsync(
        string companyTaxCode, int? year = null, string? bankCode = null, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct);
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, company_tax_code, COALESCE(bank_account_id, ''), bank_code, account_number, period_from, period_to,
                   opening_balance, closing_balance, total_debit, total_credit, tx_count,
                   file_name, drive_file_id, extra_json::text, source_type, created_at, updated_at
            FROM bank.bank_statements
            WHERE company_tax_code = @mst
              AND (@year IS NULL OR EXTRACT(YEAR FROM period_from) = @year)
              AND (@bank IS NULL OR bank_code = @bank)
            ORDER BY period_from DESC NULLS LAST, account_number ASC;
            """;
        cmd.Parameters.AddWithValue("@mst", companyTaxCode);
        cmd.Parameters.AddWithValue("@year", (object?)year ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@bank", string.IsNullOrWhiteSpace(bankCode) ? DBNull.Value : bankCode.Trim().ToUpperInvariant());
        var list = new List<BankStatementRowDto>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new BankStatementRowDto(
                r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                r.IsDBNull(5) ? null : r.GetDateTime(5),
                r.IsDBNull(6) ? null : r.GetDateTime(6),
                r.GetDecimal(7), r.GetDecimal(8), r.GetDecimal(9), r.GetDecimal(10), r.GetInt32(11),
                r.GetString(12), r.IsDBNull(13) ? null : r.GetString(13),
                r.GetString(14), r.GetString(15), r.GetDateTime(16), r.GetDateTime(17)));
        }
        return list;
    }

    public async Task<IReadOnlyList<BankTransactionRowDto>> GetTransactionsAsync(
        string companyTaxCode,
        string? statementId = null,
        string? accountNumber = null,
        int? year = null,
        int? month = null,
        string? search = null,
        int limit = 500,
        CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct);
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, statement_id, company_tax_code, account_number, tx_date, value_date, ref_no,
                   debit_amount, credit_amount, running_balance, currency_code, description,
                   counterparty_name, counterparty_account, counterparty_bank, counterparty_tax_code,
                   matched_status, debit_gl_account, credit_gl_account, extra_json::text, source_type, created_at, updated_at
            FROM bank.bank_transactions
            WHERE company_tax_code = @mst
              AND (@sid IS NULL OR statement_id = @sid)
              AND (@acc IS NULL OR account_number = @acc)
              AND (@year IS NULL OR EXTRACT(YEAR FROM tx_date) = @year)
              AND (@month IS NULL OR EXTRACT(MONTH FROM tx_date) = @month)
              AND (@q IS NULL OR description ILIKE @q OR counterparty_name ILIKE @q OR ref_no ILIKE @q)
            ORDER BY tx_date DESC, id DESC
            LIMIT @lim;
            """;
        cmd.Parameters.AddWithValue("@mst", companyTaxCode);
        cmd.Parameters.AddWithValue("@sid", string.IsNullOrWhiteSpace(statementId) ? DBNull.Value : statementId.Trim());
        cmd.Parameters.AddWithValue("@acc", string.IsNullOrWhiteSpace(accountNumber) ? DBNull.Value : accountNumber.Trim());
        cmd.Parameters.AddWithValue("@year", (object?)year ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@month", (object?)month ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@q", string.IsNullOrWhiteSpace(search) ? DBNull.Value : $"%{search.Trim()}%");
        cmd.Parameters.AddWithValue("@lim", Math.Clamp(limit, 1, 200_000));

        var list = new List<BankTransactionRowDto>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new BankTransactionRowDto(
                r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3),
                r.GetDateTime(4), r.IsDBNull(5) ? null : r.GetDateTime(5), r.GetString(6),
                r.GetDecimal(7), r.GetDecimal(8), r.IsDBNull(9) ? null : r.GetDecimal(9),
                r.GetString(10), r.GetString(11), r.GetString(12), r.GetString(13), r.GetString(14), r.GetString(15),
                r.GetString(16), r.GetString(17), r.GetString(18), r.GetString(19), r.GetString(20),
                r.GetDateTime(21), r.GetDateTime(22)));
        }
        return list;
    }

    public async Task<BankSyncSnapshotDto> BuildSyncSnapshotAsync(string companyTaxCode, CancellationToken ct = default)
    {
        var accounts = await GetAccountsAsync(companyTaxCode, ct);
        var statements = await GetStatementsAsync(companyTaxCode, ct: ct);
        var transactions = await GetTransactionsAsync(companyTaxCode, limit: 200_000, ct: ct);
        var revision = ComputeRevision(accounts, statements, transactions);
        return new BankSyncSnapshotDto(
            companyTaxCode,
            revision,
            accounts.Count + statements.Count + transactions.Count,
            accounts,
            statements,
            transactions);
    }

    internal static string ComputeRevision(
        IReadOnlyList<BankAccountRowDto> accounts,
        IReadOnlyList<BankStatementRowDto> statements,
        IReadOnlyList<BankTransactionRowDto> transactions)
    {
        var sb = new StringBuilder();
        sb.Append("acc:").Append(accounts.Count);
        foreach (var a in accounts.OrderBy(x => x.Id, StringComparer.Ordinal))
            sb.Append('|').Append(a.Id).Append(':').Append(a.UpdatedAtUtc.Ticks);
        sb.Append(";stmt:").Append(statements.Count);
        foreach (var s in statements.OrderBy(x => x.Id, StringComparer.Ordinal))
            sb.Append('|').Append(s.Id).Append(':').Append(s.TxCount).Append(':').Append(s.TotalDebit).Append(':').Append(s.TotalCredit).Append(':').Append(s.UpdatedAtUtc.Ticks);
        sb.Append(";tx:").Append(transactions.Count);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())).AsSpan(0, 10)).ToLowerInvariant();
    }

    private static DateTime EnsureUtc(DateTime dt) =>
        dt.Kind == DateTimeKind.Utc ? dt : DateTime.SpecifyKind(dt, DateTimeKind.Utc);
}
