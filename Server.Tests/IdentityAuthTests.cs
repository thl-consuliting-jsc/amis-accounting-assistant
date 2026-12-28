using AmisAssistant.Server.Modules.Identity.Application;
using AmisAssistant.Server.Modules.Identity.Contracts;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Server.Tests;

public sealed class IdentityAuthTests
{
    [Fact]
    public void StartGoogleAuth_ThrowsNotImplemented_WhenCredentialsMissing()
    {
        var auth = CreateAuthService(new Dictionary<string, string?>());
        Assert.Throws<NotImplementedException>(() =>
            auth.StartGoogleAuth("/etax", "http://localhost:9092", "http://localhost:1420"));
    }

    [Fact]
    public void StartGoogleAuth_GeneratesPkceAndStateUrl_WhenConfigured()
    {
        var auth = CreateAuthService(new Dictionary<string, string?>
        {
            ["Authentication:Google:ClientId"] = "test-client-id.apps.googleusercontent.com",
            ["Authentication:Google:ClientSecret"] = "test-secret"
        });

        var res = auth.StartGoogleAuth("/etax", "http://localhost:9092", "http://localhost:1420");

        Assert.StartsWith("https://accounts.google.com/o/oauth2/v2/auth?", res.AuthorizationUrl);
        Assert.Contains("client_id=test-client-id.apps.googleusercontent.com", res.AuthorizationUrl);
        Assert.Contains("code_challenge_method=S256", res.AuthorizationUrl);
        Assert.Contains("redirect_uri=" + Uri.EscapeDataString("http://localhost:9092/api/identity/auth/google/callback"), res.AuthorizationUrl);
    }

    [Fact]
    public async Task Callback_HandlesAccessDeniedAndInvalidState()
    {
        var auth = CreateAuthService(new Dictionary<string, string?>
        {
            ["Authentication:Google:ClientId"] = "test-client-id",
            ["Authentication:Google:ClientSecret"] = "test-secret",
            ["Authentication:Google:FrontendBaseUrl"] = "http://localhost:1420"
        });

        var denied = await auth.HandleGoogleCallbackAsync(
            code: null, state: "missing", error: "access_denied", errorDescription: null, "http://localhost:9092");
        Assert.Equal("http://localhost:1420/login?error=access_denied", denied.RedirectUrl);
        Assert.Null(denied.ProtectedSessionCookieValue);

        var invalidState = await auth.HandleGoogleCallbackAsync(
            code: "abc", state: "unknown-state", error: null, errorDescription: null, "http://localhost:9092");
        Assert.Equal("http://localhost:1420/login?error=invalid_state", invalidState.RedirectUrl);
        Assert.Null(invalidState.ProtectedSessionCookieValue);
    }

    [Theory]
    [InlineData(true, "http://localhost:1420/")]
    [InlineData(false, "http://localhost:1420/login?error=invalid_state")]
    public async Task ReopeningAUsedSignInAddressReturnsToTheApp(bool signedIn, string expected)
    {
        var auth = CreateAuthService(new Dictionary<string, string?>
        {
            ["Authentication:Google:ClientId"] = "test-client-id",
            ["Authentication:Google:ClientSecret"] = "test-secret",
            ["Authentication:Google:FrontendBaseUrl"] = "http://localhost:1420"
        });
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        if (signedIn)
            http.Request.Headers.Cookie = $"{GoogleAuthService.SessionCookieName}={Uri.EscapeDataString(auth.ProtectSession("sub-1", "user@example.com", "Kế toán", null))}";
        var controller = new AmisAssistant.Server.Modules.Identity.Endpoints.AuthController(auth) { ControllerContext = new() { HttpContext = http } };

        var result = await controller.GoogleCallback(code: "used-code", state: "used-state");

        Assert.Equal(expected, Assert.IsType<Microsoft.AspNetCore.Mvc.RedirectResult>(result).Url);
        Assert.False(http.Response.Headers.ContainsKey("Set-Cookie"), "Mã cũ không được tạo phiên đăng nhập mới");
    }

