using AmisAssistant.Server.Modules.Identity.Infrastructure;
using AmisAssistant.Server.Modules.Identity.Application;
using Microsoft.AspNetCore.Mvc;

namespace AmisAssistant.Server.Modules.Identity.Endpoints;

[ApiController]
[Route("api/identity/auth")]
public sealed class AuthController : ControllerBase
{
    private readonly GoogleAuthService _auth;

    public AuthController(GoogleAuthService auth)
    {
        _auth = auth;
    }

    [HttpGet("google/start")]
    public async Task<IActionResult> StartGoogle([FromServices] SqlIdentityRepository repo,
        [FromQuery] string? returnUrl = "/",
        [FromQuery] string? mode = "login",
        [FromQuery] string? taxCode = null,
        [FromQuery] string? companyName = null)
    {
        try
        {
            string serverBaseUrl = $"{Request.Scheme}://{Request.Host}";
            string? frontendOrigin = Request.Headers.Origin.FirstOrDefault()
                ?? Request.Headers.Referer.FirstOrDefault();
            Guid? org=null;
            string? actor=null;
            if(string.Equals(mode,"link_vault",StringComparison.OrdinalIgnoreCase))
            {
                var current=_auth.ReadSession(Request.Cookies[GoogleAuthService.SessionCookieName]).User;
                if(current==null)return Unauthorized();
                bool hasTaxCode = !string.IsNullOrWhiteSpace(taxCode);
                if(!Guid.TryParse(Request.Headers["X-Organization-Id"],out var id) ||
                   !(await repo.AccessAsync(current,false,HttpContext.RequestAborted)).Any(w=>w.OrgId==id &&
                     (w.Role is "OWNER" or "DRIVE_MANAGER") && (hasTaxCode
                       ? (w.Companies.TryGetValue(taxCode!.Trim(),out var p) && p.Contains("DRIVE:MANAGE"))
                       : w.Permissions.Contains("DRIVE:MANAGE"))))
                    return StatusCode(403);
                actor=current.GoogleSub;
                org=id;
            }
            var result = _auth.StartGoogleAuth(returnUrl, serverBaseUrl, frontendOrigin, mode, taxCode, companyName,org,actor);
            var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri(result.AuthorizationUrl).Query);
            Response.Cookies.Append("thl_oauth_state",query["state"].ToString(), new CookieOptions
            {
                HttpOnly = true, Secure = Request.IsHttps, SameSite = SameSiteMode.Lax,
                Path = "/api/identity/auth/google", MaxAge = TimeSpan.FromMinutes(10)
            });
            return Ok(result);
        }
        catch (NotImplementedException ex)
        {
            return StatusCode(StatusCodes.Status501NotImplemented, new { message = ex.Message });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("google/callback")]
    public async Task<IActionResult> GoogleCallback(
        [FromQuery] string? code = null,
        [FromQuery] string? state = null,
        [FromQuery] string? error = null,
        [FromQuery(Name = "error_description")] string? errorDescription = null,
        CancellationToken ct = default)
    {
        try
        {
            string serverBaseUrl = $"{Request.Scheme}://{Request.Host}";
            var current = _auth.ReadSession(Request.Cookies[GoogleAuthService.SessionCookieName]).User;
            if (string.IsNullOrEmpty(state) || Request.Cookies["thl_oauth_state"] != state)
                return Redirect(_auth.StaleCallbackUrl(serverBaseUrl, current));
            Response.Cookies.Delete("thl_oauth_state",new CookieOptions { Path = "/api/identity/auth/google" });
            var outcome = await _auth.HandleGoogleCallbackAsync(
                code, state, error, errorDescription, serverBaseUrl, ct, current);

            if (!string.IsNullOrWhiteSpace(outcome.ProtectedSessionCookieValue))
            {
                Response.Cookies.Append(
                    GoogleAuthService.SessionCookieName,
                    outcome.ProtectedSessionCookieValue,
                    new CookieOptions
                    {
                        HttpOnly = true,
                        SameSite = SameSiteMode.Lax,
                        Secure = Request.IsHttps,
                        Path = "/",
                        Expires = DateTimeOffset.UtcNow.AddHours(8)
                    });
            }

            return Redirect(outcome.RedirectUrl);
        }
        catch (NotImplementedException ex)
        {
            return StatusCode(StatusCodes.Status501NotImplemented, new { message = ex.Message });
        }
    }

    [HttpGet("session")]
    public IActionResult GetSession()
    {
        Request.Cookies.TryGetValue(GoogleAuthService.SessionCookieName, out string? cookieValue);
        return Ok(_auth.ReadSession(cookieValue));
    }

    [HttpPost("logout")]
    public IActionResult Logout()
    {
        Response.Cookies.Delete(GoogleAuthService.SessionCookieName, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Secure = Request.IsHttps,
            Path = "/"
        });
        return Ok(new { success = true });
    }
}
