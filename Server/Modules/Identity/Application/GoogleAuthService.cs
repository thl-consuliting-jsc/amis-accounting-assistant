using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AmisAssistant.Server.Modules.FdiEInvoice;
using AmisAssistant.Server.Modules.Identity.Contracts;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace AmisAssistant.Server.Modules.Identity.Application;

public sealed record OAuthPendingState(
    string State,
    string CodeVerifier,
    string Mode,
    string ReturnUrl,
    string FrontendBaseUrl,
    string? TaxCode,
    string? CompanyName,
    DateTime ExpiresAtUtc, Guid? OrgId = null, string? Actor = null);

public sealed record OAuthCallbackOutcome(
    string RedirectUrl,
    string? ProtectedSessionCookieValue = null);

public sealed class GoogleAuthService
{
    public const string SessionCookieName = "thl_session";

    private readonly IConfiguration _config;
    private readonly IHttpClientFactory _httpFactory;
    private readonly SqlIdentityRepository? _repo;
    private readonly IGoogleDriveQuotaClient? _quota;
    private readonly IDataProtectionProvider _dp;
    private readonly ITimeLimitedDataProtector _sessionProtector;
    private readonly IGoogleDriveStorageClient? _driveStorage;
    private readonly ILogger<GoogleAuthService>? _logger;

    private readonly ConcurrentDictionary<string, OAuthPendingState> _pendingStates = new();

    public GoogleAuthService(
        IConfiguration config,
        IHttpClientFactory httpFactory,
        CompanyVaultService vaults,
        IDataProtectionProvider dataProtectionProvider,
        IGoogleDriveStorageClient? driveStorage = null,
        SqlIdentityRepository? repo = null,
        IGoogleDriveQuotaClient? quota = null,
        ILogger<GoogleAuthService>? logger = null)
    {
        _config = config;
        _httpFactory = httpFactory;
        _repo=repo; _quota=quota; _dp=dataProtectionProvider;
        _sessionProtector = dataProtectionProvider.CreateProtector("THL.Identity.SessionCookie.v2").ToTimeLimitedDataProtector();
        _driveStorage = driveStorage;
        _logger = logger;
    }

