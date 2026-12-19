using System.Collections.Concurrent;
using AmisAssistant.Server.Modules.Identity.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AmisAssistant.Server.Modules.Identity.Infrastructure;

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

    public async Task<QuotaEvaluationResult?> RefreshVaultIfNeededAsync(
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
                return null;

            if (_lastAttemptUtc.TryGetValue(vault.Id, out var prevAttempt) && (now - prevAttempt) < AutoCheckCooldown)
                return null;
        }

        _lastAttemptUtc[vault.Id] = now;
        try
        {
            var refreshToken = _dp.CreateProtector("THL.Drive.v1", orgId.ToString()).Unprotect(vault.Cipher);
            var accessToken = await _storage.RefreshAccessTokenAsync(refreshToken, ct);
            var eval = await _quota.EvaluateQuotaAsync(accessToken, null, null, ct);
            await _repo.SaveQuota(orgId, vault.Id, eval, ct);
            return eval;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Làm mới dung lượng kho Drive {VaultId} thất bại ({ErrorType}).", vault.Id, ex.GetType().Name);
            return null;
        }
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

            var eval = await RefreshVaultIfNeededAsync(
                t.OrgId,
                new VaultKey(t.VaultId, t.RootFolderId, t.Cipher),
                updatedUtc,
                force: true,
                ct);
            if (eval != null)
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
