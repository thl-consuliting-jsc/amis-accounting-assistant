using FdiEInvoice.Core.Services.OriginalInvoice;
using AmisAssistant.Server.Modules.FdiEInvoice;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using FdiEInvoice.Core.Services;
using Microsoft.AspNetCore.Mvc;

namespace AmisAssistant.Server.Controllers.Invoicing;

[ApiController]
[Route("api/etax")]
[Route("api/fdi-einvoice")]
public sealed class FdiEInvoiceController : ControllerBase
{
    private readonly FdiSuiteService _suite;
    private readonly FdiSyncJobService _jobs;
    private readonly GdtCaptchaOcrService _captchaOcr;
    private Workspace Scope => (Workspace)HttpContext.Items[typeof(Workspace)]!;

    public FdiEInvoiceController(FdiSuiteService suite, FdiSyncJobService jobs, GdtCaptchaOcrService captchaOcr)
    {
        _suite = suite;
        _jobs = jobs;
        _captchaOcr = captchaOcr;
    }

    [HttpGet("companies")]
    public Task<IActionResult> Companies() => Run(async () => Ok((await _suite.CompaniesAsync())
        .Where(x => Scope.Companies.TryGetValue(x.TaxCode, out var rights) && WorkspaceGate.HasBusinessView(rights))
        .Select(x => new
        {
            x.TaxCode,
            x.CompanyName,
            x.CompanyType,
            x.GdtUsername,
            x.TdtUsername,
            HasToken = !string.IsNullOrWhiteSpace(x.SavedToken),
            x.TokenUpdatedAt
        })));

    [HttpGet("companies/lookup/{taxCode}")]
    public Task<IActionResult> LookupCompany(string taxCode) =>
        Run(async () =>
        {
            var info = await _suite.LookupCompanyByTaxCodeAsync(taxCode);
            return Ok(new
            {
                taxCode = info.Mst,
                companyName = info.Name ?? "",
                address = info.Address ?? "",
                status = info.Status ?? ""
            });
        });

    [HttpPost("companies/{taxCode}")]
    public Task<IActionResult> SaveCompany(string taxCode, [FromBody] FdiCompanyRequest request) =>
        Run(async () =>
        {
            var company = await _suite.SaveCompanyAsync(
                taxCode,
                request.CompanyName,
                request.CompanyType,
                request.GdtUsername,
                request.GdtPassword,
                request.TdtUsername,
                request.TdtPassword);
            return Ok(new
            {
                company.TaxCode,
                company.CompanyName,
                company.CompanyType,
                company.GdtUsername,
                company.TdtUsername,
                HasToken = !string.IsNullOrWhiteSpace(company.SavedToken),
                company.TokenUpdatedAt
            });
        });

    [HttpPut("companies/{taxCode}/credentials")]
    public Task<IActionResult> SaveCompanyCredentials(string taxCode, [FromBody] FdiCompanyCredentialsRequest request) =>
        Run(async () =>
        {
            var company = await _suite.SaveCompanyCredentialsAsync(
                taxCode,
                request.CompanyName,
                request.CompanyType,
                request.GdtUsername,
                request.GdtPassword,
                request.TdtUsername,
                request.TdtPassword);
            return Ok(new
            {
                company.TaxCode,
                company.CompanyName,
                company.CompanyType,
                company.GdtUsername,
                company.TdtUsername,
                HasToken = !string.IsNullOrWhiteSpace(company.SavedToken),
                company.TokenUpdatedAt
            });
        });

    [HttpPost("companies/import-batch")]
    public Task<IActionResult> ImportCompaniesBatch([FromBody] List<FdiCompanyCredentialsRequest> items) =>
        Run(async () =>
        {
            if (items == null || items.Count == 0)
                return BadRequest(new { message = "Danh sách doanh nghiệp trống." });

            int imported = 0;
            foreach (var item in items)
            {
                if (string.IsNullOrWhiteSpace(item.TaxCode)) continue;
                await _suite.SaveCompanyCredentialsAsync(
                    item.TaxCode,
                    item.CompanyName,
                    item.CompanyType,
                    item.GdtUsername,
                    item.GdtPassword,
                    item.TdtUsername,
                    item.TdtPassword);
                imported++;
            }

            var all = await _suite.CompaniesAsync();
            return Ok(new { imported, total = all.Count });
        });

