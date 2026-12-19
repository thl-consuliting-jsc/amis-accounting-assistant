namespace AmisAssistant.Server.Modules.Bank.Contracts;

public sealed record BankCatalogItemDto(
    string Code,
    string Name,
    string ShortName);

public sealed record BankStatementInspectResult(
    string OriginalFileName,
    long SizeBytes,
    string BankCode,
    string BankName,
    string? AccountNumber,
    int Year,
    int Month,
    string? PeriodFrom,
    string? PeriodTo,
    string? DetectedTaxCode,
    bool TaxCodeMismatch,
    string Currency,
    string? Branch,
    int TransactionCount,
    decimal? OpeningBalance,
    decimal TotalDebit,
    decimal TotalCredit,
    string Confidence,
    string SuggestedFileName,
    string TargetDrivePath,
    string ManagedKey,
    IReadOnlyList<string> Warnings);

public sealed record BankStatementOverrideDto(
    string? OriginalFileName = null,
    string? BankCode = null,
    string? AccountNumber = null,
    int? Year = null,
    int? Month = null);

public sealed record BankStatementUploadItemResult(
    string OriginalFileName,
    bool Success,
    string? Error,
    string? DriveFileId,
    string? FileName,
    string? DrivePath,
    string? BankCode,
    string? BankName,
    string? AccountNumber,
    int? Year,
    int? Month,
    long SizeBytes,
    string? Sha256,
    bool UpdatedExisting,
    string? WebViewLink,
    IReadOnlyList<string> Warnings,
    int TransactionsSaved = 0,
    decimal OpeningBalance = 0,
    decimal ClosingBalance = 0,
    decimal TotalDebit = 0,
    decimal TotalCredit = 0,
    bool IsMatched = true);

public sealed record BankStatementBatchUploadResult(
    int Total,
    int Succeeded,
    int Updated,
    int Failed,
    IReadOnlyList<BankStatementUploadItemResult> Items,
    int TotalTransactionsSaved = 0,
    string StorageBackend = "POSTGRES",
    bool SnapshotPublished = false,
    string? SnapshotRevision = null,
    string? SnapshotSha256 = null,
    string? SnapshotWarning = null);

public sealed record BankStatementRecordDto(
    Guid Id,
    string FileName,
    string BankCode,
    string BankName,
    string? AccountNumber,
    int? Year,
    int? Month,
    string DrivePath,
    long Bytes,
    DateTime Created,
    string? UploadedBy);

public sealed record BankAccountRowDto(
    string Id,
    string CompanyTaxCode,
    string BankCode,
    string BankName,
    string AccountNumber,
    string AccountHolder,
    string CurrencyCode,
    string GlAccountCode,
    bool IsActive,
    string ExtraJson,
    string SourceType,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);

public sealed record BankStatementRowDto(
    string Id,
    string CompanyTaxCode,
    string BankAccountId,
    string BankCode,
    string AccountNumber,
    DateTime? PeriodFrom,
    DateTime? PeriodTo,
    decimal OpeningBalance,
    decimal ClosingBalance,
    decimal TotalDebit,
    decimal TotalCredit,
    int TxCount,
    string FileName,
    string? DriveFileId,
    string ExtraJson,
    string SourceType,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);

public sealed record BankTransactionRowDto(
    string Id,
    string StatementId,
    string CompanyTaxCode,
    string AccountNumber,
    DateTime TxDate,
    DateTime? ValueDate,
    string RefNo,
    decimal DebitAmount,
    decimal CreditAmount,
    decimal? RunningBalance,
    string CurrencyCode,
    string Description,
    string CounterpartyName,
    string CounterpartyAccount,
    string CounterpartyBank,
    string CounterpartyTaxCode,
    string MatchedStatus,
    string DebitGlAccount,
    string CreditGlAccount,
    string ExtraJson,
    string SourceType,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);

public sealed record BankAccountSummaryCardDto(
    string AccountId,
    string BankCode,
    string BankName,
    string AccountNumber,
    string GlAccountCode,
    string CurrencyCode,
    int StatementCount,
    int TransactionCount,
    decimal OpeningBalance,
    decimal TotalIn,
    decimal TotalOut,
    decimal CalculatedClosingBalance,
    decimal StatementClosingBalance,
    decimal Difference,
    bool IsMatched,
    string? LatestPeriod);

public sealed record BankOverviewDto(
    string CompanyTaxCode,
    string StorageBackend,
    int AccountCount,
    int StatementCount,
    int TransactionCount,
    decimal TotalIn,
    decimal TotalOut,
    string DataRevision,
    IReadOnlyList<BankAccountSummaryCardDto> Accounts,
    IReadOnlyList<BankStatementRowDto> Statements);

public sealed record BankSyncSnapshotDto(
    string CompanyTaxCode,
    string Revision,
    int TotalRows,
    IReadOnlyList<BankAccountRowDto> Accounts,
    IReadOnlyList<BankStatementRowDto> Statements,
    IReadOnlyList<BankTransactionRowDto> Transactions);
