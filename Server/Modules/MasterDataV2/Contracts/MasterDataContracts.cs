namespace AmisAssistant.Server.Modules.MasterDataV2.Contracts;

public static class MasterSyncStatus
{
    public const string SyncedAmis = "SYNCED_AMIS";
    public const string PendingAmis = "PENDING_AMIS";
    public const string Archived = "ARCHIVED";
}

public static class MasterPartnerKind
{
    public const string Customer = "CUSTOMER";
    public const string Supplier = "SUPPLIER";
    public const string Employee = "EMPLOYEE";
}

public static class MasterImportKind
{
    public const string Auto = "AUTO";
    public const string A1Accounts = "A1_ACCOUNTS";
    public const string A2Customers = "A2_CUSTOMERS";
    public const string A2Suppliers = "A2_SUPPLIERS";
    public const string A2Employees = "A2_EMPLOYEES";
    public const string A3Projects = "A3_PROJECTS";
    public const string A4Banks = "A4_BANKS";
    public const string A4FixedAssets = "A4_FIXED_ASSETS";
    public const string A5Rules = "A5_RULES";
    public const string A5LedgerHistory = "A5_LEDGER_HISTORY";
}

public sealed record MasterAccountDto(
    string AccountNumber,
    string AccountName,
    string Nature,
    string EnglishName,
    string Description,
    string Status,
    string SyncStatus,
    string SourceBatch,
    DateTime UpdatedAtUtc);

public sealed record MasterPartnerDto(
    string Kind,
    string AmisCode,
    string Name,
    string TaxCodeOrIdentity,
    string Address,
    string Phone,
    string Department,
    string BankAccount,
    string BankName,
    string Status,
    string SyncStatus,
    string SourceBatch,
    DateTime UpdatedAtUtc);

public sealed record MasterProjectDto(
    string ProjectCode,
    string ProjectName,
    string ProjectType,
    string Status,
    string StartDate,
    string EndDate,
    decimal Budget,
    string SyncStatus,
    string SourceBatch,
    DateTime UpdatedAtUtc);

public sealed record MasterBankAccountDto(
    string AccountNumber,
    string BankName,
    string BranchName,
    string AccountHolder,
    string GlAccount,
    string Status,
    string SyncStatus,
    string SourceBatch,
    DateTime UpdatedAtUtc);

public sealed record MasterFixedAssetDto(
    string AssetCode,
    string AssetName,
    string AssetType,
    string Department,
    string IncreaseDate,
    string DepreciationStartDate,
    int UsefulLifeMonths,
    string SyncStatus,
    string SourceBatch,
    DateTime UpdatedAtUtc);

public sealed record MasterAccountingRuleDto(
    string RuleCode,
    string GroupName,
    string TransactionName,
    string DetectionHint,
    string AmisVoucherType,
    string DebitAccount,
    string CreditAccount,
    string PartnerType,
    string Keywords,
    string Notes,
    bool IsTemplate,
    bool IsActive,
    DateTime UpdatedAtUtc);

public sealed record MasterLedgerHintDto(
    string PatternKey,
    string SampleDescription,
    string DebitAccount,
    string CreditAccount,
    int Occurrences,
    decimal TotalAmount,
    string LastSeenDate);

public sealed record MasterDeltaHistoryDto(
    string BatchId,
    string Period,
    int PromotedPartners,
    int PromotedProjects,
    string ConfirmedBy,
    string? DriveFileName,
    DateTime ConfirmedAtUtc);

public sealed record MasterSnapshotDto(
    string CompanyTaxCode,
    List<MasterAccountDto> Accounts,
    List<MasterPartnerDto> Partners,
    List<MasterProjectDto> Projects,
    List<MasterBankAccountDto> BankAccounts,
    List<MasterFixedAssetDto> FixedAssets,
    List<MasterAccountingRuleDto> Rules,
    List<MasterLedgerHintDto> LedgerHints,
    List<MasterDeltaHistoryDto> DeltaHistory,
    int PendingAmisCount,
    DateTime? LastUpdatedAtUtc);

public sealed record MasterImportResultDto(
    string DetectedKind,
    string FileName,
    int Inserted,
    int Updated,
    int PromotedFromPending,
    int TotalAfterImport,
    bool DriveArchived,
    List<string> Warnings);

public sealed record UpsertPartnerRequest(
    string Kind,
    string? AmisCode,
    string Name,
    string? TaxCodeOrIdentity,
    string? Address,
    string? Phone,
    string? Department,
    string? BankAccount,
    string? BankName,
    string? SyncStatus,
    bool FailIfExists = false); // Thêm mới từ màn hình: trùng mã hoặc MST thì báo lỗi, không đè

public sealed record UpsertProjectRequest(
    string? ProjectCode,
    string ProjectName,
    string? ProjectType,
    string? Status,
    string? StartDate,
    string? EndDate,
    decimal? Budget,
    string? SyncStatus,
    bool FailIfExists = false);

public sealed record UpsertRuleRequest(
    string? RuleCode,
    string GroupName,
    string TransactionName,
    string? DetectionHint,
    string? AmisVoucherType,
    string DebitAccount,
    string CreditAccount,
    string? PartnerType,
    string? Keywords,
    string? Notes,
    bool? IsActive,
    bool FailIfExists = false);

public sealed record ConfirmAmisDeltaRequest(
    string? Period,
    List<string>? PartnerCodes,
    List<string>? ProjectCodes,
    DateTime? Before = null); // Chỉ chốt mục đã có lúc tải file, mục thêm sau vẫn chờ

public sealed record ConfirmAmisDeltaResultDto(
    string Period,
    int PromotedPartners,
    int PromotedProjects,
    string? DriveFileName,
    bool DriveArchived,
    DateTime ConfirmedAtUtc);
