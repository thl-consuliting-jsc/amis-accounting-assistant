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

    private readonly SqlIdentityRepository _repo;
    private readonly IGoogleDriveStorageClient _storage;
    private readonly IGoogleDriveQuotaClient _quota;
    private readonly IDataProtectionProvider _dp;
    private readonly ILogger<DriveVaultQuotaRefreshService> _logger;
    private readonly TimeSpan _pollInterval;
    private readonly ConcurrentDictionary<Guid, DateTime> _lastAttemptUtc = new();
    private readonly ConcurrentDictionary<Guid, (bool NeedsRelink, string ErrorCode, string ErrorMessage)> _lastFailure = new();

    public DriveVaultQuotaRefreshService(
        SqlIdentityRepository repo,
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
        var now = DateTime.UtcNow;
        if (!force)
        {
            if (lastUpdatedAtUtc.HasValue && (now - DateTime.SpecifyKind(lastUpdatedAtUtc.Value, DateTimeKind.Utc)) < StaleOnReadThreshold)
            {
                _lastFailure.TryRemove(vault.Id, out _);
                return new DriveQuotaRefreshOutcome(null, false, true, false, null, null);
            }

            if (_lastAttemptUtc.TryGetValue(vault.Id, out var prevAttempt) && (now - prevAttempt) < AutoCheckCooldown)
            {
                if (_lastFailure.TryGetValue(vault.Id, out var prevErr))
                {
                    return new DriveQuotaRefreshOutcome(null, false, false, prevErr.NeedsRelink, prevErr.ErrorCode, prevErr.ErrorMessage);
                }
                return new DriveQuotaRefreshOutcome(null, false, true, false, null, null);
            }
        }

        _lastAttemptUtc[vault.Id] = now;
        try
        {
            var refreshToken = _dp.CreateProtector("THL.Drive.v1", orgId.ToString()).Unprotect(vault.Cipher);
            var accessToken = await _storage.RefreshAccessTokenAsync(refreshToken, ct);
            var eval = await _quota.EvaluateQuotaAsync(accessToken, null, null, ct);
            await _repo.SaveQuota(orgId, vault.Id, eval, ct);
            _lastFailure.TryRemove(vault.Id, out _);
            return new DriveQuotaRefreshOutcome(eval, true, true, false, null, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var classified = ClassifyRefreshFailure(ex);
            _lastFailure[vault.Id] = classified;
            _logger.LogWarning(ex, "Làm mới dung lượng kho Drive {VaultId} thất bại ({ErrorCode} / {ErrorType}).",
                vault.Id, classified.ErrorCode, ex.GetType().Name);
            return new DriveQuotaRefreshOutcome(
                null,
                true,
                false,
                classified.NeedsRelink,
                classified.ErrorCode,
                classified.ErrorMessage);
        }
    }

    public async Task<QuotaEvaluationResult?> RefreshVaultIfNeededAsync(
        Guid orgId,
        VaultKey vault,
        DateTime? lastUpdatedAtUtc,
        bool force = false,
        CancellationToken ct = default)
    {
        var outcome = await RefreshVaultWithDetailsAsync(orgId, vault, lastUpdatedAtUtc, force, ct);
        return outcome.Evaluation;
    }

    public async Task<int> RefreshAllStaleVaultsAsync(TimeSpan staleThreshold, CancellationToken ct = default)
    {
        List<ActiveVaultRefreshTarget> targets;
        try
        {
            targets = await _repo.ListActiveVaultRefreshTargetsAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Bỏ qua chu kỳ làm mới quota Drive vì HUNG_DB3 tạm chưa truy cập được.");
            return 0;
        }

        int refreshed = 0;
        var now = DateTime.UtcNow;
        foreach (var t in targets)
        {
            ct.ThrowIfCancellationRequested();
            var updatedUtc = DateTime.SpecifyKind(t.UpdatedAtUtc, DateTimeKind.Utc);
            if ((now - updatedUtc) < staleThreshold)
                continue;

            var outcome = await RefreshVaultWithDetailsAsync(
                t.OrgId,
                new VaultKey(t.VaultId, t.RootFolderId, t.Cipher),
                updatedUtc,
                force: true,
                ct);
            if (outcome.Succeeded && outcome.Evaluation != null)
            {
                refreshed++;
            }
        }
        return refreshed;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(45), stoppingToken);
            int initial = await RefreshAllStaleVaultsAsync(StaleOnBackgroundThreshold, stoppingToken);
            if (initial > 0)
            {
                _logger.LogInformation("Đã tự động làm mới dung lượng cho {Count} kho Google Drive sau khi khởi động.", initial);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Lỗi nhẹ ở lượt làm mới quota Drive đầu tiên.");
        }

        using var timer = new PeriodicTimer(_pollInterval);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken))
                    break;

                int count = await RefreshAllStaleVaultsAsync(StaleOnBackgroundThreshold, stoppingToken);
                if (count > 0)
                {
                    _logger.LogInformation("Chu kỳ định kỳ đã làm mới dung lượng cho {Count} kho Google Drive.", count);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Lỗi trong chu kỳ định kỳ làm mới quota Google Drive.");
            }
        }
    }
}
