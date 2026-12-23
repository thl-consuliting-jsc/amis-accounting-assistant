using System.Collections.Concurrent;
using System.Security.Cryptography;
using AmisAssistant.Server.Modules.Identity.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AmisAssistant.Server.Modules.Identity.Infrastructure;

public sealed record DriveQuotaRefreshOutcome(
    QuotaEvaluationResult? Evaluation,
    bool Attempted,
    bool Succeeded,
    bool NeedsRelink,
    string? ErrorCode,
    string? ErrorMessage);

/// <summary>
/// Dịch vụ nền định kỳ kiểm tra & làm mới dung lượng (ngưỡng 10 GB) và trạng thái token
/// cho tất cả các kho Google Drive đang hoạt động trong HUNG_DB3, tránh dữ liệu dung lượng bị cũ.
/// </summary>
public sealed class DriveVaultQuotaRefreshService : BackgroundService
{
    private static readonly TimeSpan AutoCheckCooldown = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan StaleOnReadThreshold = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan StaleOnBackgroundThreshold = TimeSpan.FromHours(2);

    private readonly IDriveMaintenanceStore _repo;
    private readonly IGoogleDriveStorageClient _storage;
    private readonly IGoogleDriveQuotaClient _quota;
    private readonly IDataProtectionProvider _dp;
    private readonly ILogger<DriveVaultQuotaRefreshService> _logger;
    private readonly TimeSpan _pollInterval;
    // Only queue vault IDs; credentials are resolved at refresh time.
    private readonly ConcurrentDictionary<Guid, byte> _changed = new();
    private readonly SemaphoreSlim[] _gates = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1)).ToArray();

    public void MarkChanged(Guid vaultId) => _changed[vaultId] = 1;
    private readonly ConcurrentDictionary<Guid, DateTime> _lastAttemptUtc = new();
    private readonly ConcurrentDictionary<Guid, (bool NeedsRelink, string ErrorCode, string ErrorMessage)> _lastFailure = new();

    public DriveVaultQuotaRefreshService(
        IDriveMaintenanceStore repo,
        IGoogleDriveStorageClient storage,
        IGoogleDriveQuotaClient quota,
        IDataProtectionProvider dp,
        IConfiguration config,
        ILogger<DriveVaultQuotaRefreshService> logger)
    {
        _repo = repo;
        _storage = storage;
        _quota = quota;
        _dp = dp;
        _logger = logger;
        int hours = int.TryParse(config["DriveVault:QuotaRefreshHours"], out var h) ? Math.Clamp(h, 1, 24) : 4;
        _pollInterval = TimeSpan.FromHours(hours);
    }

    public static (bool NeedsRelink, string ErrorCode, string ErrorMessage) ClassifyRefreshFailure(Exception ex)
    {
        if (ex is CryptographicException || ex.InnerException is CryptographicException)
        {
            return (
                true,
                "DRIVE_TOKEN_UNREADABLE",
                "Token kho Google Drive cũ không còn giải mã được sau khi nâng cấp máy chủ nên chưa lấy được dung lượng thực tế. Bấm \"Liên kết hoặc đổi Gmail kho\" để cấp quyền lại 1 lần (hệ thống đã lưu khóa bền vững trong HUNG_DB3).");
        }

        var msg = ex.Message ?? "";
        if (msg.Contains("invalid_grant", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("unauthorized_client", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("token has been expired or revoked", StringComparison.OrdinalIgnoreCase) ||
            (msg.Contains("token", StringComparison.OrdinalIgnoreCase) &&
             (msg.Contains("HTTP 400", StringComparison.OrdinalIgnoreCase) ||
              msg.Contains("HTTP 401", StringComparison.OrdinalIgnoreCase))))
        {
            return (
                true,
                "DRIVE_TOKEN_REVOKED",
                "Phiên ủy quyền Google Drive của tài khoản kho đã hết hạn hoặc bị thu hồi. Bấm \"Liên kết hoặc đổi Gmail kho\" để cấp quyền lại.");
        }

        if (msg.Contains("HTTP 403", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("insufficientPermissions", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("accessNotConfigured", StringComparison.OrdinalIgnoreCase))
        {
            return (
                false,
                "DRIVE_API_FORBIDDEN",
                "Google Drive từ chối quyền kiểm tra dung lượng (HTTP 403). Kiểm tra lại Google Drive API hoặc liên kết lại tài khoản kho.");
        }

        return (
            false,
            "DRIVE_REFRESH_FAILED",
            "Không thể kết nối Google Drive để làm mới dung lượng thực tế lúc này. Vui lòng thử lại sau.");
    }

    public void ClearFailureState(Guid vaultId)
    {
        _changed.TryRemove(vaultId, out _);
        _lastFailure.TryRemove(vaultId, out _);
        _lastAttemptUtc.TryRemove(vaultId, out _);
    }

    public async Task<DriveQuotaRefreshOutcome> RefreshVaultWithDetailsAsync(
        Guid orgId,
        VaultKey vault,
        DateTime? lastUpdatedAtUtc,
        bool force = false,
        CancellationToken ct = default)
    {
        var gate = _gates[vault.Id.GetHashCode() & 63];
        await gate.WaitAsync(ct);
        try
        {
            var now = DateTime.UtcNow;
            bool changed = _changed.TryRemove(vault.Id, out _);
            if (!changed && !force)
            {
                if (_lastAttemptUtc.TryGetValue(vault.Id, out var prev) && now - prev < AutoCheckCooldown)
                {
                    if (_lastFailure.TryGetValue(vault.Id, out var error))
                        return new(null, false, false, error.NeedsRelink, error.ErrorCode, error.ErrorMessage);
                    return new(null, false, true, false, null, null);
                }

                if (!_lastFailure.ContainsKey(vault.Id) && lastUpdatedAtUtc.HasValue &&
                    now - DateTime.SpecifyKind(lastUpdatedAtUtc.Value, DateTimeKind.Utc) < StaleOnReadThreshold)
                    return new(null, false, true, false, null, null);
            }

            _lastAttemptUtc[vault.Id] = now;
            try
            {
                var accessToken = await AccessTokenAsync(orgId, vault.Cipher, ct);
                var eval = await _quota.EvaluateQuotaAsync(accessToken, null, null, ct);
                await _repo.SaveQuota(orgId, vault.Id, eval, ct);
                _lastFailure.TryRemove(vault.Id, out _);
                return new(eval, true, true, false, null, null);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                _lastAttemptUtc.TryRemove(vault.Id, out _);
                if (changed) MarkChanged(vault.Id);
                throw;
            }
            catch (Exception ex)
            {
                var error = ClassifyRefreshFailure(ex);
                _lastFailure[vault.Id] = error;
                _logger.LogWarning("Làm mới dung lượng kho Drive {VaultId} thất bại ({Code} / {Type}).",
                    vault.Id, error.ErrorCode, ex.GetType().Name);
                return new(null, true, false, error.NeedsRelink, error.ErrorCode, error.ErrorMessage);
            }
        }
        finally { gate.Release(); }
    }

    private Task<string> AccessTokenAsync(Guid org, string cipher, CancellationToken ct)
    {
        var refresh = _dp.CreateProtector("THL.Drive.v1", org.ToString()).Unprotect(cipher);
        return _storage.RefreshAccessTokenAsync(refresh, ct);
    }

    private bool RetryDue(Guid vaultId) =>
        _lastFailure.ContainsKey(vaultId) && _lastAttemptUtc.TryGetValue(vaultId, out var attempted) &&
        DateTime.UtcNow - attempted >= AutoCheckCooldown;

    public async Task<int> RefreshAllStaleVaultsAsync(TimeSpan staleThreshold, CancellationToken ct = default,
        bool onlyChanged = false)
    {
        int refreshed = 0;
        var pending = _changed.Keys.Concat(_lastFailure.Keys.Where(RetryDue)).ToHashSet();
        var targets = await _repo.ListActiveVaultRefreshTargetsAsync(ct);
        var now = DateTime.UtcNow;
        foreach (var t in targets)
        {
            ct.ThrowIfCancellationRequested();
            var updated = DateTime.SpecifyKind(t.UpdatedAtUtc, DateTimeKind.Utc);
            pending.Remove(t.VaultId);
            if (_changed.ContainsKey(t.VaultId) || RetryDue(t.VaultId) || (!onlyChanged && now - updated >= staleThreshold))
            {
                var outcome = await RefreshVaultWithDetailsAsync(t.OrgId,
                    new VaultKey(t.VaultId, t.RootFolderId, t.Cipher), updated, ct: ct);
                if (outcome.Evaluation != null) refreshed++;
            }

            if (onlyChanged || string.IsNullOrWhiteSpace(t.OrganizationName)) continue;
            try
            {
                var token = await AccessTokenAsync(t.OrgId, t.Cipher, ct);
                await _storage.NormalizeVaultRootAsync(token, t, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Failure to rename must not affect quota data or other vaults.
                _logger.LogWarning("Không thể chuẩn hóa thư mục kho Drive {VaultId} ({ErrorType}).",
                    t.VaultId, ex.GetType().Name);
            }
        }
        foreach (var missing in pending) ClearFailureState(missing);
        return refreshed;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nextScan = DateTime.UtcNow.AddSeconds(45);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            bool fullScan = DateTime.UtcNow >= nextScan;
            if (!fullScan && _changed.IsEmpty && !_lastFailure.Keys.Any(RetryDue)) continue;
            try
            {
                await RefreshAllStaleVaultsAsync(StaleOnBackgroundThreshold, stoppingToken, onlyChanged: !fullScan);
                if (fullScan) nextScan = DateTime.UtcNow.Add(_pollInterval);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogWarning("Không thể đọc danh sách kho Drive ({Type}).", ex.GetType().Name);
                if (fullScan) nextScan = DateTime.UtcNow.Add(AutoCheckCooldown);
            }
        }
    }
}
