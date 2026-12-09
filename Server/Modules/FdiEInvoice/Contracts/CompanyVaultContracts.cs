namespace AmisAssistant.Server.Modules.FdiEInvoice.Contracts;

// Planned company-owned Drive vault; no runtime implementation is registered yet.
public enum CompanyVaultMemberStatus { Pending, Approved, Revoked }
public enum CompanyVaultRole { Owner, Administrator, Accountant, Viewer }
public enum CompanyVaultAction { Read, Upload, ManageMembers, ManageStorage }

public sealed record CompanyVaultMember(
    string CompanyId,
    string GoogleSubject,
    CompanyVaultRole Role,
    CompanyVaultMemberStatus Status,
    DateTimeOffset? ApprovedAt,
    string? ApprovedByGoogleSubject);

public sealed record CompanyVaultStorage(
    string CompanyId,
    string OwnerGoogleSubject,
    string DriveFolderId,
    DateTimeOffset ConnectedAt);

public sealed record CompanyVaultAccessDecision(bool Allowed, CompanyVaultRole? Role, string? DenialReason);

public interface ICompanyVaultAccessPolicy
{
    Task<CompanyVaultAccessDecision> CheckAsync(
        string companyId, string googleSubject, CompanyVaultAction action,
        CancellationToken cancellationToken = default);
}

public sealed record CompanyVaultPackageManifest(
    string CompanyId, string PackageId, string DriveFileId, string Sha256,
    long SizeBytes, int SchemaVersion, DateTimeOffset CreatedAt);