    [HttpGet("companies/{taxCode}/invoices")]
    public Task<IActionResult> Invoices(string taxCode, [FromQuery] FdiQueryRequest request) =>
        Run(async () =>
        {
            var (items, total, totalPreTax, totalTax, totalAmount) = await _suite.InvoicesWithSummaryAsync(taxCode, request);
            return Ok(new { items, total, totalPreTax, totalTax, totalAmount });
        });

    [HttpGet("companies/{taxCode}/lines")]
    public Task<IActionResult> Lines(string taxCode, [FromQuery] FdiQueryRequest request) =>
        Run(async () => Ok(await _suite.LinesAsync(taxCode, request)));

    [HttpGet("companies/{taxCode}/invoices/{id}")]
    public Task<IActionResult> Invoice(string taxCode, string id) =>
        Run(async () => await _suite.InvoiceAsync(taxCode, id) is { } invoice
            ? Ok(invoice) : NotFound());

    [HttpPut("companies/{taxCode}/invoices/{id}/flags")]
    public Task<IActionResult> UpdateFlags(string taxCode, string id, [FromBody] FdiFlagsRequest request) =>
        Run(async () => await _suite.UpdateFlagsAsync(taxCode, id, request.IsRejectedForDeclaration,
            request.IsNotDeductible, request.IsNotForDeclaration)
            ? Ok(new { success = true }) : NotFound());

    [HttpPost("companies/{taxCode}/import")]
    [RequestSizeLimit(104_857_600)]
    public Task<IActionResult> Import(string taxCode, [FromForm] List<IFormFile> files) =>
        Run(async () =>
        {
            if (files.Count == 0) return BadRequest("Chưa chọn tệp XML hoặc ZIP.");
            var streams = files.Select(x => (x.FileName, x.OpenReadStream())).ToList();
            try
            {
                var (inserted, updated, parsed) = await _suite.ImportAsync(taxCode, streams);
                return Ok(new { inserted, updated, parsed });
            }
            finally
            {
                foreach (var (_, stream) in streams) await stream.DisposeAsync();
            }
        });

    [HttpGet("gdt/captcha")]
    public Task<IActionResult> Captcha() => Run(async () =>
    {
        var (success, key, svg, message) = await _suite.CaptchaAsync();
        return Ok(new { success, key, svg, message });
    });

