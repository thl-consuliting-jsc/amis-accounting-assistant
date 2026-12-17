namespace AmisAssistant.Server.Modules.Identity.Contracts;

public sealed record GoogleOAuthStartResponse(string AuthorizationUrl);

public sealed record AuthUserSessionDto(
    string GoogleSub,
    string Email,
    string DisplayName,
    string? PictureUrl,
    string? CompanyTaxCode,
    string? MembershipStatus,
    string? Role = null);

public sealed record AuthSessionResponse(
    bool Authenticated,
    AuthUserSessionDto? User);
