using System.Collections.Concurrent;
using System.Text.Json;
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
    private readonly IGoogleDriveStorageClient? _driveStorage;
    private readonly IDataProtector _protector;
    private readonly string? _stateFilePath;
    private readonly object _persistLock = new();
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private sealed class PersistedVaultStore
    {
        public List<StoredCompanyVault> Vaults { get; set; } = new();
        public List<CompanyMemberDto> Members { get; set; } = new();
        public List<VaultAuditLogDto> AuditLogs { get; set; } = new();
    }

    private readonly ConcurrentDictionary<string, StoredCompanyVault> _vaults =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, CompanyMemberDto>> _membersByCompany =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<string, List<VaultAuditLogDto>> _auditLogsByCompany =
        new(StringComparer.OrdinalIgnoreCase);

    public CompanyVaultService(
        IGoogleDriveQuotaClient quotaClient,
        IDataProtectionProvider dataProtectionProvider,
        IGoogleDriveStorageClient? driveStorage = null,
        string? stateFilePath = null)
    {
        _quotaClient = quotaClient;
        _protector = dataProtectionProvider.CreateProtector("THL.CompanyDriveVault.RefreshToken.v1");
        _driveStorage = driveStorage;
        _stateFilePath = string.IsNullOrWhiteSpace(stateFilePath) ? null : stateFilePath.Trim();
        LoadPersistedState();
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
        SavePersistedState();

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
        SavePersistedState();
        return member;
    }

    public CompanyMemberDto ApproveMember(string taxCode, string memberId, ReviewMemberRequest request)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        var actor = EnsureCanManageMembers(taxCode, request.ActorGoogleSub);

        if (!_vaults.TryGetValue(taxCode, out var vault))
            throw new InvalidOperationException("Công ty chưa liên kết kho Google Drive.");
        if (!_membersByCompany.TryGetValue(taxCode, out var members) || !members.TryGetValue(memberId, out var target))
            throw new KeyNotFoundException("Không tìm thấy nhân viên trong danh sách chờ.");

        if (target.Status != CompanyMemberStatus.Approved && CountApprovedMembers(taxCode) >= vault.MaxSeats)
            throw new InvalidOperationException($"Đã đạt giới hạn tối đa {vault.MaxSeats} người được duyệt truy cập kho.");

        var nextRole = NormalizeRole(request.Role ?? target.Role);
        if (nextRole == CompanyMemberRoles.Admin && actor.Role != CompanyMemberRoles.Owner)
            throw new UnauthorizedAccessException("Chỉ Chủ kho (OWNER) mới có quyền chỉ định Quản trị viên (ADMIN).");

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
        SavePersistedState();
        return updated;
    }

    public CompanyMemberDto RevokeMember(string taxCode, string memberId, ReviewMemberRequest request)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        var actor = EnsureCanManageMembers(taxCode, request.ActorGoogleSub);

        if (!_membersByCompany.TryGetValue(taxCode, out var members) || !members.TryGetValue(memberId, out var target))
            throw new KeyNotFoundException("Không tìm thấy thành viên.");
        if (target.Role == CompanyMemberRoles.Owner)
            throw new InvalidOperationException("Không thể thu hồi quyền của chủ tài khoản kho.");
        if (target.Role == CompanyMemberRoles.Admin && actor.Role != CompanyMemberRoles.Owner)
            throw new UnauthorizedAccessException("Chỉ Chủ kho (OWNER) mới có quyền thu hồi Quản trị viên (ADMIN).");

        var updated = target with
        {
            Status = CompanyMemberStatus.Revoked,
            ApprovedBySub = request.ActorGoogleSub.Trim(),
            ReviewedAtUtc = DateTime.UtcNow
        };
        members[memberId] = updated;

        AddAuditLog(taxCode, request.ActorGoogleSub, "REVOKE_MEMBER", target.GoogleSub,
            $"Thu hồi quyền truy cập của {target.Email}.");
        SavePersistedState();
        return updated;
    }

    public IReadOnlyList<string> GetConnectedCompanyTaxCodes() =>
        _vaults.Keys.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();

    public (string? CompanyTaxCode, string? MembershipStatus, string? Role) FindUserMembership(string googleSub)
    {
        if (string.IsNullOrWhiteSpace(googleSub))
            return (null, null, null);

        string sub = googleSub.Trim();
        (string? CompanyTaxCode, string? MembershipStatus, string? Role)? fallback = null;

        foreach (var (taxCode, members) in _membersByCompany)
        {
            if (!members.TryGetValue(sub, out var member))
                continue;

            if (member.Status == CompanyMemberStatus.Approved)
                return (taxCode, member.Status, member.Role);

            fallback ??= (taxCode, member.Status, member.Role);
        }

        return fallback ?? (null, null, null);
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

    public async Task<IReadOnlyList<DriveVaultFileDto>> ListDriveFilesAsync(
        string taxCode,
        string? category,
        string? explicitAccessToken = null,
        CancellationToken ct = default)
    {
        if (_driveStorage is null)
            throw new InvalidOperationException("Chưa đăng ký dịch vụ Google Drive Storage.");
        taxCode = FdiSuiteService.TaxCode(taxCode);
        var (vault, accessToken) = await ResolveVaultAndAccessTokenAsync(taxCode, explicitAccessToken, ct);
        var cat = DriveVaultCategories.Normalize(category);
        var folderId = await _driveStorage.EnsureCategoryFolderAsync(accessToken, vault.DriveRootFolderId, taxCode, cat, ct);
        return await _driveStorage.ListFilesAsync(accessToken, folderId, cat, ct);
    }

    public async Task<UploadDriveFileResult> UploadDriveFileAsync(
        string taxCode,
        string? category,
        string fileName,
        string contentType,
        Stream content,
        string actorSub = "system",
        string? explicitAccessToken = null,
        CancellationToken ct = default)
    {
        if (_driveStorage is null)
            throw new InvalidOperationException("Chưa đăng ký dịch vụ Google Drive Storage.");
        taxCode = FdiSuiteService.TaxCode(taxCode);
        if (string.IsNullOrWhiteSpace(fileName))
            throw new ArgumentException("Thiếu tên tệp tải lên Google Drive.");

        var (vault, accessToken) = await ResolveVaultAndAccessTokenAsync(taxCode, explicitAccessToken, ct);
        var cat = DriveVaultCategories.Normalize(category);
        var folderId = await _driveStorage.EnsureCategoryFolderAsync(accessToken, vault.DriveRootFolderId, taxCode, cat, ct);
        var uploaded = await _driveStorage.UploadFileAsync(accessToken, folderId, cat, fileName.Trim(), contentType, content, ct);

        AddAuditLog(taxCode, string.IsNullOrWhiteSpace(actorSub) ? "system" : actorSub.Trim(),
            "UPLOAD_DRIVE_FILE", uploaded.FileId, $"Tải tệp '{uploaded.Name}' vào thư mục {cat} trên Google Drive.");

        return new UploadDriveFileResult(taxCode, uploaded);
    }

    public async Task<(Stream Content, string FileName, string ContentType)> DownloadDriveFileAsync(
        string taxCode,
        string fileId,
        string? explicitAccessToken = null,
        CancellationToken ct = default)
    {
        if (_driveStorage is null)
            throw new InvalidOperationException("Chưa đăng ký dịch vụ Google Drive Storage.");
        taxCode = FdiSuiteService.TaxCode(taxCode);
        if (string.IsNullOrWhiteSpace(fileId))
            throw new ArgumentException("Thiếu mã tệp Google Drive.");

        var (_, accessToken) = await ResolveVaultAndAccessTokenAsync(taxCode, explicitAccessToken, ct);
        return await _driveStorage.DownloadFileAsync(accessToken, fileId.Trim(), ct);
    }

    private async Task<(StoredCompanyVault Vault, string AccessToken)> ResolveVaultAndAccessTokenAsync(
        string taxCode,
        string? explicitAccessToken,
        CancellationToken ct)
    {
        if (_driveStorage is null)
            throw new InvalidOperationException("Chưa đăng ký dịch vụ Google Drive Storage.");
        if (!_vaults.TryGetValue(taxCode, out var vault))
            throw new InvalidOperationException($"Công ty {taxCode} chưa liên kết kho Google Drive.");

        if (!string.IsNullOrWhiteSpace(explicitAccessToken))
            return (vault, explicitAccessToken.Trim());

        if (string.IsNullOrWhiteSpace(vault.EncryptedRefreshToken))
            throw new InvalidOperationException(
                "Kho Drive chưa có Refresh Token hoặc chưa cấu hình Google OAuth để lấy access token.");

        var refreshToken = _protector.Unprotect(vault.EncryptedRefreshToken);
        var accessToken = await _driveStorage.RefreshAccessTokenAsync(refreshToken, ct);
        return (vault, accessToken);
    }

    private CompanyMemberDto EnsureCanManageMembers(string taxCode, string actorGoogleSub)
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
        return actor;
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

    private void LoadPersistedState()
    {
        if (string.IsNullOrWhiteSpace(_stateFilePath) || !File.Exists(_stateFilePath))
            return;

        try
        {
            var json = File.ReadAllText(_stateFilePath);
            var store = JsonSerializer.Deserialize<PersistedVaultStore>(json);
            if (store is null) return;

            foreach (var v in store.Vaults)
            {
                if (!string.IsNullOrWhiteSpace(v.CompanyTaxCode))
                    _vaults[v.CompanyTaxCode] = v;
            }

            foreach (var m in store.Members)
            {
                if (string.IsNullOrWhiteSpace(m.CompanyTaxCode) || string.IsNullOrWhiteSpace(m.GoogleSub))
                    continue;
                var dict = _membersByCompany.GetOrAdd(m.CompanyTaxCode,
                    _ => new ConcurrentDictionary<string, CompanyMemberDto>(StringComparer.OrdinalIgnoreCase));
                dict[m.GoogleSub] = m;
            }

            foreach (var log in store.AuditLogs)
            {
                if (string.IsNullOrWhiteSpace(log.CompanyTaxCode))
                    continue;
                var list = _auditLogsByCompany.GetOrAdd(log.CompanyTaxCode, _ => new List<VaultAuditLogDto>());
                lock (list)
                {
                    list.Add(log);
                }
            }
        }
        catch
        {
            // Keep server resilient if local state file is unreadable.
        }
    }

    private void SavePersistedState()
    {
        if (string.IsNullOrWhiteSpace(_stateFilePath))
            return;

        lock (_persistLock)
        {
            var dir = Path.GetDirectoryName(_stateFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);

            var allMembers = _membersByCompany.Values
                .SelectMany(d => d.Values)
                .ToList();

            var allLogs = _auditLogsByCompany.Values
                .SelectMany(l =>
                {
                    lock (l) return l.OrderByDescending(x => x.CreatedAtUtc).Take(200).ToList();
                })
                .ToList();

            var store = new PersistedVaultStore
            {
                Vaults = _vaults.Values.ToList(),
                Members = allMembers,
                AuditLogs = allLogs
            };

            var tmp = _stateFilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(store, JsonOpts));
            File.Move(tmp, _stateFilePath, overwrite: true);
        }
    }
}