    public GoogleOAuthStartResponse StartGoogleAuth(
        string? returnUrl,
        string serverBaseUrl,
        string? frontendOrigin,
        string? mode = "login",
        string? taxCode = null,
        string? companyName = null, Guid? orgId=null, string? actor=null)
    {
        var (clientId, _, redirectUri, defaultFrontend) = ReadOAuthSettings(serverBaseUrl);
        PurgeExpiredStates();

        var normalizedMode = string.Equals(mode, "link_vault", StringComparison.OrdinalIgnoreCase)
            ? "link_vault"
            : "login";

        string? normalizedTaxCode = null;
        if (normalizedMode == "link_vault")
        {
            if(orgId==null || actor==null) throw new ArgumentException("Thiếu tổ chức.");
            normalizedTaxCode = string.IsNullOrWhiteSpace(taxCode) ? "" : FdiSuiteService.TaxCode(taxCode);
        }

        var safeReturnUrl = NormalizeReturnUrl(returnUrl);
        var resolvedFrontend = defaultFrontend;
        var state = Base64Url(RandomNumberGenerator.GetBytes(24));
        var codeVerifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var codeChallenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)));

        _pendingStates[state] = new OAuthPendingState(
            OrgId:orgId, Actor:actor, State: state,
            CodeVerifier: codeVerifier,
            Mode: normalizedMode,
            ReturnUrl: safeReturnUrl,
            FrontendBaseUrl: resolvedFrontend,
            TaxCode: normalizedTaxCode,
            CompanyName: string.IsNullOrWhiteSpace(companyName) ? normalizedTaxCode : companyName.Trim(),
            ExpiresAtUtc: DateTime.UtcNow.AddMinutes(10));

        var scopes = normalizedMode == "link_vault"
            ? "openid email profile https://www.googleapis.com/auth/drive.file"
            : "openid email profile";

        var query = new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["redirect_uri"] = redirectUri,
            ["response_type"] = "code",
            ["scope"] = scopes,
            ["state"] = state,
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = "S256",
            ["include_granted_scopes"] = "true"
        };

        if (normalizedMode == "link_vault")
        {
            query["access_type"] = "offline";
            query["prompt"] = "consent";
        }

        var qs = string.Join("&", query.Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));
        return new GoogleOAuthStartResponse($"https://accounts.google.com/o/oauth2/v2/auth?{qs}");
    }

    /// <summary>
    /// Bấm Back hoặc tải lại thì trình duyệt mở lại địa chỉ đăng nhập đã dùng. Không xử lý mã trong đó,
    /// chỉ đưa người dùng về web: còn đăng nhập thì vào thẳng, hết thì về trang đăng nhập kèm lời nhắc.
    /// </summary>
    public string StaleCallbackUrl(string serverBaseUrl, AuthUserSessionDto? current)
    {
        var (_, _, _, frontend) = ReadOAuthSettingsOrDefault(serverBaseUrl);
        return current != null ? $"{frontend}/" : $"{frontend}/login?error=invalid_state";
    }

    public async Task<OAuthCallbackOutcome> HandleGoogleCallbackAsync(
        string? code,
        string? state,
        string? error,
        string? errorDescription,
        string serverBaseUrl,
        CancellationToken ct = default, AuthUserSessionDto? current=null)
    {
        var (_, _, _, defaultFrontend) = ReadOAuthSettingsOrDefault(serverBaseUrl);

        if (!string.IsNullOrWhiteSpace(error))
        {
            var errText = string.IsNullOrWhiteSpace(errorDescription) ? error : errorDescription;
            return new OAuthCallbackOutcome($"{defaultFrontend}/login?error={Uri.EscapeDataString(errText)}");
        }

        if (string.IsNullOrWhiteSpace(state) || !_pendingStates.TryRemove(state, out var pending) || pending.ExpiresAtUtc < DateTime.UtcNow)
        {
            return new OAuthCallbackOutcome(StaleCallbackUrl(serverBaseUrl, current));
        }

        var frontendBase = pending.FrontendBaseUrl;
        var returnPath = !string.IsNullOrWhiteSpace(pending.ReturnUrl) &&
                         pending.ReturnUrl.StartsWith("/admin/iam", StringComparison.OrdinalIgnoreCase)
            ? "/admin/iam"
            : "/";
        string BuildDriveRedirect(string status, string? detail = null) =>
            string.IsNullOrEmpty(detail)
                ? $"{frontendBase}{returnPath}?drive={status}"
                : $"{frontendBase}{returnPath}?drive_detail={Uri.EscapeDataString(detail)}&drive={status}";

        if (string.IsNullOrWhiteSpace(code))
        {
            return new OAuthCallbackOutcome($"{frontendBase}/login?error=missing_code");
        }

        try
        {
            var (accessToken, refreshToken, idToken) = await ExchangeCodeAsync(code, pending.CodeVerifier, serverBaseUrl, ct);
            var user = await VerifyIdTokenAsync(idToken, ct);

            if (pending.Mode == "link_vault")
            {
                var mst = pending.TaxCode ?? "";
                if(current==null || pending.Actor!=current.GoogleSub || pending.OrgId is not Guid org ||
                    _repo==null || _quota==null || _driveStorage==null ||
                    !(await _repo.AccessAsync(current,false,ct)).Any(w=>w.OrgId==org &&
                      (w.Role=="OWNER" || (w.Role=="DRIVE_MANAGER" && user.GoogleSub==current.GoogleSub)) &&
                      (mst.Length > 0
                        ? (w.Companies.TryGetValue(mst,out var rights) && rights.Contains("DRIVE:MANAGE"))
                        : w.Permissions.Contains("DRIVE:MANAGE"))))
                    return new OAuthCallbackOutcome(BuildDriveRedirect("denied"));
                if(string.IsNullOrEmpty(refreshToken))
                    return new OAuthCallbackOutcome(BuildDriveRedirect("consent", "no_refresh_token"));
                var quota=await _quota.EvaluateQuotaAsync(accessToken,null,null,ct);
                if(!quota.Meets10GbRequirement)
                {
                    var quotaDetail = quota.QuotaStatus == QuotaVerificationStatus.SharedOrUnlimitedUnverified
                        ? "workspace_unverified"
                        : $"under_10gb:{((quota.FreeBytes ?? 0) / 1073741824d):0.##}";
                    return new OAuthCallbackOutcome(BuildDriveRedirect("quota", quotaDetail));
                }
                var resolvedCompanyName = pending.CompanyName;
                if (mst.Length > 0)
                {
                    var dbCompanyName = await _repo.GetCompanyNameAsync(org, mst, ct);
                    if (!string.IsNullOrWhiteSpace(dbCompanyName))
                        resolvedCompanyName = dbCompanyName;
                }
                else
                {
                    var orgName = await _repo.GetOrganizationNameAsync(org, ct);
                    if (!string.IsNullOrWhiteSpace(orgName))
                        resolvedCompanyName = orgName;
                }
                var rootFolderName = BuildDriveRootFolderName(mst, resolvedCompanyName, org);
                var root=await _driveStorage.EnsureRootFolderAsync(accessToken,rootFolderName,ct);
                if (mst.Length > 0)
                {
                    await _driveStorage.EnsureAccountingFoldersAsync(accessToken, root, mst, ct);
                }
                var cipher=_dp.CreateProtector("THL.Drive.v1",org.ToString()).Protect(refreshToken);
                await _repo.LinkDrive(org,current.GoogleSub,mst,user,cipher,root,quota,ct);
                return new OAuthCallbackOutcome(BuildDriveRedirect("linked"));
            }
            return new OAuthCallbackOutcome($"{frontendBase}/", ProtectSession(user));
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Google OAuth callback error (Mode={Mode}, TaxCode={TaxCode})", pending.Mode, pending.TaxCode);
            if (pending.Mode == "link_vault")
            {
                var msg = ex.Message ?? "";
                var detail = msg.Contains("has not been used in project", StringComparison.OrdinalIgnoreCase) ||
                             msg.Contains("accessNotConfigured", StringComparison.OrdinalIgnoreCase) ||
                             msg.Contains("SERVICE_DISABLED", StringComparison.OrdinalIgnoreCase)
                    ? "drive_api_disabled"
                    : msg.Contains("insufficientPermissions", StringComparison.OrdinalIgnoreCase) ||
                      msg.Contains("insufficient authentication scopes", StringComparison.OrdinalIgnoreCase)
                        ? "missing_drive_scope"
                        : msg.Contains("HTTP 403", StringComparison.OrdinalIgnoreCase)
                            ? "google_403"
                            : "exchange_or_drive_error";
                return new OAuthCallbackOutcome(BuildDriveRedirect("failed", detail));
            }
            return new OAuthCallbackOutcome($"{frontendBase}/login?error=verification_failed");
        }
    }

    public static string BuildDriveRootFolderName(string? taxCode, string? companyName, Guid orgId)
    {
        var cleanTax = (taxCode ?? "").Trim();
        if (cleanTax.Length > 0)
        {
            var cleanName = SanitizeFolderSegment(companyName);
            if (cleanName.Length > 0 && !string.Equals(cleanName, cleanTax, StringComparison.OrdinalIgnoreCase))
            {
                var combined = $"{cleanTax}-{cleanName}";
                return combined.Length > 150 ? combined[..150].TrimEnd() : combined;
            }
            return cleanTax;
        }

        var fallbackOrgName = SanitizeFolderSegment(companyName);
        if (fallbackOrgName.Length > 0)
        {
            return fallbackOrgName.Length > 150 ? fallbackOrgName[..150].TrimEnd() : fallbackOrgName;
        }

        return "THL_" + orgId.ToString("N");
    }

    private static string SanitizeFolderSegment(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var replaced = value.Replace('/', '-').Replace('\\', '-');
        var collapsed = string.Join(' ', replaced.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return collapsed.Trim(' ', '-');
    }

    public string ProtectSession(string googleSub, string email, string displayName, string? pictureUrl) =>
        ProtectSession(new AuthUserSessionDto(googleSub, email, displayName, pictureUrl, null, null, null));

    public AuthSessionResponse ReadSession(string? cookieValue)
    {
        if (string.IsNullOrWhiteSpace(cookieValue))
            return new AuthSessionResponse(false, null);

        try
        {
            var json = _sessionProtector.Unprotect(cookieValue);
            var dto = JsonSerializer.Deserialize<AuthUserSessionDto>(json);
            if (dto is null || string.IsNullOrWhiteSpace(dto.GoogleSub))
                return new AuthSessionResponse(false, null);

            return new AuthSessionResponse(true, dto);
        }
        catch
        {
            return new AuthSessionResponse(false, null);
        }
    }

    private string ProtectSession(AuthUserSessionDto session)
    {
        var json = JsonSerializer.Serialize(session);
        return _sessionProtector.Protect(json, TimeSpan.FromHours(8));
    }

    private async Task<(string AccessToken, string? RefreshToken, string IdToken)> ExchangeCodeAsync(
        string code,
        string codeVerifier,
        string serverBaseUrl,
        CancellationToken ct)
    {
        var (clientId, clientSecret, redirectUri, _) = ReadOAuthSettings(serverBaseUrl);
        var client = _httpFactory.CreateClient();
        using var body = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["code"] = code,
            ["code_verifier"] = codeVerifier,
            ["client_id"] = clientId,
            ["client_secret"] = clientSecret,
            ["redirect_uri"] = redirectUri,
            ["grant_type"] = "authorization_code"
        });

        using var res = await client.PostAsync("https://oauth2.googleapis.com/token", body, ct);
        var json = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Google OAuth đổi mã thất bại (HTTP {(int)res.StatusCode}).");
        }

        using var doc = JsonDocument.Parse(json);
        var accessToken = doc.RootElement.TryGetProperty("access_token", out var at) ? at.GetString() ?? "" : "";
        var refreshToken = doc.RootElement.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : null;
        var idToken = doc.RootElement.TryGetProperty("id_token", out var it) ? it.GetString() ?? "" : "";

        if (string.IsNullOrWhiteSpace(accessToken) || string.IsNullOrWhiteSpace(idToken))
        {
            throw new InvalidOperationException("Google OAuth không trả về đủ access_token hoặc id_token.");
        }

        return (accessToken, refreshToken, idToken);
    }

    private async Task<AuthUserSessionDto> VerifyIdTokenAsync(string idToken, CancellationToken ct)
    {
        var (clientId, _, _, _) = ReadOAuthSettings("");
        var client = _httpFactory.CreateClient();
        using var res = await client.GetAsync(
            $"https://oauth2.googleapis.com/tokeninfo?id_token={Uri.EscapeDataString(idToken)}",
            ct);
        var json = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            throw new InvalidOperationException("Không xác minh được Google ID token.");
        }

        using var doc = JsonDocument.Parse(json);
        var aud = doc.RootElement.TryGetProperty("aud", out var a) ? a.GetString() : null;
        if (!string.Equals(aud, clientId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Google ID token không khớp ClientId của hệ thống.");
        }

        var sub = doc.RootElement.TryGetProperty("sub", out var s) ? s.GetString() ?? "" : "";
        var email = doc.RootElement.TryGetProperty("email", out var e) ? e.GetString() ?? "" : "";
        var name = doc.RootElement.TryGetProperty("name", out var n) ? n.GetString() ?? email : email;
        var picture = doc.RootElement.TryGetProperty("picture", out var p) ? p.GetString() : null;

        if (string.IsNullOrWhiteSpace(sub) || string.IsNullOrWhiteSpace(email) || !doc.RootElement.TryGetProperty("email_verified", out var verified) || !bool.TryParse(verified.ToString(), out var valid) || !valid)
        {
            throw new InvalidOperationException("Google ID token thiếu định danh sub.");
        }

        return new AuthUserSessionDto(sub, email, name, picture, null, null, null);
    }

    private (string ClientId, string ClientSecret, string RedirectUri, string FrontendBaseUrl) ReadOAuthSettings(string serverBaseUrl)
    {
        var (clientId, clientSecret, redirectUri, frontendBase) = ReadOAuthSettingsOrDefault(serverBaseUrl);
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
        {
            throw new NotImplementedException(
                "Chưa cấu hình GoogleOAuth:ClientId và GoogleOAuth:ClientSecret trên máy chủ.");
        }
        return (clientId, clientSecret, redirectUri, frontendBase);
    }

    private (string ClientId, string ClientSecret, string RedirectUri, string FrontendBaseUrl) ReadOAuthSettingsOrDefault(string serverBaseUrl)
    {
        string? Setting(string key) => new[] { _config["GoogleOAuth:"+key], _config["Authentication:Google:"+key] }
            .FirstOrDefault(value=>!string.IsNullOrWhiteSpace(value))?.Trim();
        var clientId = Setting("ClientId") ?? "";
        var clientSecret = Setting("ClientSecret") ?? "";
        var redirectUri = Setting("RedirectUri");
        if (string.IsNullOrWhiteSpace(redirectUri))
        {
            var basePart = string.IsNullOrWhiteSpace(serverBaseUrl) ? "http://localhost:9093" : serverBaseUrl.TrimEnd('/');
            redirectUri = $"{basePart}/api/identity/auth/google/callback";
        }
        var frontendBase = (Setting("FrontendBaseUrl") ?? "http://localhost:1420").TrimEnd('/');
        return (clientId, clientSecret, redirectUri, frontendBase);
    }

    private static string ResolveFrontendBase(string? originOrReferer, string fallback)
    {
        if (Uri.TryCreate(originOrReferer, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return $"{uri.Scheme}://{uri.Authority}";
        }
        return fallback;
    }

    private static string NormalizeReturnUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || !raw.StartsWith('/') || raw.StartsWith("//"))
            return "/";
        return raw;
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private void PurgeExpiredStates()
    {
        var now = DateTime.UtcNow;
        foreach (var kv in _pendingStates)
        {
            if (kv.Value.ExpiresAtUtc < now)
                _pendingStates.TryRemove(kv.Key, out _);
        }
    }
}
