using System.Net.Http.Headers;
using System.Text.Json;
using AmisAssistant.Server.Modules.Identity.Contracts;

namespace AmisAssistant.Server.Modules.Identity.Infrastructure;

public interface IGoogleDriveQuotaClient
{
    Task<QuotaEvaluationResult> EvaluateQuotaAsync(
        string? accessToken,
        long? fallbackLimitBytes,
        long? fallbackUsageBytes,
        CancellationToken ct = default);
}

/// <summary>
/// Kiểm tra dung lượng trống Google Drive theo ADR-003:
/// - Gọi Google Drive API v3 `about?fields=user,storageQuota` khi có access token thật.
/// - Nếu quota là loại dùng chung tổ chức hoặc không có `limit`, trả SHARED_OR_UNLIMITED_UNVERIFIED
///   (không tự kết luận đủ 10 GB).
/// </summary>
public sealed class GoogleDriveQuotaClient : IGoogleDriveQuotaClient
{
    private readonly IHttpClientFactory _httpFactory;

    public GoogleDriveQuotaClient(IHttpClientFactory httpFactory)
    {
        _httpFactory = httpFactory;
    }

    public async Task<QuotaEvaluationResult> EvaluateQuotaAsync(
        string? accessToken,
        long? fallbackLimitBytes,
        long? fallbackUsageBytes,
        CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(accessToken))
        {
            var client = _httpFactory.CreateClient();
            using var req = new HttpRequestMessage(
                HttpMethod.Get,
                "https://www.googleapis.com/drive/v3/about?fields=user(emailAddress),storageQuota(limit,usage,usageInDrive)");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken.Trim());

            using var res = await client.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode)
            {
                var err = await res.Content.ReadAsStringAsync(ct);
                throw new InvalidOperationException($"Không kiểm tra được quota Google Drive (HTTP {(int)res.StatusCode}): {err}");
            }

            var json = await res.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("storageQuota", out var quota))
            {
                long? limit = null;
                if (quota.TryGetProperty("limit", out var l))
                {
                    if (!long.TryParse(l.GetString(), out var value) || value < 0)
                        throw new InvalidDataException("Google Drive không trả về giới hạn dung lượng hợp lệ.");
                    limit = value;
                }
                if(!quota.TryGetProperty("usage",out var usage) || !long.TryParse(usage.GetString(),out var bytes) || bytes<0)
                    throw new InvalidDataException("Google Drive không trả về dung lượng đã dùng hợp lệ.");
                return Evaluate(limit,bytes);
            }
            throw new InvalidDataException("Phản hồi Google Drive thiếu storageQuota.");
        }

        return Evaluate(fallbackLimitBytes, fallbackUsageBytes ?? 0);
    }

    public static QuotaEvaluationResult Evaluate(long? limitBytes, long usageBytes)
    {
        if (!limitBytes.HasValue || limitBytes.Value <= 0)
        {
            return new QuotaEvaluationResult(
                LimitBytes: null,
                UsageBytes: usageBytes,
                FreeBytes: null,
                Meets10GbRequirement: false,
                QuotaStatus: QuotaVerificationStatus.SharedOrUnlimitedUnverified,
                Message: "Không xác định được giới hạn dung lượng riêng (quota tổ chức hoặc không giới hạn); cần xác minh thủ công.");
        }

        var freeBytes = Math.Max(0, limitBytes.Value - usageBytes);
        var meets = freeBytes >= CompanyVaultPolicies.MinimumRequiredFreeBytes;
        return new QuotaEvaluationResult(
            LimitBytes: limitBytes.Value,
            UsageBytes: usageBytes,
            FreeBytes: freeBytes,
            Meets10GbRequirement: meets,
            QuotaStatus: meets ? QuotaVerificationStatus.Sufficient10Gb : QuotaVerificationStatus.InsufficientUnder10Gb,
            Message: meets
                ? $"Đạt điều kiện: còn trống {freeBytes / (1024d * 1024 * 1024):0.##} GB (>= 10 GB)."
                : $"Không đủ điều kiện: chỉ còn trống {freeBytes / (1024d * 1024 * 1024):0.##} GB (< 10 GB).");
    }
}
