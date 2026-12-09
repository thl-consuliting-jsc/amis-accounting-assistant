using System.Collections.Concurrent;
using AmisAssistant.Server.Modules.FdiEInvoice;
using AmisAssistant.Server.Modules.Identity.Contracts;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using Microsoft.AspNetCore.DataProtection;

namespace AmisAssistant.Server.Modules.Identity.Application;

public sealed record StoredCompanyVault(
    string CompanyTaxCode,
    string CompanyName,
    string OwnerGoogleSub,
    string OwnerEmail,
    string DriveRootFolderId,
    string? EncryptedRefreshToken,
    long? StorageQuotaLimitBytes,
    long StorageQuotaUsageBytes,
    long? FreeBytes,
    string QuotaStatus,
    int MaxSeats,
    DateTime UpdatedAtUtc);

public sealed class CompanyVaultService
{
    private readonly IGoogleDriveQuotaClient _quotaClient;
    private readonly IDataProtector _protector;

    private readonly ConcurrentDictionary<string, StoredCompanyVault> _vaults =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, CompanyMemberDto>> _membersByCompany =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<string, List<VaultAuditLogDto>> _auditLogsByCompany =
        new(StringComparer.OrdinalIgnoreCase);

    public CompanyVaultService(
        IGoogleDriveQuotaClient quotaClient,
        IDataProtectionProvider dataProtectionProvider)
    {
        _quotaClient = quotaClient;
        _protector = dataProtectionProvider.CreateProtector("THL.CompanyDriveVault.RefreshToken.v1");
    }

    public CompanyVaultStatusDto? GetVaultStatus(string taxCode)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        if (!_vaults.TryGetValue(taxCode, out var v))
            return null;

