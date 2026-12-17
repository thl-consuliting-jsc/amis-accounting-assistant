using AmisAssistant.Server.Modules.Identity.Application;
using AmisAssistant.Server.Modules.Identity.Contracts;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace AmisAssistant.Server.Modules.Identity.Endpoints;

[ApiController]
[Route("api/identity/iam")]
public sealed class IamController : ControllerBase
{
    private readonly SqlIdentityRepository _repo;
    private readonly GoogleAuthService _auth;

    public IamController(SqlIdentityRepository repo, GoogleAuthService auth)
    {
        _repo = repo;
        _auth = auth;
    }

    private string ResolveActorSub()
    {
        if (Request.Cookies.TryGetValue(GoogleAuthService.SessionCookieName, out var cookie))
        {
            var session = _auth.ReadSession(cookie);
            if (session.Authenticated && session.User != null && !string.IsNullOrWhiteSpace(session.User.Email))
            {
                return session.User.GoogleSub;
            }
        }
        throw new UnauthorizedAccessException();
    }

    [HttpPost("orgs/{orgId:guid}/companies/{taxCode}")]
    public async Task<IActionResult> RegisterCompany(Guid orgId, string taxCode,
        [FromServices] AmisAssistant.Server.Modules.FdiEInvoice.FdiSuiteService suite, CancellationToken ct)
    {
        if (((Workspace)HttpContext.Items[typeof(Workspace)]!).Role != "OWNER") return StatusCode(403);
        if (!System.Text.RegularExpressions.Regex.IsMatch(taxCode, @"^[0-9]{10}(-?[0-9]{3})?\z")) return BadRequest();
        var company = (await suite.CompaniesAsync()).FirstOrDefault(c => c.TaxCode == taxCode);
        try { await _repo.RegisterCompanyAsync(orgId,taxCode,company?.CompanyName ?? taxCode,ResolveActorSub(),ct); }
        catch (InvalidOperationException) { return Conflict(); }
        if (company == null) await suite.SaveCompanyAsync(taxCode, "MST " + taxCode);
        return NoContent();
    }

    [HttpGet("organizations")]
    public async Task<IActionResult> GetOrganizations(CancellationToken ct)
    {
        var orgs = await _repo.GetOrganizationsAsync(ct);
        return Ok(orgs.Where(o => o.OrgId == ((Workspace)HttpContext.Items[typeof(Workspace)]!).OrgId));
    }

    [HttpGet("orgs/{orgId:guid}/dashboard")]
    public async Task<IActionResult> GetDashboard(Guid orgId, CancellationToken ct)
    {
        try
        {
            var w=(Workspace)HttpContext.Items[typeof(Workspace)]!;
            var dto = await _repo.GetDashboardAsync(orgId, ct,w.Role=="OWNER" && w.Permissions.Contains("DRIVE:MANAGE"));
            return Ok(dto);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
    }

    [HttpGet("orgs/{orgId:guid}/members")]
    public async Task<IActionResult> GetMembers(Guid orgId, [FromQuery] string? status = null, CancellationToken ct = default)
    {
        var list = await _repo.GetMembersAsync(orgId, status, ct);
        return Ok(list);
    }

    [HttpPost("orgs/{orgId:guid}/members/invite")]
    public async Task<IActionResult> InviteMember(Guid orgId, [FromBody] InviteOrgMemberRequest req, CancellationToken ct)
    {
        try
        {
            if(req.PrimaryRoleCode?.Trim().ToUpperInvariant()=="OWNER" && ((Workspace)HttpContext.Items[typeof(Workspace)]!).Role!="OWNER")return StatusCode(403);
            var created = await _repo.InviteMemberAsync(orgId, req, ResolveActorSub(), ct);
            return Ok(created);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPut("orgs/{orgId:guid}/members/{memberId:guid}/permissions")]
    public async Task<IActionResult> UpdateMemberPermissions(
        Guid orgId,
        Guid memberId,
        [FromBody] UpdateOrgMemberPermissionsRequest req,
        CancellationToken ct)
    {
        try
        {
            if(req.ExpectedVersion==null)return BadRequest(new {message="Tải lại danh sách trước khi lưu."});
            var updated = await _repo.UpdateMemberPermissionsAsync(orgId, memberId, req, ResolveActorSub(), ct);
            return Ok(updated);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
    }

    [HttpPost("orgs/{orgId:guid}/members/{memberId:guid}/offboard")]
    public async Task<IActionResult> OffboardMember(
        Guid orgId,
        Guid memberId,
        [FromBody] OffboardMemberRequest req,
        CancellationToken ct)
    {
        try{ await _repo.OffboardMemberAsync(orgId, memberId, req, ResolveActorSub(), ct); }
        catch(Microsoft.Data.SqlClient.SqlException ex) when(ex.Number==50001)
        {
            return Conflict(new {message="Không thể bàn giao cho thành viên này."});
        }
        return Ok(new { success = true });
    }

    [HttpGet("orgs/{orgId:guid}/teams")]
    public async Task<IActionResult> GetTeams(Guid orgId, CancellationToken ct)
    {
        return Ok(await _repo.GetTeamsAsync(orgId, ct));
    }

    [HttpPost("orgs/{orgId:guid}/teams")]
    public async Task<IActionResult> CreateTeam(Guid orgId, [FromBody] CreateTeamRequest req, CancellationToken ct)
    {
        try
        {
            return Ok(await _repo.CreateTeamAsync(orgId, req, ResolveActorSub(), ct));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("orgs/{orgId:guid}/drives")]
    public async Task<IActionResult> GetDrives(Guid orgId, CancellationToken ct)
    {
        var w = (Workspace)HttpContext.Items[typeof(Workspace)]!;
        return Ok(await _repo.GetDriveVaultsAsync(orgId, ct, w.Role=="OWNER" ? null : ResolveActorSub()));
    }

    [HttpGet("orgs/{orgId:guid}/period-locks")]
    public async Task<IActionResult> GetPeriodLocks(Guid orgId, CancellationToken ct)
    {
        return Ok(await _repo.GetPeriodLocksAsync(orgId, ct));
    }

    [HttpPost("orgs/{orgId:guid}/period-locks")]
    public async Task<IActionResult> SetPeriodLock(Guid orgId, [FromBody] SetPeriodLockRequest req, CancellationToken ct)
    {
        await _repo.SetPeriodLockAsync(orgId, req, ResolveActorSub(), ct);
        return Ok(new { success = true });
    }

    [HttpGet("orgs/{orgId:guid}/audit-logs")]
    public async Task<IActionResult> GetAuditLogs(
        Guid orgId,
        [FromQuery] string? source = null,
        [FromQuery] int limit = 100,
        CancellationToken ct = default)
    {
        return Ok(await _repo.GetAuditLogsAsync(orgId, source, limit, ct));
    }
}
