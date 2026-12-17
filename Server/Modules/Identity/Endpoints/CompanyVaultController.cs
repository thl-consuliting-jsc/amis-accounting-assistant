using AmisAssistant.Server.Modules.Identity.Application;
using AmisAssistant.Server.Modules.Identity.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace AmisAssistant.Server.Modules.Identity.Endpoints;

[ApiController]
[Route("api/identity/companies/{taxCode}")]
public sealed class CompanyVaultController : ControllerBase
{
    private readonly CompanyVaultService _vaults;

    public CompanyVaultController(CompanyVaultService vaults)
    {
        _vaults = vaults;
    }

    [HttpGet("vault")]
    public IActionResult GetVault(string taxCode)
    {
        try
        {
            var status = _vaults.GetVaultStatus(taxCode);
            return status is not null ? Ok(status) : Ok(new { companyTaxCode = taxCode, isConnected = false });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost("vault/check-quota")]
    public async Task<IActionResult> CheckQuota(
        string taxCode,
        [FromBody] LinkCompanyVaultRequest request,
        CancellationToken ct = default)
    {
        try
        {
            var result = await _vaults.CheckQuotaAsync(
                request.DriveAccessToken,
                request.ReportedLimitBytes,
                request.ReportedUsageBytes,
                ct);
            return Ok(result);
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost("vault/link")]
    public async Task<IActionResult> LinkVault(
        string taxCode,
        [FromBody] LinkCompanyVaultRequest request,
        CancellationToken ct = default)
    {
        try
        {
            return Ok(await _vaults.LinkVaultAsync(taxCode, request, ct));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("members")]
    public IActionResult GetMembers(string taxCode)
    {
        try
        {
            return Ok(_vaults.GetMembers(taxCode));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost("members/request-join")]
    public IActionResult RequestJoin(string taxCode, [FromBody] RequestJoinCompanyRequest request)
    {
        try
        {
            return Ok(_vaults.RequestJoin(taxCode, request));
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost("members/{memberId}/approve")]
    public IActionResult ApproveMember(string taxCode, string memberId, [FromBody] ReviewMemberRequest request)
    {
        try
        {
            return Ok(_vaults.ApproveMember(taxCode, memberId, request));
        }
        catch (UnauthorizedAccessException ex)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { message = ex.Message });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost("members/{memberId}/revoke")]
    public IActionResult RevokeMember(string taxCode, string memberId, [FromBody] ReviewMemberRequest request)
    {
        try
        {
            return Ok(_vaults.RevokeMember(taxCode, memberId, request));
        }
        catch (UnauthorizedAccessException ex)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { message = ex.Message });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("audit-logs")]
    public IActionResult GetAuditLogs(string taxCode)
    {
        try
        {
            return Ok(_vaults.GetAuditLogs(taxCode));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("drive/files")]
    public async Task<IActionResult> ListDriveFiles(
        string taxCode,
        [FromQuery] string? category = null,
        CancellationToken ct = default)
    {
        try
        {
            var token = Request.Headers["X-Drive-Access-Token"].FirstOrDefault();
            return Ok(await _vaults.ListDriveFilesAsync(taxCode, category, token, ct));
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost("drive/files")]
    [RequestSizeLimit(104_857_600)]
    public async Task<IActionResult> UploadDriveFile(
        string taxCode,
        [FromQuery] string? category,
        IFormFile? file,
        [FromQuery] string? actorSub = null,
        CancellationToken ct = default)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { message = "Vui lòng chọn tệp hợp lệ để tải lên Google Drive." });

        try
        {
            var token = Request.Headers["X-Drive-Access-Token"].FirstOrDefault();
            await using var stream = file.OpenReadStream();
            var result = await _vaults.UploadDriveFileAsync(
                taxCode,
                category,
                file.FileName,
                file.ContentType ?? "application/octet-stream",
                stream,
                actorSub ?? "system",
                token,
                ct);
            return Ok(result);
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("drive/files/{fileId}/download")]
    public async Task<IActionResult> DownloadDriveFile(
        string taxCode,
        string fileId,
        CancellationToken ct = default)
    {
        try
        {
            var token = Request.Headers["X-Drive-Access-Token"].FirstOrDefault();
            var (stream, fileName, contentType) = await _vaults.DownloadDriveFileAsync(taxCode, fileId, token, ct);
            return File(stream, contentType, fileName);
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }
}
