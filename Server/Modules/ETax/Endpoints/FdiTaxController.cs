using AmisAssistant.Server.Modules.FdiEInvoice;
using FdiEInvoice.Core.Models;
using Microsoft.AspNetCore.Mvc;

namespace AmisAssistant.Server.Controllers.Invoicing;

[ApiController]
[Route("api/etax")]
[Route("api/fdi-einvoice")]
public sealed class FdiTaxController : ControllerBase
{
    private readonly FdiTaxSuiteService _taxSuite;
    private readonly FdiTaxSyncJobService _taxJobs;

    public FdiTaxController(FdiTaxSuiteService taxSuite, FdiTaxSyncJobService taxJobs)
    {
        _taxSuite = taxSuite;
        _taxJobs = taxJobs;
    }

    [HttpGet("tax/portal/captcha")]
    public Task<IActionResult> GetCaptcha([FromQuery] string portal = "DICH_VU_CONG", [FromQuery] string? sessionId = null,
        CancellationToken ct = default) =>
        Run(async () => Ok(await _taxSuite.InitOrRefreshCaptchaAsync(portal, sessionId, ct)));

    [HttpPost("tax/portal/login")]
    public Task<IActionResult> Login([FromBody] FdiTaxPortalLoginRequest request, CancellationToken ct = default) =>
        Run(async () => Ok(await _taxSuite.LoginPortalAsync(request, ct)));

    [HttpGet("companies/{taxCode}/tax/declarations")]
    public Task<IActionResult> Declarations(string taxCode, [FromQuery] FdiTaxQueryRequest query) =>
        Run(async () => Ok(await _taxSuite.QueryToKhaiAsync(taxCode, query)));

    [HttpGet("companies/{taxCode}/tax/declarations/{id}/file")]
    public Task<IActionResult> DownloadToKhaiFile(string taxCode, string id) =>
        Run(async () => ServeFile(await _taxSuite.GetToKhaiFilePathAsync(taxCode, id)));

    [HttpGet("companies/{taxCode}/tax/declarations/{id}/notifications/{notifId}/file")]
    public Task<IActionResult> DownloadNotificationFile(string taxCode, string id, string notifId) =>
        Run(async () => ServeFile(await _taxSuite.GetNotificationFilePathAsync(taxCode, id, notifId)));

    [HttpGet("companies/{taxCode}/tax/declarations/{id}/attachments/{attId}/file")]
    public Task<IActionResult> DownloadAttachmentFile(string taxCode, string id, string attId) =>
        Run(async () => ServeFile(await _taxSuite.GetAttachmentFilePathAsync(taxCode, id, attId)));

    [HttpGet("companies/{taxCode}/tax/payment-vouchers")]
    public Task<IActionResult> PaymentVouchers(string taxCode, [FromQuery] FdiGntQueryRequest query) =>
        Run(async () => Ok(await _taxSuite.QueryGiayNopTienAsync(taxCode, query)));

    [HttpGet("companies/{taxCode}/tax/payment-vouchers/{id}/file")]
    public Task<IActionResult> DownloadGntFile(string taxCode, string id) =>
        Run(async () => ServeFile(await _taxSuite.GetGntFilePathAsync(taxCode, id)));

    [HttpPost("companies/{taxCode}/tax/sync")]
    public Task<IActionResult> Sync(string taxCode, [FromBody] FdiTaxSyncRequest request, CancellationToken ct = default) =>
        Run(async () => Ok(await _taxSuite.SyncAsync(taxCode, request, null, ct)));

    [HttpPost("companies/{taxCode}/tax/jobs")]
    public Task<IActionResult> StartSyncJob(string taxCode, [FromBody] FdiTaxSyncRequest request) =>
        Run(() => Task.FromResult<IActionResult>(Accepted(_taxJobs.Enqueue(taxCode, request))));

    [HttpGet("companies/{taxCode}/tax/jobs/latest")]
    public Task<IActionResult> LatestSyncJob(string taxCode) =>
        Run(() => Task.FromResult<IActionResult>(_taxJobs.Latest(taxCode) is { } job ? Ok(job) : NotFound()));

    [HttpGet("companies/{taxCode}/tax/jobs/{id:guid}")]
    public Task<IActionResult> SyncJob(string taxCode, Guid id) =>
        Run(() => Task.FromResult<IActionResult>(_taxJobs.Get(taxCode, id) is { } job ? Ok(job) : NotFound()));

    [HttpGet("companies/{taxCode}/tax/history")]
    public Task<IActionResult> History(string taxCode) =>
        Run(async () => Ok(await _taxSuite.HistoryAsync(taxCode)));

    [HttpDelete("companies/{taxCode}/tax/data")]
    public Task<IActionResult> DeleteData(string taxCode, [FromBody] FdiTaxDeleteRequest request) =>
        Run(async () =>
        {
            var (deletedToKhai, deletedGiayNopTien) = await _taxSuite.DeleteTaxDataAsync(taxCode, request);
            return Ok(new { success = true, deletedToKhai, deletedGiayNopTien });
        });

    [HttpGet("companies/{taxCode}/tax/export")]
    public Task<IActionResult> Export(string taxCode, [FromQuery] FdiTaxExportRequest request, CancellationToken ct) =>
        Run(async () =>
        {
            var (directory, zipPath, _) = await _taxSuite.ExportPackageZipAsync(taxCode, request, ct);
            Response.OnCompleted(() =>
            {
                if (System.IO.Directory.Exists(directory)) System.IO.Directory.Delete(directory, true);
                return Task.CompletedTask;
            });
            return PhysicalFile(zipPath, "application/zip", Path.GetFileName(zipPath));
        });

    [HttpGet("companies/{taxCode}/tax/parity")]
    public Task<IActionResult> Parity(string taxCode) =>
        Run(async () => Ok(await _taxSuite.CompareWithReferenceAsync(taxCode)));

    private IActionResult ServeFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !System.IO.File.Exists(path)) return NotFound();
        string ext = Path.GetExtension(path).ToLowerInvariant();
        string contentType = ext switch
        {
            ".xml" => "application/xml",
            ".pdf" => "application/pdf",
            ".xls" => "application/vnd.ms-excel",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            _ => "application/octet-stream"
        };
        return PhysicalFile(path, contentType, Path.GetFileName(path));
    }

    private async Task<IActionResult> Run(Func<Task<IActionResult>> action)
    {
        try { return await action(); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (UnauthorizedAccessException ex) { return Unauthorized(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return UnprocessableEntity(new { message = ex.Message }); }
    }
}
