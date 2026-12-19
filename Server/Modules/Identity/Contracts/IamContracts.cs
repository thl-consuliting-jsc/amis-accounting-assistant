namespace AmisAssistant.Server.Modules.Identity.Contracts;

public static class IamRoleCodes
{
    public const string Owner = "OWNER";
    public const string ChiefAccountant = "CHIEF_ACCOUNTANT";
    public const string Accountant = "ACCOUNTANT";
    public const string DriveManager = "DRIVE_MANAGER";
    public const string Viewer = "VIEWER";
    public const string ClientGuest = "CLIENT_GUEST";
}

public static class IamMemberStatuses
{
    public const string Pending = "PENDING";
    public const string Active = "ACTIVE";
    public const string Revoked = "REVOKED";
}

public static class OrganizationTypes
{
    public const string AccountingFirm = "ACCOUNTING_FIRM";
    public const string Enterprise = "ENTERPRISE";
}

public sealed record OrganizationDto(
    Guid OrgId,
    string OrgCode,
    string OrgName,
    string OrgType,
    int MaxSeats,
    bool IsActive,
    DateTime CreatedAtUtc);

public sealed record TeamSummaryDto(
    Guid TeamId,
    Guid OrgId,
    string TeamName,
    Guid? LeadMemberId,
    string DefaultRoleCode,
    int MemberCount,
    int CompanyCount);

public sealed record PermissionOverrideDto(
    string PermissionCode,
    string Effect,
    string? CompanyTaxCode,
    DateTime? ExpiresAtUtc);

public sealed record MemberCompanyAccessDto(
    string CompanyTaxCode,
    string Effect,
    DateTime? ExpiresAtUtc);

public sealed record OrgMemberDto(
    Guid MemberId,
    Guid OrgId,
    string GoogleSub,
    string Email,
    string DisplayName,
    string PrimaryRoleCode,
    string Status,
    int PermissionVersion,
    DateTime? ExpiresAtUtc,
    string? ApprovedBySub,
    DateTime RequestedAtUtc,
    DateTime? ReviewedAtUtc,
    IReadOnlyList<Guid> TeamIds,
    IReadOnlyList<string> TeamNames,
    IReadOnlyList<Guid> ManagedVaultIds,
    IReadOnlyList<PermissionOverrideDto> PermissionOverrides,
    IReadOnlyList<MemberCompanyAccessDto> CompanyOverrides);

public sealed record DriveVaultSummaryDto(
    Guid VaultId,
    Guid OrgId,
    Guid DriveAccountId,
    string VaultName,
    string OwnerEmail,
    string DriveRootFolderId,
    long? StorageQuotaLimitBytes,
    long StorageQuotaUsageBytes,
    long? FreeBytes,
    string QuotaStatus,
    int AssignedCompaniesCount,
    IReadOnlyList<string> ManagerEmails,
    DateTime UpdatedAtUtc);

public sealed record CompanyPeriodLockDto(
    Guid LockId,
    Guid OrgId,
    string CompanyTaxCode,
    DateOnly LockBeforeDate,
    string? Reason,
    string LockedBySub,
    DateTime LockedAtUtc);

public sealed record IdentityAuditLogDto(
    Guid LogId,
    string SourceTable,
    string? CompanyTaxCode,
    string ActorSub,
    string Action,
    string? TargetSub,
    string? Detail,
    DateTime CreatedAtUtc);

public sealed record IamDashboardDto(
    OrganizationDto Organization,
    int ActiveMembersCount,
    int PendingMembersCount,
    int CompaniesCount,
    int DriveVaultsCount,
    IReadOnlyList<DriveVaultSummaryDto> DriveVaults,
    IReadOnlyList<OrgMemberDto> PendingMembers);

public sealed record InviteOrgMemberRequest(
    string Email,
    string DisplayName,
    string PrimaryRoleCode,
    Guid? TeamId = null,
    DateTime? ExpiresAtUtc = null);

public sealed record UpdateOrgMemberPermissionsRequest(
    string PrimaryRoleCode,
    string Status,
    IReadOnlyList<Guid>? TeamIds,
    IReadOnlyList<Guid>? ManagedVaultIds,
    IReadOnlyList<PermissionOverrideDto>? PermissionOverrides,
    IReadOnlyList<MemberCompanyAccessDto>? CompanyOverrides,
    DateTime? ExpiresAtUtc = null, int? ExpectedVersion=null);

public sealed record OffboardMemberRequest(
    Guid HandoverToMemberId,
    string? Reason = null);

public sealed record CreateTeamRequest(
    string TeamName,
    string DefaultRoleCode = IamRoleCodes.Accountant,
    Guid? LeadMemberId = null);

public sealed record SetPeriodLockRequest(
    string CompanyTaxCode,
    DateOnly LockBeforeDate,
    string? Reason = null);

public sealed record OrgCompanySummaryDto(
    Guid CompanyId,
    Guid OrgId,
    string TaxCode,
    string CompanyName,
    Guid? LinkedVaultId,
    string? LinkedVaultName,
    string? LinkedOwnerEmail,
    string? QuotaStatus,
    long? FreeBytes,
    int DocumentCount,
    long TotalDocumentBytes,
    IReadOnlyList<string> TeamNames);

public sealed record AvailableEtaxCompanyDto(
    string TaxCode,
    string CompanyName,
    bool AlreadyInThisOrg);

public sealed record OrgCompaniesCatalogDto(
    IReadOnlyList<OrgCompanySummaryDto> Registered,
    IReadOnlyList<AvailableEtaxCompanyDto> AvailableFromEtax);

public sealed record AssignCompanyVaultRequest(
    Guid VaultId);

public sealed record TeamDetailDto(
    Guid TeamId,
    Guid OrgId,
    string TeamName,
    Guid? LeadMemberId,
    string DefaultRoleCode,
    IReadOnlyList<Guid> MemberIds,
    IReadOnlyList<string> CompanyTaxCodes);

public sealed record UpdateTeamMembershipRequest(
    string? TeamName,
    string? DefaultRoleCode,
    IReadOnlyList<Guid>? MemberIds,
    IReadOnlyList<string>? CompanyTaxCodes);

public sealed record CompanyDriveStatusDto(
    string TaxCode,
    bool IsLinked,
    Guid? VaultId,
    string? VaultName,
    string? OwnerEmail,
    long? LimitBytes,
    long UsageBytes,
    long? FreeBytes,
    string? QuotaStatus,
    int DocumentCount,
    long TotalDocumentBytes,
    DateTime? UpdatedAtUtc,
    bool NeedsRelink = false,
    string? RefreshWarning = null);