        var approvedCount = CountApprovedMembers(taxCode);
        return ToDto(v, approvedCount);
    }

    public async Task<CompanyVaultStatusDto> LinkVaultAsync(
        string taxCode,
        LinkCompanyVaultRequest request,
        CancellationToken ct = default)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        if (string.IsNullOrWhiteSpace(request.OwnerGoogleSub))
            throw new ArgumentException("Thiếu định danh Google sub của chủ tài khoản kho.");
        if (string.IsNullOrWhiteSpace(request.OwnerEmail))
            throw new ArgumentException("Thiếu email Google của tài khoản kho công ty.");
        if (string.IsNullOrWhiteSpace(request.DriveRootFolderId))
            throw new ArgumentException("Thiếu mã thư mục Drive dùng chung của công ty.");

        var quota = await _quotaClient.EvaluateQuotaAsync(
            request.DriveAccessToken,
            request.ReportedLimitBytes,
            request.ReportedUsageBytes,
            ct);

        if (quota.QuotaStatus == QuotaVerificationStatus.InsufficientUnder10Gb)
            throw new InvalidOperationException(quota.Message);

        var encryptedRefresh = string.IsNullOrWhiteSpace(request.RefreshToken)
            ? null
            : _protector.Protect(request.RefreshToken.Trim());

        var stored = new StoredCompanyVault(
            CompanyTaxCode: taxCode,
            CompanyName: request.CompanyName.Trim(),
            OwnerGoogleSub: request.OwnerGoogleSub.Trim(),
            OwnerEmail: request.OwnerEmail.Trim(),
            DriveRootFolderId: request.DriveRootFolderId.Trim(),
            EncryptedRefreshToken: encryptedRefresh,
            StorageQuotaLimitBytes: quota.LimitBytes,
            StorageQuotaUsageBytes: quota.UsageBytes,
            FreeBytes: quota.FreeBytes,
            QuotaStatus: quota.QuotaStatus,
            MaxSeats: Math.Clamp(request.MaxSeats, 1, 500),
            UpdatedAtUtc: DateTime.UtcNow);

        _vaults[taxCode] = stored;

        var members = _membersByCompany.GetOrAdd(taxCode,
            _ => new ConcurrentDictionary<string, CompanyMemberDto>(StringComparer.OrdinalIgnoreCase));

        var ownerMember = new CompanyMemberDto(
            MemberId: stored.OwnerGoogleSub,
            CompanyTaxCode: taxCode,
            GoogleSub: stored.OwnerGoogleSub,
            Email: stored.OwnerEmail,
            DisplayName: $"Chủ kho ({stored.OwnerEmail})",
            Role: CompanyMemberRoles.Owner,
            Status: CompanyMemberStatus.Approved,
            ApprovedBySub: stored.OwnerGoogleSub,
            RequestedAtUtc: DateTime.UtcNow,
            ReviewedAtUtc: DateTime.UtcNow);
        members[stored.OwnerGoogleSub] = ownerMember;

        AddAuditLog(taxCode, stored.OwnerGoogleSub, "LINK_VAULT", stored.OwnerGoogleSub,
            $"Liên kết kho Drive ({quota.QuotaStatus}), giới hạn {stored.MaxSeats} nhân sự.");

        return ToDto(stored, CountApprovedMembers(taxCode));
    }

    public async Task<QuotaEvaluationResult> CheckQuotaAsync(
        string? accessToken,
        long? reportedLimitBytes,
        long? reportedUsageBytes,
        CancellationToken ct = default)
        => await _quotaClient.EvaluateQuotaAsync(accessToken, reportedLimitBytes, reportedUsageBytes, ct);

    public IReadOnlyList<CompanyMemberDto> GetMembers(string taxCode)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        if (!_membersByCompany.TryGetValue(taxCode, out var members))
            return Array.Empty<CompanyMemberDto>();

        return members.Values
            .OrderBy(m => m.Status == CompanyMemberStatus.Pending ? 0 : 1)
            .ThenBy(m => m.RequestedAtUtc)
            .ToList();
    }

    public CompanyMemberDto RequestJoin(string taxCode, RequestJoinCompanyRequest request)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        if (!_vaults.ContainsKey(taxCode))
            throw new InvalidOperationException("Công ty chưa liên kết kho Google Drive.");
        if (string.IsNullOrWhiteSpace(request.GoogleSub) || string.IsNullOrWhiteSpace(request.Email))
            throw new ArgumentException("Thiếu thông tin định danh Google (sub/email) của nhân viên.");

        var members = _membersByCompany.GetOrAdd(taxCode,
            _ => new ConcurrentDictionary<string, CompanyMemberDto>(StringComparer.OrdinalIgnoreCase));

        if (members.TryGetValue(request.GoogleSub.Trim(), out var existing) &&
            existing.Status == CompanyMemberStatus.Approved)
        {
            return existing;
        }

        var member = new CompanyMemberDto(
            MemberId: request.GoogleSub.Trim(),
            CompanyTaxCode: taxCode,
            GoogleSub: request.GoogleSub.Trim(),
            Email: request.Email.Trim(),
            DisplayName: string.IsNullOrWhiteSpace(request.DisplayName) ? request.Email.Trim() : request.DisplayName.Trim(),
            Role: CompanyMemberRoles.Accountant,
            Status: CompanyMemberStatus.Pending,
            ApprovedBySub: null,
            RequestedAtUtc: DateTime.UtcNow,
            ReviewedAtUtc: null);

        members[member.GoogleSub] = member;
        AddAuditLog(taxCode, member.GoogleSub, "REQUEST_JOIN", member.GoogleSub, $"Yêu cầu tham gia kho ({member.Email}).");
        return member;
    }

    public CompanyMemberDto ApproveMember(string taxCode, string memberId, ReviewMemberRequest request)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        EnsureCanManageMembers(taxCode, request.ActorGoogleSub);

        if (!_vaults.TryGetValue(taxCode, out var vault))
            throw new InvalidOperationException("Công ty chưa liên kết kho Google Drive.");
        if (!_membersByCompany.TryGetValue(taxCode, out var members) || !members.TryGetValue(memberId, out var target))
            throw new KeyNotFoundException("Không tìm thấy nhân viên trong danh sách chờ.");

        if (target.Status != CompanyMemberStatus.Approved && CountApprovedMembers(taxCode) >= vault.MaxSeats)
            throw new InvalidOperationException($"Đã đạt giới hạn tối đa {vault.MaxSeats} người được duyệt truy cập kho.");

        var nextRole = NormalizeRole(request.Role ?? target.Role);
        var updated = target with
        {
            Status = CompanyMemberStatus.Approved,
            Role = nextRole,
            ApprovedBySub = request.ActorGoogleSub.Trim(),
            ReviewedAtUtc = DateTime.UtcNow
        };
        members[memberId] = updated;

        AddAuditLog(taxCode, request.ActorGoogleSub, "APPROVE_MEMBER", target.GoogleSub,
            $"Duyệt {target.Email} với vai trò {nextRole}.");
        return updated;
    }

    public CompanyMemberDto RevokeMember(string taxCode, string memberId, ReviewMemberRequest request)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        EnsureCanManageMembers(taxCode, request.ActorGoogleSub);

        if (!_membersByCompany.TryGetValue(taxCode, out var members) || !members.TryGetValue(memberId, out var target))
            throw new KeyNotFoundException("Không tìm thấy thành viên.");
        if (target.Role == CompanyMemberRoles.Owner)
            throw new InvalidOperationException("Không thể thu hồi quyền của chủ tài khoản kho.");

        var updated = target with
        {
            Status = CompanyMemberStatus.Revoked,
            ApprovedBySub = request.ActorGoogleSub.Trim(),
            ReviewedAtUtc = DateTime.UtcNow
        };
        members[memberId] = updated;

        AddAuditLog(taxCode, request.ActorGoogleSub, "REVOKE_MEMBER", target.GoogleSub,
            $"Thu hồi quyền truy cập của {target.Email}.");
        return updated;
    }

    public IReadOnlyList<VaultAuditLogDto> GetAuditLogs(string taxCode)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        if (!_auditLogsByCompany.TryGetValue(taxCode, out var logs))
            return Array.Empty<VaultAuditLogDto>();

        lock (logs)
        {
            return logs.OrderByDescending(x => x.CreatedAtUtc).Take(100).ToList();
        }
    }

    private void EnsureCanManageMembers(string taxCode, string actorGoogleSub)
    {
        if (string.IsNullOrWhiteSpace(actorGoogleSub))
            throw new UnauthorizedAccessException("Thiếu danh tính người phê duyệt.");
        if (!_membersByCompany.TryGetValue(taxCode, out var members) ||
            !members.TryGetValue(actorGoogleSub.Trim(), out var actor) ||
            actor.Status != CompanyMemberStatus.Approved ||
            (actor.Role != CompanyMemberRoles.Owner && actor.Role != CompanyMemberRoles.Admin))
        {
            throw new UnauthorizedAccessException("Chỉ chủ kho hoặc quản trị viên được ủy quyền mới có quyền duyệt/thu hồi.");
        }
    }

    private int CountApprovedMembers(string taxCode) =>
        _membersByCompany.TryGetValue(taxCode, out var members)
            ? members.Values.Count(m => m.Status == CompanyMemberStatus.Approved)
            : 0;

    private static string NormalizeRole(string raw) => raw.Trim().ToUpperInvariant() switch
    {
        CompanyMemberRoles.Admin => CompanyMemberRoles.Admin,
        CompanyMemberRoles.Viewer => CompanyMemberRoles.Viewer,
        _ => CompanyMemberRoles.Accountant
    };

    private void AddAuditLog(string taxCode, string actorSub, string action, string targetSub, string detail)
    {
        var logs = _auditLogsByCompany.GetOrAdd(taxCode, _ => new List<VaultAuditLogDto>());
        lock (logs)
        {
            logs.Add(new VaultAuditLogDto(
                LogId: Guid.NewGuid().ToString("N"),
                CompanyTaxCode: taxCode,
                ActorSub: actorSub,
                Action: action,
                TargetSub: targetSub,
                Detail: detail,
                CreatedAtUtc: DateTime.UtcNow));
        }
    }

    private static CompanyVaultStatusDto ToDto(StoredCompanyVault v, int approvedSeats) => new(
        CompanyTaxCode: v.CompanyTaxCode,
        CompanyName: v.CompanyName,
        OwnerGoogleSub: v.OwnerGoogleSub,
        OwnerEmail: v.OwnerEmail,
        DriveRootFolderId: v.DriveRootFolderId,
        StorageQuotaLimitBytes: v.StorageQuotaLimitBytes,
        StorageQuotaUsageBytes: v.StorageQuotaUsageBytes,
        FreeBytes: v.FreeBytes,
        QuotaStatus: v.QuotaStatus,
        MaxSeats: v.MaxSeats,
        ApprovedSeats: approvedSeats,
        IsConnected: true,
        UpdatedAtUtc: v.UpdatedAtUtc);
}
