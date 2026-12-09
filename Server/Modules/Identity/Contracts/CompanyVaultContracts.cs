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
