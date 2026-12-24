using AmisAssistant.Server.Modules.Identity.Application;
using AmisAssistant.Server.Modules.Identity.Contracts;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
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

    [HttpGet("orgs/{orgId:guid}/companies")]
    public async Task<IActionResult> GetCompaniesCatalog(Guid orgId, CancellationToken ct)
    {
        var registered = await _repo.GetOrgCompaniesAsync(orgId, ct);
        var regSet = registered.Select(c => c.TaxCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var available = new List<AvailableEtaxCompanyDto>();
        var suite = HttpContext.RequestServices.GetService<AmisAssistant.Server.Modules.FdiEInvoice.FdiSuiteService>();
        if (suite != null)
        {
            try
            {
                var etaxList = await suite.CompaniesAsync();
                foreach (var c in etaxList.OrderBy(x => x.TaxCode))
                {
                    if (!string.IsNullOrWhiteSpace(c.TaxCode))
                    {
                        available.Add(new AvailableEtaxCompanyDto(
                            c.TaxCode.Trim(),
                            string.IsNullOrWhiteSpace(c.CompanyName) ? c.TaxCode.Trim() : c.CompanyName.Trim(),
                            regSet.Contains(c.TaxCode.Trim())));
                    }
                }
            }
            catch
            {
                // Ignore eTax repository unavailability when listing IAM companies.
            }
        }
        return Ok(new OrgCompaniesCatalogDto(registered, available));
    }

    [HttpPost("orgs/{orgId:guid}/companies/{taxCode}")]
    public async Task<IActionResult> RegisterCompany(Guid orgId, string taxCode,
        [FromQuery] string? companyName = null, CancellationToken ct = default)
    {
        if (((Workspace)HttpContext.Items[typeof(Workspace)]!).Role != "OWNER") return StatusCode(403);
        if (!System.Text.RegularExpressions.Regex.IsMatch(taxCode, @"^[0-9]{10}(-?[0-9]{3})?\z")) return BadRequest();
        var suite = HttpContext.RequestServices.GetService<AmisAssistant.Server.Modules.FdiEInvoice.FdiSuiteService>();
        var company = suite != null ? (await suite.CompaniesAsync()).FirstOrDefault(c => c.TaxCode == taxCode) : null;
        var resolvedName = !string.IsNullOrWhiteSpace(company?.CompanyName)
            ? company.CompanyName
            : !string.IsNullOrWhiteSpace(companyName)
                ? companyName.Trim()
                : taxCode;
        try { await _repo.RegisterCompanyAsync(orgId, taxCode, resolvedName, ResolveActorSub(), ct); }
        catch (InvalidOperationException) { return Conflict(); }
        if (company == null && suite != null) await suite.SaveCompanyAsync(taxCode, string.IsNullOrWhiteSpace(companyName) ? "MST " + taxCode : companyName.Trim());
        return NoContent();
    }

    [HttpDelete("orgs/{orgId:guid}/companies/{taxCode}")]
    public async Task<IActionResult> DeleteCompany(
        Guid orgId,
        string taxCode,
        [FromServices] DriveSnapshotService? snapshotService = null,
        CancellationToken ct = default)
    {
        if (((Workspace)HttpContext.Items[typeof(Workspace)]!).Role != "OWNER") return StatusCode(403);
        try
        {
            await _repo.DeleteCompanyAsync(orgId, taxCode.Trim(), ResolveActorSub(), ct);
            snapshotService?.InvalidateCache(orgId, taxCode.Trim());
            return Ok(new { success = true });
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

    [HttpPost("orgs/{orgId:guid}/companies/{taxCode}/vault")]
    public async Task<IActionResult> AssignCompanyVault(
        Guid orgId,
        string taxCode,
        [FromBody] AssignCompanyVaultRequest req,
        [FromServices] IGoogleDriveStorageClient driveStorage,
        [FromServices] Microsoft.AspNetCore.DataProtection.IDataProtectionProvider dp,
        CancellationToken ct)
    {
        var w = (Workspace)HttpContext.Items[typeof(Workspace)]!;
        if (w.Role != "OWNER" || !w.Permissions.Contains("DRIVE:MANAGE") ||
            !w.Companies.TryGetValue(taxCode, out var rights) || !rights.Contains("DRIVE:MANAGE"))
            return StatusCode(403);
        try
        {
            var cleanTaxCode = taxCode.Trim();
            await _repo.AssignCompanyToVaultAsync(orgId, ResolveActorSub(), cleanTaxCode, req.VaultId, ct);
            var target = await _repo.ResolveDrive(orgId, cleanTaxCode, null, ct);
            if (target != null)
            {
                var vaultKey = target.Value.Key;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                        var refresh = dp.CreateProtector("THL.Drive.v1", orgId.ToString()).Unprotect(vaultKey.Cipher);
                        var token = await driveStorage.RefreshAccessTokenAsync(refresh, cts.Token);
                        await driveStorage.EnsureAccountingFoldersAsync(token, vaultKey.Root, cleanTaxCode, cts.Token);
                    }
                    catch
                    {
                        // Vault mapping is committed; folder provisioning will retry on next upload/sync if Google is transiently unreachable.
                    }
                });
            }
            return Ok(new { success = true });
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 50002)
        {
            return NotFound(new { message = "Không tìm thấy kho Drive hoặc doanh nghiệp hợp lệ." });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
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

    [HttpDelete("orgs/{orgId:guid}/members/{memberId:guid}")]
    public async Task<IActionResult> DeleteMember(Guid orgId, Guid memberId, CancellationToken ct)
    {
        if (((Workspace)HttpContext.Items[typeof(Workspace)]!).Role != "OWNER") return StatusCode(403);
        try
        {
            await _repo.DeleteMemberAsync(orgId, memberId, ResolveActorSub(), ct);
            return Ok(new { success = true });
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

    [HttpGet("orgs/{orgId:guid}/teams/{teamId:guid}")]
    public async Task<IActionResult> GetTeamDetail(Guid orgId, Guid teamId, CancellationToken ct)
    {
        var detail = await _repo.GetTeamDetailAsync(orgId, teamId, ct);
        return detail == null ? NotFound() : Ok(detail);
    }

    [HttpPut("orgs/{orgId:guid}/teams/{teamId:guid}")]
    public async Task<IActionResult> UpdateTeam(Guid orgId, Guid teamId, [FromBody] UpdateTeamMembershipRequest req, CancellationToken ct)
    {
        try
        {
            return Ok(await _repo.UpdateTeamAsync(orgId, teamId, req, ResolveActorSub(), ct));
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
    }

    [HttpGet("orgs/{orgId:guid}/drives")]
    public async Task<IActionResult> GetDrives(Guid orgId, CancellationToken ct)
    {
        var w = (Workspace)HttpContext.Items[typeof(Workspace)]!;
        return Ok(await _repo.GetDriveVaultsAsync(orgId, ct, w.Role=="OWNER" ? null : ResolveActorSub()));
    }

    [HttpDelete("orgs/{orgId:guid}/drives/{vaultId:guid}")]
    public async Task<IActionResult> DeleteDriveVault(
        Guid orgId,
        Guid vaultId,
        [FromServices] DriveVaultQuotaRefreshService? quotaRefresh = null,
        CancellationToken ct = default)
    {
        var w = (Workspace)HttpContext.Items[typeof(Workspace)]!;
        if (w.Role != "OWNER" || !w.Permissions.Contains("DRIVE:MANAGE")) return StatusCode(403);
        try
        {
            await _repo.DeleteDriveVaultAsync(orgId, vaultId, ResolveActorSub(), ct);
            quotaRefresh?.ClearFailureState(vaultId);
            return Ok(new { success = true });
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
