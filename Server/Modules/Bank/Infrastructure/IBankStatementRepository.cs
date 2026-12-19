using AmisAssistant.Server.Modules.Bank.Contracts;

namespace AmisAssistant.Server.Modules.Bank.Infrastructure;

public interface IBankStatementRepository
{
    string BackendName { get; }

    Task EnsureSchemaAsync(CancellationToken ct = default);

    Task UpsertStatementPackageAsync(
        BankAccountRowDto account,
        BankStatementRowDto statement,
        IReadOnlyList<BankTransactionRowDto> transactions,
        CancellationToken ct = default);

    Task<IReadOnlyList<BankAccountRowDto>> GetAccountsAsync(string companyTaxCode, CancellationToken ct = default);

    Task<IReadOnlyList<BankStatementRowDto>> GetStatementsAsync(
        string companyTaxCode, int? year = null, string? bankCode = null, CancellationToken ct = default);

    Task<IReadOnlyList<BankTransactionRowDto>> GetTransactionsAsync(
        string companyTaxCode,
        string? statementId = null,
        string? accountNumber = null,
        int? year = null,
        int? month = null,
        string? search = null,
        int limit = 500,
        CancellationToken ct = default);

    Task<BankSyncSnapshotDto> BuildSyncSnapshotAsync(string companyTaxCode, CancellationToken ct = default);
}
