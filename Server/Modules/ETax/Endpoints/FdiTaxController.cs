using AmisAssistant.Server.Modules.FdiEInvoice;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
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
    private readonly GdtCaptchaOcrService _captchaOcr;

    public FdiTaxController(FdiTaxSuiteService taxSuite, FdiTaxSyncJobService taxJobs,
        GdtCaptchaOcrService captchaOcr)
    {
        _taxSuite = taxSuite;
        _taxJobs = taxJobs;
        _captchaOcr = captchaOcr;
    }

    [HttpGet("tax/portal/captcha")]
    public Task<IActionResult> GetCaptcha([FromQuery] string portal = "DICH_VU_CONG", [FromQuery] string? sessionId = null,
        CancellationToken ct = default) =>
        Run(async () => Ok(await _taxSuite.InitOrRefreshCaptchaAsync(portal, sessionId, ct)));

    [HttpPost("tax/portal/captcha/recognize")]
    public async Task<IActionResult> RecognizeCaptcha([FromBody] FdiTaxCaptchaOcrRequest request,
        CancellationToken ct)
    {
        string? profile = request.Portal switch
        {
            "DICH_VU_CONG" => "dvc",
            "THUE_DIEN_TU" => "thuedientu",
            "CA_NHAN" => "canhan",
            _ => null
        };
        if (profile == null) return BadRequest(new { message = "Cổng CAPTCHA không hợp lệ." });
        if (string.IsNullOrWhiteSpace(request.ImageBase64) || request.ImageBase64.Length > 120_000)
            return BadRequest(new { message = "Ảnh CAPTCHA không hợp lệ hoặc quá lớn." });
        try
        {
            byte[] image = Convert.FromBase64String(request.ImageBase64);
            if (image.Length < 8 || image.Length > 90_000 ||
                !image.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
                return BadRequest(new { message = "Chỉ nhận ảnh CAPTCHA PNG." });
            string answer = await _captchaOcr.RecognizeAsync(image, ct, profile);
            return Ok(new { answer });
        }
        catch (FormatException)
        {
            return BadRequest(new { message = "Dữ liệu ảnh CAPTCHA không hợp lệ." });
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            return Ok(new { answer = "", message = "Chưa nhận diện được tự động; vui lòng nhập mã bằng tay." });
        }
    }

    [HttpPost("tax/portal/login")]
    public Task<IActionResult> Login([FromBody] FdiTaxPortalLoginRequest request, CancellationToken ct = default) =>
        Run(async () =>
        {
            var workspace = (Workspace)HttpContext.Items[typeof(Workspace)]!;
            var code = request.TaxCode?.Trim();
            if (string.IsNullOrWhiteSpace(code))
            {
                var username = request.Username.Trim();
                int suffix = username.IndexOf("-QL", StringComparison.OrdinalIgnoreCase);
                code = suffix > 0 ? username[..suffix] : username;
            }
            if (!workspace.Companies.TryGetValue(code, out var rights) ||
                !rights.Contains("ETAX:VIEW") || !rights.Contains("ETAX:SYNC") ||
                !rights.Contains("GNT:VIEW") || !rights.Contains("GNT:SYNC"))
                return StatusCode(StatusCodes.Status403Forbidden);
            return Ok(await _taxSuite.LoginPortalAsync(request, ct));
        });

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

public sealed class FdiTaxCaptchaOcrRequest
{
    public string Portal { get; set; } = "";
    public string ImageBase64 { get; set; } = "";
}
