using System.Text.Json;
using AmisAssistant.Server.Modules.Bank.Contracts;

namespace AmisAssistant.Server.Modules.Bank.Infrastructure;

/// <summary>
/// Lưu trữ cục bộ dự phòng khi máy chủ chưa cấu hình ConnectionStrings:BankPostgres / FdiEInvoicePostgres.
/// Khi có PostgreSQL, hệ thống dùng PostgresBankStatementRepository.
/// </summary>
public sealed class LocalJsonBankStatementRepository : IBankStatementRepository
{
    private readonly string _filePath;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private sealed class StoreState
    {
        public Dictionary<string, BankAccountRowDto> Accounts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, BankStatementRowDto> Statements { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, BankTransactionRowDto> Transactions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public LocalJsonBankStatementRepository(string? filePath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath)
            ? Path.Combine(AppContext.BaseDirectory, "Data", "bank_statements_store.json")
            : filePath;
    }

    public string BackendName => "LOCAL_JSON";

    public Task EnsureSchemaAsync(CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        return Task.CompletedTask;
    }

    public async Task UpsertStatementPackageAsync(
        BankAccountRowDto account,
        BankStatementRowDto statement,
        IReadOnlyList<BankTransactionRowDto> transactions,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var state = await LoadAsync(ct);
            state.Accounts[account.Id] = account;
            state.Statements[statement.Id] = statement;

            var toRemove = state.Transactions.Values
                .Where(t => string.Equals(t.StatementId, statement.Id, StringComparison.OrdinalIgnoreCase))
                .Select(t => t.Id)
                .ToList();
            foreach (var id in toRemove) state.Transactions.Remove(id);
            foreach (var t in transactions) state.Transactions[t.Id] = t;

            await SaveAsync(state, ct);
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<BankAccountRowDto>> GetAccountsAsync(string companyTaxCode, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var state = await LoadAsync(ct);
            return state.Accounts.Values
                .Where(a => string.Equals(a.CompanyTaxCode, companyTaxCode, StringComparison.OrdinalIgnoreCase))
                .OrderBy(a => a.BankCode).ThenBy(a => a.AccountNumber)
                .ToList();
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<BankStatementRowDto>> GetStatementsAsync(
        string companyTaxCode, int? year = null, string? bankCode = null, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var state = await LoadAsync(ct);
            return state.Statements.Values
                .Where(s => string.Equals(s.CompanyTaxCode, companyTaxCode, StringComparison.OrdinalIgnoreCase))
                .Where(s => !year.HasValue || s.PeriodFrom?.Year == year.Value)
                .Where(s => string.IsNullOrWhiteSpace(bankCode) || string.Equals(s.BankCode, bankCode.Trim(), StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(s => s.PeriodFrom ?? DateTime.MinValue)
                .ThenBy(s => s.AccountNumber)
                .ToList();
        }
        finally { _gate.Release(); }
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
        await _gate.WaitAsync(ct);
        try
        {
            var state = await LoadAsync(ct);
            var q = search?.Trim();
            return state.Transactions.Values
                .Where(t => string.Equals(t.CompanyTaxCode, companyTaxCode, StringComparison.OrdinalIgnoreCase))
                .Where(t => string.IsNullOrWhiteSpace(statementId) || string.Equals(t.StatementId, statementId.Trim(), StringComparison.OrdinalIgnoreCase))
                .Where(t => string.IsNullOrWhiteSpace(accountNumber) || string.Equals(t.AccountNumber, accountNumber.Trim(), StringComparison.OrdinalIgnoreCase))
                .Where(t => !year.HasValue || t.TxDate.Year == year.Value)
                .Where(t => !month.HasValue || t.TxDate.Month == month.Value)
                .Where(t => string.IsNullOrWhiteSpace(q) ||
                            t.Description.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                            t.CounterpartyName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                            t.RefNo.Contains(q, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(t => t.TxDate)
                .ThenByDescending(t => t.Id)
                .Take(Math.Clamp(limit, 1, 200_000))
                .ToList();
        }
        finally { _gate.Release(); }
    }

    public async Task<BankSyncSnapshotDto> BuildSyncSnapshotAsync(string companyTaxCode, CancellationToken ct = default)
    {
        var accounts = await GetAccountsAsync(companyTaxCode, ct);
        var statements = await GetStatementsAsync(companyTaxCode, ct: ct);
        var transactions = await GetTransactionsAsync(companyTaxCode, limit: 200_000, ct: ct);
        var rev = PostgresBankStatementRepository.ComputeRevision(accounts, statements, transactions);
        return new BankSyncSnapshotDto(companyTaxCode, rev, accounts.Count + statements.Count + transactions.Count, accounts, statements, transactions);
    }

    private async Task<StoreState> LoadAsync(CancellationToken ct)
    {
        if (!File.Exists(_filePath)) return new StoreState();
        var json = await File.ReadAllTextAsync(_filePath, ct);
        return JsonSerializer.Deserialize<StoreState>(json) ?? new StoreState();
    }

    private async Task SaveAsync(StoreState state, CancellationToken ct)
    {
        await EnsureSchemaAsync(ct);
        var json = JsonSerializer.Serialize(state);
        await File.WriteAllTextAsync(_filePath, json, ct);
    }
}
