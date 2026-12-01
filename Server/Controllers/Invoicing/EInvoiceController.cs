using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using AmisAssistant.Server.Models;
using AmisAssistant.Server.Services.Invoicing;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace AmisAssistant.Server.Controllers.Invoicing
{
    [ApiController]
    [Route("api/accounting")]
    public class EInvoiceController : ControllerBase
    {
        private readonly IEInvoiceService _svc;
        private readonly FdiInvoiceDocumentService _documents;
        private readonly GdtSyncJobService _syncJobs;

        public EInvoiceController(IEInvoiceService svc, FdiInvoiceDocumentService documents, GdtSyncJobService syncJobs)
        {
            _svc = svc;
            _documents = documents;
            _syncJobs = syncJobs;
        }

        [HttpGet("companies/{companyId}/einvoices")]
        public async Task<IActionResult> Query(
            int companyId,
            [FromQuery] string? type = "ALL",
            [FromQuery] DateTime? fromDate = null,
            [FromQuery] DateTime? toDate = null,
            [FromQuery] string? search = null,
            [FromQuery] string? mappingStatus = null,
            [FromQuery] int? month = null,
            [FromQuery] int? year = null)
        {
            var data = await _svc.QueryInvoicesAsync(companyId, type, fromDate, toDate, search, mappingStatus, month, year);
            return Ok(new { success = true, data });
        }

        [HttpGet("einvoices/{invoiceId}")]
        public async Task<IActionResult> GetDetail(int invoiceId)
        {
            var inv = await _svc.GetInvoiceDetailAsync(invoiceId);
            if (inv == null) return NotFound(new { success = false, message = "Không tìm thấy hóa đơn." });
            return Ok(new { success = true, data = inv });
        }

        [HttpGet("einvoices/{invoiceId}/html")]
        public async Task<IActionResult> RenderHtml(int invoiceId, [FromQuery] string template = "legacy")
        {
            if (template == "legacy")
            {
                var legacyHtml = await _svc.RenderInvoiceHtmlAsync(invoiceId);
                return legacyHtml == null ? NotFound("Không tìm thấy hóa đơn.") : Content(legacyHtml, "text/html; charset=utf-8");
            }
            if (template != "fdi" && template != "gdt") return BadRequest("Mẫu bản in không hợp lệ.");
            var result = await _documents.RenderAsync(invoiceId, template != "gdt");
            if (result == null) return NotFound("Không tìm thấy hóa đơn.");
            Response.Headers["Content-Security-Policy"] = "default-src 'none'; style-src 'unsafe-inline'; img-src data:; script-src 'none'";
            return Content(result.Value.Html, "text/html; charset=utf-8");
        }

        [HttpGet("einvoices/{invoiceId}/pdf")]
        public async Task<IActionResult> DownloadPdf(int invoiceId, [FromQuery] string template = "fdi", CancellationToken cancellationToken = default)
        {
            if (template != "fdi" && template != "gdt") return BadRequest("Mẫu bản in không hợp lệ.");
            var result = await _documents.RenderAsync(invoiceId, template != "gdt");
            if (result == null) return NotFound("Không tìm thấy hóa đơn.");
            var pdf = await _documents.GeneratePdfAsync(result.Value.Html, cancellationToken);
            if (pdf == null) return StatusCode(501, new { success = false, message = "Server chưa được cài Chromium/Edge để tạo PDF." });
            return File(pdf, "application/pdf", $"HoaDon_{result.Value.Invoice.Id}.pdf");
        }

        [HttpGet("einvoices/{invoiceId}/xml")]
        public async Task<IActionResult> DownloadXml(int invoiceId)
        {
            var invoice = await _svc.GetInvoiceDetailAsync(invoiceId);
            if (invoice == null) return NotFound("Không tìm thấy hóa đơn.");
            if (string.IsNullOrWhiteSpace(invoice.XmlFilePath) || !System.IO.File.Exists(invoice.XmlFilePath))
                return NotFound("Hóa đơn chưa có tệp XML gốc.");
            return PhysicalFile(invoice.XmlFilePath, "application/xml", $"HoaDon_{invoice.Id}.xml");
        }

        [HttpGet("companies/{companyId}/einvoices/export-fdi")]
        public async Task<IActionResult> ExportFdiExcel(int companyId, [FromQuery] string type = "ALL", [FromQuery] DateTime? fromDate = null,
            [FromQuery] DateTime? toDate = null, [FromQuery] bool details = false)
        {
            var bytes = await _documents.ExportExcelAsync(companyId, type, fromDate, toDate, details);
            return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                $"FDI_{(details ? "ChiTiet" : "TongHop")}_{DateTime.Today:yyyyMMdd}.xlsx");
        }

        [HttpPost("companies/{companyId}/einvoices/import-xml")]
        [RequestSizeLimit(104_857_600)] // 100 MB
        public async Task<IActionResult> ImportXml(
            int companyId,
            [FromForm] List<IFormFile> files,
            [FromQuery] string? invoiceType = null)
        {
            if (files == null || files.Count == 0)
                return BadRequest(new { success = false, message = "Vui lòng chọn ít nhất 1 tệp .xml hoặc .zip." });

            var inputs = new List<(string FileName, Stream Content)>();
            foreach (var f in files)
            {
                inputs.Add((f.FileName, f.OpenReadStream()));
            }

            try
            {
                var result = await _svc.ImportXmlFilesAsync(companyId, inputs, invoiceType);
                return Ok(new { success = result.Success, data = result, message = result.Message });
            }
            finally
            {
                foreach (var (_, s) in inputs) s.Dispose();
            }
        }

        [HttpGet("einvoices/gdt/captcha")]
        public async Task<IActionResult> GetGdtCaptcha()
        {
            var res = await _svc.GetGdtCaptchaAsync();
            return Ok(res);
        }

        [HttpPost("einvoices/gdt/login")]
        public async Task<IActionResult> LoginGdt([FromBody] GdtLoginRequest request)
        {
            var res = await _svc.LoginGdtAsync(request);
            return Ok(res);
        }

        [HttpPost("companies/{companyId}/einvoices/gdt/sync")]
        public async Task<IActionResult> SyncFromGdt(int companyId, [FromBody] GdtSyncRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Token))
                return BadRequest(new { success = false, message = "Thiếu Token đăng nhập cổng Tổng cục Thuế." });

            var res = await _svc.SyncFromGdtAsync(companyId, request);
            return Ok(new { success = res.Success, data = res, message = res.Message });
        }

        [HttpPost("companies/{companyId}/einvoices/gdt/jobs")]
        public async Task<IActionResult> StartGdtSyncJob(int companyId, [FromBody] GdtSyncRequest request)
        {
            try
            {
                var job = await _syncJobs.EnqueueAsync(companyId, request);
                return Accepted(new { success = true, data = job, message = "Đã tạo tác vụ đồng bộ nền." });
            }
            catch (ArgumentException ex) { return BadRequest(new { success = false, message = ex.Message }); }
            catch (InvalidOperationException ex) { return Conflict(new { success = false, message = ex.Message }); }
        }

        [HttpGet("companies/{companyId}/einvoices/gdt/jobs/latest")]
        public async Task<IActionResult> GetLatestGdtSyncJob(int companyId)
        {
            var job = await _syncJobs.GetLatestJobAsync(companyId);
            return job == null ? NotFound() : Ok(new { success = true, data = job });
        }

        [HttpGet("companies/{companyId}/einvoices/gdt/jobs/{jobId:guid}")]
        public async Task<IActionResult> GetGdtSyncJob(int companyId, Guid jobId)
        {
            var job = await _syncJobs.GetJobAsync(companyId, jobId);
            return job == null ? NotFound() : Ok(new { success = true, data = job });
        }

        [HttpPost("einvoices/{invoiceId}/items/{itemId}/mapping")]
        public async Task<IActionResult> SaveItemMapping(int invoiceId, int itemId, [FromBody] SaveItemMappingRequest request)
        {
            bool ok = await _svc.SaveItemMappingAsync(invoiceId, itemId, request);
            if (!ok) return NotFound(new { success = false, message = "Không tìm thấy hóa đơn hoặc dòng hàng." });
            return Ok(new { success = true, message = "Đã lưu mã hàng & tài khoản hạch toán." });
        }

        [HttpPut("einvoices/{invoiceId}/flags")]
        public async Task<IActionResult> UpdateFlags(int invoiceId, [FromBody] UpdateInvoiceFlagsRequest request)
        {
            bool ok = await _svc.UpdateInvoiceFlagsAsync(invoiceId, request);
            if (!ok) return NotFound(new { success = false, message = "Không tìm thấy hóa đơn." });
            return Ok(new { success = true, message = "Đã cập nhật trạng thái hóa đơn." });
        }

        [HttpGet("companies/{companyId}/einvoices/mapping-rules")]
        public async Task<IActionResult> GetMappingRules(int companyId)
        {
            var rules = await _svc.GetMappingRulesAsync(companyId);
            return Ok(new { success = true, data = rules });
        }

        [HttpDelete("einvoices/mapping-rules/{ruleId}")]
        public async Task<IActionResult> DeleteMappingRule(int ruleId)
        {
            bool ok = await _svc.DeleteMappingRuleAsync(ruleId);
            return Ok(new { success = ok });
        }

        [HttpGet("companies/{companyId}/einvoices/missing-mappings")]
        public async Task<IActionResult> GetMissingMappings(
            int companyId,
            [FromQuery] string? type = null,
            [FromQuery] int? month = null,
            [FromQuery] int? year = null)
        {
            var list = await _svc.GetMissingMappingWarningsAsync(companyId, type, month, year);
            return Ok(new { success = true, count = list.Count, data = list });
        }

        [HttpPost("companies/{companyId}/einvoices/check-suppliers")]
        public async Task<IActionResult> CheckSuppliers(int companyId)
        {
            var (checkedCount, riskyCount) = await _svc.CheckSuppliersRiskAsync(companyId);
            return Ok(new
            {
                success = true,
                checkedCount,
                riskyCount,
                message = $"Đã kiểm tra {checkedCount} MST nhà cung cấp (phát hiện {riskyCount} rủi ro)."
            });
        }

        [HttpGet("companies/{companyId}/einvoices/sync-logs")]
        public async Task<IActionResult> GetSyncLogs(int companyId)
        {
            var logs = await _svc.GetSyncLogsAsync(companyId);
            return Ok(new { success = true, data = logs });
        }

        [HttpGet("companies/{companyId}/einvoices/lines")]
        public async Task<IActionResult> QueryFlatLines(
            int companyId,
            [FromQuery] string? type = "ALL",
            [FromQuery] DateTime? fromDate = null,
            [FromQuery] DateTime? toDate = null,
            [FromQuery] string? search = null,
            [FromQuery] string? mappingStatus = null)
        {
            var data = await _svc.QueryFlatLinesAsync(companyId, type, fromDate, toDate, search, mappingStatus);
            return Ok(new { success = true, data });
        }

        [HttpGet("companies/{companyId}/einvoices/suppliers")]
        public async Task<IActionResult> GetSuppliersSummary(int companyId, [FromQuery] string? search = null)
        {
            var data = await _svc.GetSuppliersSummaryAsync(companyId, search);
            return Ok(new { success = true, data });
        }

        [HttpGet("companies/{companyId}/einvoices/export-misa")]
        public async Task<IActionResult> ExportMisaExcel(
            int companyId,
            [FromQuery] string mode = "BAN_HANG",
            [FromQuery] string? type = null,
            [FromQuery] int? month = null,
            [FromQuery] int? year = null,
            [FromQuery] bool strict = true)
        {
            var (bytes, fileName, warnings) = await _svc.ExportMisaExcelAsync(companyId, mode, type, month, year, strict);
            if (bytes == null)
            {
                return UnprocessableEntity(new
                {
                    success = false,
                    code = "MISSING_MISA_CODES",
                    message = $"Phát hiện {warnings.Count} dòng hàng chưa có mã MISA! Vui lòng hoàn thiện mã trước khi xuất (hoặc tắt chế độ kiểm tra nghiêm ngặt).",
                    warnings
                });
            }

            return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
        }

        [HttpDelete("einvoices/{invoiceId}")]
        public async Task<IActionResult> DeleteInvoice(int invoiceId)
        {
            bool ok = await _svc.DeleteInvoiceAsync(invoiceId);
            return Ok(new { success = ok });
        }
    }
}