    [Fact]
    public void SessionCookie_AuthenticatesIdentityWithoutEmbeddingPermissions()
    {
        var dp = DataProtectionProvider.Create("THL.Tests");
        var vault = new CompanyVaultService(new StubQuotaClient(), dp);
        var auth = CreateAuthService(new Dictionary<string, string?>(), vault, dp);

        string cookie = auth.ProtectSession("sub-user-1", "user@thl.vn", "Kế toán A", null);
        var session = auth.ReadSession(cookie);
        Assert.True(session.Authenticated);
        Assert.Equal("sub-user-1", session.User!.GoogleSub);
        Assert.Null(session.User.MembershipStatus);

        Assert.Null(session.User.Role);
        Assert.Null(session.User.CompanyTaxCode);
        Assert.False(auth.ReadSession("invalid").Authenticated);
    }

    [Fact]
    public void StartGoogleAuth_AllowsOrgLevelLinkVault_WithoutTaxCode()
    {
        var auth = CreateAuthService(new Dictionary<string, string?>
        {
            ["GoogleOAuth:ClientId"] = "test-client-id.apps.googleusercontent.com",
            ["GoogleOAuth:ClientSecret"] = "test-secret"
        });

        var res = auth.StartGoogleAuth(
            returnUrl: "/admin/iam",
            serverBaseUrl: "https://app.thlconsulting.vn",
            frontendOrigin: "https://app.thlconsulting.vn",
            mode: "link_vault",
            taxCode: null,
            companyName: null,
            orgId: Guid.NewGuid(),
            actor: "owner-sub");

        Assert.Contains("access_type=offline", res.AuthorizationUrl);
        Assert.Contains("prompt=consent", res.AuthorizationUrl);
        Assert.Contains("drive.file", res.AuthorizationUrl);
    }

    [Fact]
    public void BuildDriveRootFolderName_FormatsTaxCodeAndCompanyName()
    {
        var orgId = Guid.Parse("3dec00eb-9893-4323-831a-76e770f2f1d0");

        Assert.Equal(
            "0101234567-Công ty TNHH ABC",
            GoogleAuthService.BuildDriveRootFolderName("0101234567", "Công ty TNHH ABC", orgId));
        Assert.Equal(
            "0101234567-Công ty A-B",
            GoogleAuthService.BuildDriveRootFolderName("0101234567", "  Công ty   A/B  ", orgId));
        Assert.Equal(
            "0101234567",
            GoogleAuthService.BuildDriveRootFolderName("0101234567", "0101234567", orgId));
        Assert.Equal(
            "0101234567",
            GoogleAuthService.BuildDriveRootFolderName("0101234567", null, orgId));
        Assert.Equal(
            "Tổ chức Kế toán THL",
            GoogleAuthService.BuildDriveRootFolderName("", "Tổ chức Kế toán THL", orgId));
        Assert.Equal(
            "THL_3dec00eb98934323831a76e770f2f1d0",
            GoogleAuthService.BuildDriveRootFolderName("", null, orgId));
    }

    private static GoogleAuthService CreateAuthService(
        Dictionary<string, string?> settings,
        CompanyVaultService? vault = null,
        IDataProtectionProvider? dp = null)
    {
        dp ??= DataProtectionProvider.Create("THL.Tests");
        vault ??= new CompanyVaultService(new StubQuotaClient(), dp);
        var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        return new GoogleAuthService(config, new DummyHttpFactory(), vault, dp);
    }

    private sealed class DummyHttpFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    private sealed class StubQuotaClient : IGoogleDriveQuotaClient
    {
        public Task<QuotaEvaluationResult> EvaluateQuotaAsync(
            string? accessToken, long? reportedLimitBytes, long? reportedUsageBytes, CancellationToken ct = default)
        {
            long limit = reportedLimitBytes ?? 15L * 1024 * 1024 * 1024;
            long usage = reportedUsageBytes ?? 0;
            return Task.FromResult(new QuotaEvaluationResult(
                limit, usage, limit - usage, true, QuotaVerificationStatus.Sufficient10Gb, "OK"));
        }
    }
}