    [HttpPost("gdt/captcha/recognize")]
    public async Task<IActionResult> RecognizeCaptcha([FromBody] GdtCaptchaOcrRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.ImageBase64) || request.ImageBase64.Length > 120_000)
            return BadRequest(new { message = "Ảnh CAPTCHA không hợp lệ hoặc quá lớn." });
        try
        {
            byte[] image = Convert.FromBase64String(request.ImageBase64);
            if (image.Length < 8 || image.Length > 90_000 ||
                !image.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
                return BadRequest(new { message = "Chỉ nhận ảnh CAPTCHA PNG." });
            string answer = await _captchaOcr.RecognizeAsync(image, cancellationToken);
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

    [HttpPost("gdt/login")]
    public Task<IActionResult> Login([FromBody] FdiLoginRequest request) => Run(async () =>
    {
        var mst = string.IsNullOrWhiteSpace(request.TaxCode) ? request.Username.Trim() : request.TaxCode.Trim();
        if (!WorkspaceGate.InvoiceAccess(Scope, mst, sync: true))
            return StatusCode(403);
        var (success, token, message) = await _suite.LoginAsync(request);
        return Ok(new { success, token, message });
    });

    [HttpPost("companies/{taxCode}/gdt/sync")]
    public Task<IActionResult> Sync(string taxCode, [FromBody] FdiSyncRequest request) => Run(async () =>
    {
        var (fetched, inserted, updated, warnings) = await _suite.SyncAsync(taxCode, request);
        return Ok(new { fetched, inserted, updated, warnings });
    });

    [HttpPost("companies/{taxCode}/gdt/jobs")]
    public Task<IActionResult> StartSyncJob(string taxCode, [FromBody] FdiSyncRequest request) =>
        Run(() => Task.FromResult<IActionResult>(Accepted(_jobs.Enqueue(taxCode, request))));

    [HttpGet("companies/{taxCode}/gdt/jobs/latest")]
    public Task<IActionResult> LatestSyncJob(string taxCode) =>
        Run(() => Task.FromResult<IActionResult>(Ok(_jobs.Latest(taxCode))));

    [HttpGet("companies/{taxCode}/gdt/jobs/{id:guid}")]
    public Task<IActionResult> SyncJob(string taxCode, Guid id) =>
        Run(() => Task.FromResult<IActionResult>(_jobs.Get(taxCode, id) is { } job ? Ok(job) : NotFound()));

    [HttpPost("companies/{taxCode}/gdt/jobs/{id:guid}/cancel")]
    public Task<IActionResult> CancelSyncJob(string taxCode, Guid id) =>
        Run(() => Task.FromResult<IActionResult>(_jobs.Get(taxCode, id) != null && _jobs.Cancel(id)
            ? Ok(new { cancelled = true }) : NotFound()));

    [HttpPost("gdt/batch-jobs")]
    public Task<IActionResult> StartBatchSyncJob([FromBody] FdiBatchSyncRequest request) =>
        Run(async () =>
        {
            if (request.TaxCodes is not { Count: > 0 } || request.Template == null)
                return BadRequest(new { message = "Thiếu danh sách MST hoặc cấu hình đồng bộ." });
            if (!request.TaxCodes.All(code => WorkspaceGate.InvoiceAccess(Scope, code, sync: true)))
                return StatusCode(StatusCodes.Status403Forbidden);
            return Accepted(await _jobs.EnqueueBatchAsync(request));
        });

    private FdiBatchSyncStatus? AuthorizedBatch(Guid id, bool sync)
    {
        var batch = _jobs.GetBatch(id);
        return batch?.Items is { Count: > 0 } &&
               batch.Items.All(item => WorkspaceGate.InvoiceAccess(Scope, item.TaxCode, sync)) ? batch : null;
    }

    [HttpGet("gdt/batch-jobs/{id:guid}")]
    public Task<IActionResult> BatchSyncJob(Guid id) =>
        Run(() => Task.FromResult<IActionResult>(AuthorizedBatch(id, sync: false) is { } batch ? Ok(batch) : NotFound()));

    [HttpPost("gdt/batch-jobs/{id:guid}/cancel")]
    public Task<IActionResult> CancelBatchSyncJob(Guid id) =>
        Run(() => Task.FromResult<IActionResult>(AuthorizedBatch(id, sync: true) != null && _jobs.CancelBatch(id)
            ? Ok(new { cancelled = true }) : NotFound()));

    [HttpGet("companies/{taxCode}/suppliers")]
    public Task<IActionResult> Suppliers(string taxCode, [FromQuery] string? search) =>
        Run(async () => Ok(await _suite.SuppliersAsync(taxCode, search)));

    [HttpPost("companies/{taxCode}/suppliers/extract")]
    public Task<IActionResult> ExtractSuppliers(string taxCode) =>
        Run(async () => Ok(new { count = await _suite.ExtractSuppliersAsync(taxCode) }));

    [HttpPost("companies/{taxCode}/suppliers/verify")]
    public Task<IActionResult> VerifySuppliers(string taxCode, [FromQuery] bool onlyMissing = false) => Run(async () =>
    {
        var (checkedCount, riskyCount) = await _suite.VerifySuppliersAsync(taxCode, onlyMissing);
        return Ok(new { checkedCount, riskyCount });
    });

    [HttpPost("companies/{taxCode}/suppliers/sync-by-date")]
    public Task<IActionResult> SyncSuppliersByDate(
        string taxCode,
        [FromQuery] DateTime from,
        [FromQuery] DateTime to,
        [FromQuery] bool onlyMissing = false) => Run(async () =>
    {
        var (extracted, checkedCount, riskyCount) = await _suite.SyncSuppliersByDateAsync(taxCode, from, to, onlyMissing);
        return Ok(new { extracted, checkedCount, riskyCount });
    });

    [HttpGet("companies/{taxCode}/suppliers.xlsx")]
    public Task<IActionResult> ExportSuppliers(string taxCode) => Run(async () =>
    {
        var list = await _suite.SuppliersAsync(taxCode);
        var bytes = new ExcelAndRenderService().BuildSuppliersWorkbookBytes(list);
        return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"Nha_Cung_Cap_{taxCode}.xlsx");
    });

    [HttpGet("companies/{taxCode}/history")]
    public Task<IActionResult> History(string taxCode) =>
        Run(async () => Ok(await _suite.HistoryAsync(taxCode)));

    [HttpGet("companies/{taxCode}/parity")]
    public Task<IActionResult> Parity(string taxCode) =>
        Run(async () => Ok(await _suite.CompareWithReferenceAsync(taxCode)));

    [HttpGet("companies/{taxCode}/invoices/{id}/html")]
    public Task<IActionResult> Html(string taxCode, string id, [FromQuery] bool standard = true) =>
        Run(async () =>
        {
            var invoice = await _suite.InvoiceAsync(taxCode, id);
            if (invoice == null) return NotFound();
            return Content(new ExcelAndRenderService().RenderInvoiceHtml(invoice, standard), "text/html; charset=utf-8");
        });

    [HttpGet("companies/{taxCode}/invoices/{id}/xml")]
    public Task<IActionResult> Xml(string taxCode, string id) => Run(async () =>
    {
        var invoice = await _suite.InvoiceAsync(taxCode, id);
        var path = invoice?.FileName == null || invoice.FolderUrl == null
            ? null : Path.Combine(invoice.FolderUrl, invoice.FileName);
        return path != null && System.IO.File.Exists(path)
            ? PhysicalFile(path, "application/xml", $"HoaDon_{invoice!.Shdon}.xml") : NotFound();
    });

    [HttpGet("companies/{taxCode}/invoices/{id}/pdf")]
    public Task<IActionResult> Pdf(string taxCode, string id, [FromQuery] bool standard = true) =>
        Run(async () =>
        {
            var invoice = await _suite.InvoiceAsync(taxCode, id);
            if (invoice == null) return NotFound();
            var temp = Path.Combine(Path.GetTempPath(), "fdi-preview-" + Guid.NewGuid().ToString("N") + ".pdf");
            try
            {
                var path = await new ExcelAndRenderService().GeneratePdfInvoiceAsync(invoice, temp, standard);
                return path == null ? Problem("Không tạo được PDF trên Server.")
                    : File(await System.IO.File.ReadAllBytesAsync(path), "application/pdf", $"HoaDon_{invoice.Shdon}.pdf");
            }
            finally { if (System.IO.File.Exists(temp)) System.IO.File.Delete(temp); }
        });

    [HttpGet("companies/{taxCode}/invoices/{id}/original-pdf")]
    public Task<IActionResult> OriginalPdf(
        string taxCode,
        string id,
        [FromQuery] bool force = false,
        CancellationToken ct = default) => Run(async () =>
    {
        if (!WorkspaceGate.InvoiceAccess(Scope, taxCode, sync: false))
            return StatusCode(403);
        try
        {
            var (bytes, fileName, provider, fromCache) =
                await _suite.GetOrDownloadOriginalPdfAsync(taxCode, id, force, ct);
            Response.Headers["X-THL-Original-Provider"] = provider ?? "";
            Response.Headers["X-THL-Original-Cache"] = fromCache ? "HIT" : "LIVE";
            return File(bytes, "application/pdf", fileName);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    });

    [HttpGet("companies/{taxCode}/invoices/{id}/original-pdf/lookup")]
    public Task<IActionResult> OriginalPdfLookup(string taxCode, string id) => Run(async () =>
    {
        if (!WorkspaceGate.InvoiceAccess(Scope, taxCode, sync: false))
            return StatusCode(403);
        var invoice = await _suite.InvoiceAsync(taxCode, id);
        if (invoice == null) return NotFound();
        var setting = await _suite.OriginalInvoiceSettingForSellerAsync(taxCode, invoice.Nbmst);
        return Ok(OriginalInvoiceMetadataExtractor.Lookup(invoice, setting?.LookupUrl));
    });

    [HttpPost("companies/{taxCode}/invoices/{id}/original-pdf/captcha")]
    public Task<IActionResult> OriginalPdfCaptcha(string taxCode, string id,
        [FromServices] OriginalInvoiceChallengeService portal, CancellationToken ct) => Run(async () =>
    {
        if (!WorkspaceGate.InvoiceAccess(Scope, taxCode, sync: true) || HttpContext.Items["actor"] is not string actor)
            return StatusCode(403);
        var invoice = await _suite.InvoiceAsync(taxCode, id);
        if (invoice == null) return NotFound();
        var setting = await _suite.OriginalInvoiceSettingForSellerAsync(taxCode, invoice.Nbmst);
        return Ok(await portal.StartAsync(new(Scope.OrgId, actor, taxCode, id), invoice, ct, setting?.LookupUrl));
    });

    [HttpPost("companies/{taxCode}/invoices/{id}/original-pdf/download")]
    [RequestSizeLimit(4096)]
    public Task<IActionResult> DownloadVerifiedOriginalPdf(string taxCode, string id, [FromBody] OriginalSubmission request,
        [FromServices] OriginalInvoiceChallengeService portal, CancellationToken ct) => Run(async () =>
    {
        if (!WorkspaceGate.InvoiceAccess(Scope, taxCode, sync: true) || HttpContext.Items["actor"] is not string actor)
            return StatusCode(403);
        var invoice = await _suite.InvoiceAsync(taxCode, id);
        if (invoice == null) return NotFound();
        var setting = await _suite.OriginalInvoiceSettingForSellerAsync(taxCode, invoice.Nbmst);
        var result = await portal.DownloadAsync(new(Scope.OrgId, actor, taxCode, id), invoice, request, ct, setting?.LookupUrl);
        var saved = await _suite.SaveDownloadedOriginalAsync(taxCode, invoice, result, ct);
        return File(saved.Bytes, "application/pdf", saved.FileName);
    });

    [HttpGet("companies/{taxCode}/original-pdf/settings")]
    public Task<IActionResult> GetOriginalPdfSettings(string taxCode) => Run(async () =>
    {
        if (!WorkspaceGate.InvoiceAccess(Scope, taxCode, sync: false))
            return StatusCode(403);
        return Ok(await _suite.OriginalInvoiceSettingsAsync(taxCode));
    });

    [HttpPut("companies/{taxCode}/original-pdf/settings")]
    public Task<IActionResult> SaveOriginalPdfSetting(string taxCode, [FromBody] FdiOriginalPdfSettingRequest request) => Run(async () =>
    {
        if (!WorkspaceGate.InvoiceAccess(Scope, taxCode, sync: true))
            return StatusCode(403);
        return Ok(await _suite.SaveOriginalInvoiceSettingAsync(
            taxCode, request.SellerTaxCode, request.Provider, request.LookupUrl));
    });

    [HttpPost("companies/{taxCode}/invoices/{id}/original-pdf/upload")]
    [RequestSizeLimit(25_000_000)]
    public Task<IActionResult> UploadOriginalPdf(
        string taxCode,
        string id,
        IFormFile? file,
        CancellationToken ct = default) => Run(async () =>
    {
        if (!WorkspaceGate.InvoiceAccess(Scope, taxCode, sync: true))
            return StatusCode(403);
        if (file == null || file.Length == 0)
            return BadRequest(new { message = "Chưa chọn tệp PDF hóa đơn gốc." });

        await using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ct);
        try
        {
            var updated = await _suite.UploadManualOriginalPdfAsync(taxCode, id, ms.ToArray(), ct);
            return Ok(new
            {
                id = updated.Id,
                originalPdfStatus = updated.OriginalPdfStatus,
                originalPdfDriveFileId = updated.OriginalPdfDriveFileId,
                originalPdfFileName = updated.OriginalPdfFileName,
                originalPdfSize = updated.OriginalPdfSize
            });
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    });

    [HttpPost("companies/{taxCode}/invoices/original-pdf/bulk")]
    public Task<IActionResult> BulkDownloadOriginalPdf(
        string taxCode,
        [FromBody] FdiOriginalPdfBulkRequest request,
        CancellationToken ct = default) => Run(async () =>
    {
        if (!WorkspaceGate.InvoiceAccess(Scope, taxCode, sync: true))
            return StatusCode(403);
        if (request.InvoiceIds is not { Count: > 0 })
            return BadRequest(new { message = "Chưa chọn hóa đơn để tải bản gốc." });
        var summary = await _suite.DownloadOriginalPdfsBatchAsync(
            taxCode, request.InvoiceIds, request.ForceRedownload, ct);
        return Ok(summary);
    });

    [HttpGet("overview")]
    public Task<IActionResult> Overview([FromQuery] int year = 0) =>
        Run(async () => Ok(await _suite.GetOverviewRowsAsync(year > 0 ? year : DateTime.Today.Year,
            WorkspaceGate.CombinedCompanies(Scope, sync: false))));

    [HttpGet("companies/{taxCode}/overview-12m")]
    public Task<IActionResult> CompanyMonthlyOverview(string taxCode, [FromQuery] int year = 0) =>
        Run(async () => Ok(await _suite.GetCompanyMonthlyOverviewAsync(taxCode, year > 0 ? year : DateTime.Today.Year)));

    [HttpGet("companies/{taxCode}/export")]
    public Task<IActionResult> Export(string taxCode, [FromQuery] FdiExportRequest request,
        CancellationToken cancellationToken, [FromQuery] bool includeReport = false) => Run(async () =>
    {
        var (directory, zipPath, result) = await _suite.ExportAsync(taxCode, request, cancellationToken);
        Response.OnCompleted(() =>
        {
            if (System.IO.Directory.Exists(directory)) System.IO.Directory.Delete(directory, true);
            return Task.CompletedTask;
        });
        Response.Headers.CacheControl = "no-store";
        Response.Headers["X-THL-Export-Warnings"] = result.Warnings.Count.ToString();
        if (includeReport) return new InvoiceExportReportResult(zipPath, result);
        return PhysicalFile(zipPath, "application/zip", Path.GetFileName(zipPath));
    });

    private async Task<IActionResult> Run(Func<Task<IActionResult>> action)
    {
        try { return await action(); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return UnprocessableEntity(new { message = ex.Message }); }
    }
}

public sealed class FdiCompanyRequest
{
    public string CompanyName { get; set; } = "";
    public string? CompanyType { get; set; }
    public string? GdtUsername { get; set; }
    public string? GdtPassword { get; set; }
    public string? TdtUsername { get; set; }
    public string? TdtPassword { get; set; }
}
public sealed class GdtCaptchaOcrRequest { public string ImageBase64 { get; set; } = ""; }
public sealed class FdiCompanyCredentialsRequest
{
    public string? TaxCode { get; set; }
    public string? CompanyName { get; set; }
    public string? CompanyType { get; set; }
    public string? GdtUsername { get; set; }
    public string? GdtPassword { get; set; }
    public string? TdtUsername { get; set; }
    public string? TdtPassword { get; set; }
}
public sealed class FdiFlagsRequest
{
    public bool? IsRejectedForDeclaration { get; set; }
    public bool? IsNotDeductible { get; set; }
    public bool? IsNotForDeclaration { get; set; }
}
public sealed class FdiOriginalPdfBulkRequest
{
    public List<string> InvoiceIds { get; set; } = new();
    public bool ForceRedownload { get; set; }
}
public sealed class FdiOriginalPdfSettingRequest
{
    public string SellerTaxCode { get; set; } = "";
    public string? Provider { get; set; }
    public string LookupUrl { get; set; } = "";
}
