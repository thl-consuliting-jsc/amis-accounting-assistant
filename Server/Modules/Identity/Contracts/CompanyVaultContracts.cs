namespace AmisAssistant.Server.Modules.Identity.Contracts;

public static class CompanyVaultPolicies
{
    public const long MinimumRequiredFreeBytes = 10L * 1024 * 1024 * 1024; // 10 GB
}

public static class QuotaVerificationStatus
{
    public const string Sufficient10Gb = "SUFFICIENT_10GB";
    public const string InsufficientUnder10Gb = "INSUFFICIENT_UNDER_10GB";
    public const string SharedOrUnlimitedUnverified = "SHARED_OR_UNLIMITED_UNVERIFIED";
}

public static class CompanyMemberStatus
{
    public const string Pending = "PENDING";
    public const string Approved = "APPROVED";
    public const string Revoked = "REVOKED";
}

public static class CompanyMemberRoles
{
    public const string Owner = "OWNER";
    public const string Admin = "ADMIN";
    public const string Accountant = "ACCOUNTANT";
    public const string Viewer = "VIEWER";
}

public sealed record QuotaEvaluationResult(
    long? LimitBytes,
    long UsageBytes,
    long? FreeBytes,
    bool Meets10GbRequirement,
    string QuotaStatus,
    string Message);

public sealed record CompanyVaultStatusDto(
    string CompanyTaxCode,
    string CompanyName,
    string OwnerGoogleSub,
    string OwnerEmail,
    string DriveRootFolderId,
    long? StorageQuotaLimitBytes,
    long StorageQuotaUsageBytes,
    long? FreeBytes,
    string QuotaStatus,
    int MaxSeats,
    int ApprovedSeats,
    bool IsConnected,
    DateTime UpdatedAtUtc);

public sealed record CompanyMemberDto(
    string MemberId,
    string CompanyTaxCode,
    string GoogleSub,
    string Email,
    string DisplayName,
    string Role,
    string Status,
    string? ApprovedBySub,
    DateTime RequestedAtUtc,
    DateTime? ReviewedAtUtc);

public sealed record VaultAuditLogDto(
    string LogId,
    string CompanyTaxCode,
    string ActorSub,
    string Action,
    string TargetSub,
    string Detail,
    DateTime CreatedAtUtc);

public sealed record LinkCompanyVaultRequest(
    string CompanyName,
    string OwnerGoogleSub,
    string OwnerEmail,
    string DriveRootFolderId,
    string? DriveAccessToken,
    string? RefreshToken,
    long? ReportedLimitBytes,
    long? ReportedUsageBytes,
    int MaxSeats = 10);

public sealed record RequestJoinCompanyRequest(
    string GoogleSub,
    string Email,
    string DisplayName);

public sealed record ReviewMemberRequest(
    string ActorGoogleSub,
    string? Role = null);

public static class DriveVaultCategories
{
    public const string RawInput = "01_DuLieuRaw";
    public const string EtaxOriginals = "02_ChungTuGoc_ETax";
    public const string BankStatements = "02_SaoKeNganHang";
    public const string PayrollBhxh = "03_BangLuong_BHXH";
    public const string ContractsSettlement = "04_HoSoHopDong";
    public const string SummaryReports = "03_FileTongHop";
    public const string PgliteSnapshots = "04_GoiDongBo_PGlite";

    public static string Normalize(string? raw) => (raw ?? "").Trim() switch
    {
        RawInput => RawInput,
        EtaxOriginals => EtaxOriginals,
        BankStatements => BankStatements,
        PayrollBhxh => PayrollBhxh,
        ContractsSettlement => ContractsSettlement,
        SummaryReports => SummaryReports,
        PgliteSnapshots => PgliteSnapshots,
        _ => RawInput
    };
}

public sealed record DriveVaultFileDto(
    string FileId,
    string Name,
    string MimeType,
    long SizeBytes,
    string FolderCategory,
    DateTime? ModifiedTimeUtc,
    string? WebViewLink);

public sealed record UploadDriveFileResult(
    string CompanyTaxCode,
    DriveVaultFileDto File);
