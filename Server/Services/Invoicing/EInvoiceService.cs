using AmisAssistant.Server.BuildingBlocks.Excel;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using AmisAssistant.Server.Models;
using AmisAssistant.Server.Repositories.Invoicing;
using AmisAssistant.Server.Repositories.MasterData;
using AmisAssistant.Server.Services.SystemDomain;
using ClosedXML.Excel;

namespace AmisAssistant.Server.Services.Invoicing
{
    public class EInvoiceService : IEInvoiceService
    {
        private readonly IEInvoiceRepository _repo;
        private readonly ICompanyRepository _companyRepo;
        private readonly ISystemFileService _fileService;
        private readonly XmlInvoiceParser _xmlParser;
        private readonly GdtPortalClientService _gdtClient;

        public EInvoiceService(
            IEInvoiceRepository repo,
            ICompanyRepository companyRepo,
            ISystemFileService fileService,
            XmlInvoiceParser xmlParser,
            GdtPortalClientService gdtClient)
        {
            _repo = repo;
            _companyRepo = companyRepo;
            _fileService = fileService;
            _xmlParser = xmlParser;
            _gdtClient = gdtClient;
        }

        private async Task<(string TaxCode, string StorageFolder)> GetCompanyContextAsync(int companyId)
        {
            var comp = await _companyRepo.GetByIdAsync(companyId);
            string taxCode = comp?.TaxCode ?? "";
            string baseDir = _fileService.GetCompanyBaseDir(comp);
            string storageDir = Path.Combine(baseDir, "hoa-don-dien-tu", string.IsNullOrWhiteSpace(taxCode) ? $"comp_{companyId}" : taxCode);
            return (taxCode, storageDir);
        }

        public Task<List<EInvoiceRecordDto>> QueryInvoicesAsync(
            int companyId,
            string? type = null,
            DateTime? fromDate = null,
            DateTime? toDate = null,
            string? search = null,
            string? mappingStatus = null,
            int? month = null,
            int? year = null)
        {
            return _repo.QueryInvoicesAsync(companyId, type, fromDate, toDate, search, mappingStatus, month, year);
        }

        public Task<EInvoiceRecordDto?> GetInvoiceDetailAsync(int invoiceId)
        {
            return _repo.GetInvoiceWithItemsAsync(invoiceId);
        }

        public async Task<EInvoiceImportResult> ImportXmlFilesAsync(
            int companyId,
            IEnumerable<(string FileName, Stream Content)> files,
            string? forcedInvoiceType = null)
        {
            var (taxCode, storageFolder) = await GetCompanyContextAsync(companyId);
            var parsedList = new List<EInvoiceRecordDto>();
            var errors = new List<string>();
            int totalFiles = 0;

            foreach (var (fileName, stream) in files)
            {
                totalFiles++;
                try
                {
                    var items = _xmlParser.ParseFromStream(stream, fileName, taxCode, storageFolder, forcedInvoiceType);
                    if (items.Count == 0)
                        errors.Add($"{fileName}: Không đọc được thẻ hóa đơn NĐ123 hợp lệ.");
                    else
                        parsedList.AddRange(items);
                }
                catch (Exception ex)
                {
                    errors.Add($"{fileName}: {ex.Message}");
                }
            }

            var (inserted, updated, missing) = await _repo.UpsertInvoicesAsync(companyId, parsedList);

            await _repo.AddSyncLogAsync(new EInvoiceSyncLogDto
            {
                CompanyId = companyId,
                SourceType = "XML_IMPORT",
                InvoiceType = forcedInvoiceType ?? "ALL",
                TotalFetched = parsedList.Count,
                InsertedCount = inserted,
                UpdatedCount = updated,
                MissingCodeCount = missing,
                Status = errors.Count > 0 && parsedList.Count == 0 ? "ERROR" : "COMPLETED",
                Message = $"Đọc {totalFiles} tệp -> {parsedList.Count} hóa đơn (Thêm {inserted}, Cập nhật {updated}, Thiếu mã: {missing})."
            });

            return new EInvoiceImportResult
            {
                Success = parsedList.Count > 0 || errors.Count == 0,
                TotalFiles = totalFiles,
                TotalParsed = parsedList.Count,
                InsertedCount = inserted,
                UpdatedCount = updated,
                MissingCodeCount = missing,
                Errors = errors,
                Message = $"Đã nhập {parsedList.Count} hóa đơn ({inserted} mới, {updated} cập nhật). {(missing > 0 ? $"Cảnh báo: {missing} dòng hàng chưa có mã MISA!" : "Tất cả dòng hàng đã khớp mã.")}"
            };
        }

        public Task<GdtCaptchaResult> GetGdtCaptchaAsync()
        {
            return _gdtClient.GetCaptchaAsync();
        }

        public Task<GdtLoginResult> LoginGdtAsync(GdtLoginRequest request)
        {
            return _gdtClient.AuthenticateAsync(request);
        }

        public async Task<EInvoiceImportResult> SyncFromGdtAsync(int companyId, GdtSyncRequest request)
        {
            var (taxCode, storageFolder) = await GetCompanyContextAsync(companyId);

            try
            {
                var fetched = await _gdtClient.FetchInvoicesAsync(
                    request.Token,
                    taxCode,
                    request.DateFrom,
                    request.DateTo,
                    request.InvoiceType,
                    request.IncludeLineDetails,
                    request.DownloadXml,
                    storageFolder,
                    request.RequireComplete);

                var (inserted, updated, missing) = await _repo.UpsertInvoicesAsync(companyId, fetched);

                await _repo.AddSyncLogAsync(new EInvoiceSyncLogDto
                {
                    CompanyId = companyId,
                    SourceType = "GDT_PORTAL",
                    InvoiceType = request.InvoiceType,
                    DateFrom = request.DateFrom,
                    DateTo = request.DateTo,
                    TotalFetched = fetched.Count,
                    InsertedCount = inserted,
                    UpdatedCount = updated,
                    MissingCodeCount = missing,
                    Status = "COMPLETED",
                    Message = $"Đồng bộ từ cổng TCT thành công {fetched.Count} hóa đơn (Thêm {inserted}, Cập nhật {updated}, Thiếu mã: {missing})."
                });

                return new EInvoiceImportResult
                {
                    Success = true,
                    TotalFetched = fetched.Count,
                    TotalParsed = fetched.Count,
                    InsertedCount = inserted,
                    UpdatedCount = updated,
                    MissingCodeCount = missing,
                    Message = $"Đồng bộ thành công {fetched.Count} hóa đơn từ Tổng cục Thuế ({inserted} mới, {updated} cập nhật)."
                };
            }
            catch (Exception ex)
            {
                await _repo.AddSyncLogAsync(new EInvoiceSyncLogDto
                {
                    CompanyId = companyId,
                    SourceType = "GDT_PORTAL",
                    InvoiceType = request.InvoiceType,
                    DateFrom = request.DateFrom,
                    DateTo = request.DateTo,
                    Status = "ERROR",
                    Message = ex.Message
                });

                return new EInvoiceImportResult
                {
                    Success = false,
                    Errors = new List<string> { ex.Message },
                    Message = ex.Message
                };
            }
        }

        public Task<bool> SaveItemMappingAsync(int invoiceId, int itemId, SaveItemMappingRequest request)
        {
            return _repo.UpdateItemMappingAsync(invoiceId, itemId, request);
        }

        public Task<bool> UpdateInvoiceFlagsAsync(int invoiceId, UpdateInvoiceFlagsRequest request)
        {
            return _repo.UpdateFlagsAsync(invoiceId, request);
        }

        public Task<List<ItemMappingRuleDto>> GetMappingRulesAsync(int companyId)
        {
            return _repo.GetMappingRulesAsync(companyId);
        }

        public Task<bool> DeleteMappingRuleAsync(int ruleId)
        {
            return _repo.DeleteMappingRuleAsync(ruleId);
        }

        public Task<List<MisaMissingItemWarning>> GetMissingMappingWarningsAsync(int companyId, string? type = null, int? month = null, int? year = null)
        {
            return _repo.GetMissingMappingWarningsAsync(companyId, type, month, year);
        }

        public async Task<(int CheckedCount, int RiskyCount)> CheckSuppliersRiskAsync(int companyId)
        {
            var purchaseInvoices = await _repo.QueryInvoicesAsync(companyId, "IN");
            var distinctTaxCodes = purchaseInvoices
                .Select(i => (i.TaxCode ?? "").Trim())
                .Where(m => m.Length >= 10)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            int checkedCount = 0;
            int riskyCount = 0;

            foreach (var mst in distinctTaxCodes)
            {
                var cached = await _repo.GetPartnerTaxCacheAsync(mst);
                if (cached == null || cached.LastCheckedAt < DateTime.UtcNow.AddDays(-3))
                {
                    cached = await _gdtClient.LookupTaxpayerPublicAsync(mst);
                    await _repo.UpsertPartnerTaxCacheAsync(cached);
                }

                await _repo.UpdateInvoiceSellerStatusAsync(companyId, mst, cached.TaxStatus ?? "Đang hoạt động", cached.IsRisky);
                checkedCount++;
                if (cached.IsRisky) riskyCount++;
            }

            return (checkedCount, riskyCount);
        }

        public Task<List<EInvoiceSyncLogDto>> GetSyncLogsAsync(int companyId)
        {
            return _repo.GetSyncLogsAsync(companyId);
        }

        public Task<List<EInvoiceFlatLineDto>> QueryFlatLinesAsync(
            int companyId,
            string? type = null,
            DateTime? fromDate = null,
            DateTime? toDate = null,
            string? search = null,
            string? mappingStatus = null)
        {
            return _repo.QueryFlatLinesAsync(companyId, type, fromDate, toDate, search, mappingStatus);
        }

        public Task<List<SupplierStatusDto>> GetSuppliersSummaryAsync(int companyId, string? search = null)
        {
            return _repo.GetSuppliersSummaryAsync(companyId, search);
        }

        public Task<bool> DeleteInvoiceAsync(int invoiceId)
        {
            return _repo.DeleteInvoiceAsync(invoiceId);
        }

        public async Task<string?> RenderInvoiceHtmlAsync(int invoiceId)
        {
            var inv = await _repo.GetInvoiceWithItemsAsync(invoiceId);
            if (inv == null) return null;

            string e(string? s) => WebUtility.HtmlEncode(s ?? "");
            var sb = new StringBuilder();
            sb.Append($@"<!DOCTYPE html>
<html lang=""vi"">
<head>
<meta charset=""utf-8"">
<title>Hóa đơn {e(inv.InvoiceSymbol)} - {e(inv.InvoiceNo)}</title>
<style>
  body {{ font-family: 'Times New Roman', serif; margin: 24px auto; max-width: 820px; color: #111827; font-size: 13px; }}
  .box {{ border: 2px solid #1e3a8a; padding: 20px 24px; }}
  .header {{ display: flex; justify-content: space-between; border-bottom: 1.5px solid #1e3a8a; padding-bottom: 10px; margin-bottom: 12px; }}
  .title {{ text-align: center; font-size: 18px; font-weight: bold; color: #1e3a8a; text-transform: uppercase; margin: 8px 0 4px; }}
  .sub {{ text-align: center; font-style: italic; margin-bottom: 12px; }}
  .meta-right {{ text-align: right; font-size: 12px; line-height: 1.5; }}
  .info {{ line-height: 1.6; margin-bottom: 12px; border-bottom: 1px dashed #94a3b8; padding-bottom: 10px; }}
  table {{ width: 100%; border-collapse: collapse; margin-top: 8px; }}
  th, td {{ border: 1px solid #475569; padding: 6px 8px; }}
  th {{ background: #eff6ff; text-align: center; font-weight: bold; }}
  .r {{ text-align: right; }}
  .c {{ text-align: center; }}
  .totals {{ margin-top: 10px; width: 100%; }}
  .totals td {{ border: none; padding: 3px 6px; }}
  .sign {{ display: flex; justify-content: space-between; margin-top: 28px; text-align: center; }}
  @media print {{ .no-print {{ display: none; }} body {{ margin: 0; }} }}
</style>
</head>
<body>
<div class=""no-print"" style=""text-align:right;margin-bottom:10px;"">
  <button onclick=""window.print()"" style=""padding:8px 16px;background:#2563eb;color:#fff;border:none;border-radius:6px;cursor:pointer;font-weight:bold;"">In / Lưu thành PDF</button>
</div>
<div class=""box"">
  <div class=""header"">
    <div>
      <strong style=""font-size:15px;"">{e(inv.InvoiceType == "IN" ? inv.PartnerName : "Đơn vị bán")}</strong><br>
      Mã số thuế: <strong>{e(inv.InvoiceType == "IN" ? inv.TaxCode : "")}</strong><br>
      Địa chỉ: {e(inv.SellerAddress)}
    </div>
    <div class=""meta-right"">
      Mẫu số: <strong>{e(inv.TemplateCode)}</strong><br>
      Ký hiệu: <strong>{e(inv.InvoiceSymbol)}</strong><br>
      Số: <strong style=""color:#b91c1c;font-size:15px;"">{e(inv.InvoiceNo)}</strong>
    </div>
  </div>
  <div class=""title"">HÓA ĐƠN GIÁ TRỊ GIA TĂNG</div>
  <div class=""sub"">Ngày {inv.InvoiceDate:dd} tháng {inv.InvoiceDate:MM} năm {inv.InvoiceDate:yyyy} — Mã CQT: {e(inv.TaxAuthorityCode)}</div>
  <div class=""info"">
    <div>Họ tên người mua / Tên đơn vị: <strong>{e(inv.BuyerName ?? (inv.InvoiceType == "OUT" ? inv.PartnerName : ""))}</strong></div>
    <div>Mã số thuế: <strong>{e(inv.BuyerTaxCode ?? (inv.InvoiceType == "OUT" ? inv.TaxCode : ""))}</strong></div>
    <div>Địa chỉ: {e(inv.BuyerAddress)}</div>
    <div>Hình thức thanh toán: {e(inv.PaymentMethod)} &nbsp;|&nbsp; Trạng thái: <strong>{e(inv.Status)}</strong></div>
  </div>
  <table>
    <thead>
      <tr>
        <th style=""width:36px;"">STT</th>
        <th>Tên hàng hóa, dịch vụ</th>
        <th style=""width:60px;"">ĐVT</th>
        <th style=""width:65px;"">SL</th>
        <th style=""width:95px;"">Đơn giá</th>
        <th style=""width:105px;"">Thành tiền</th>
        <th style=""width:55px;"">TS</th>
        <th style=""width:95px;"">Tiền thuế</th>
      </tr>
    </thead>
    <tbody>");

            foreach (var it in inv.Items)
            {
                sb.Append($@"
      <tr>
        <td class=""c"">{it.LineNo}</td>
        <td>{e(it.ItemName)}</td>
        <td class=""c"">{e(it.Unit)}</td>
        <td class=""r"">{it.Quantity:N2}</td>
        <td class=""r"">{it.UnitPrice:N0}</td>
        <td class=""r"">{it.PreTaxAmount:N0}</td>
        <td class=""c"">{e(it.TaxRateLabel)}</td>
        <td class=""r"">{it.TaxAmount:N0}</td>
      </tr>");
            }

            sb.Append($@"
    </tbody>
  </table>
  <table class=""totals"">
    <tr><td class=""r"">Cộng tiền hàng chưa thuế:</td><td class=""r"" style=""width:150px;""><strong>{inv.PreTaxAmount:N0} {e(inv.CurrencyCode)}</strong></td></tr>
    <tr><td class=""r"">Tiền thuế GTGT:</td><td class=""r""><strong>{inv.TaxAmount:N0} {e(inv.CurrencyCode)}</strong></td></tr>
    <tr><td class=""r"" style=""font-size:15px;"">Tổng cộng tiền thanh toán:</td><td class=""r"" style=""font-size:15px;color:#b91c1c;""><strong>{inv.TotalAmount:N0} {e(inv.CurrencyCode)}</strong></td></tr>
  </table>
  <div class=""sign"">
    <div><strong>Người mua hàng</strong><br><i>(Ký, ghi rõ họ tên)</i></div>
    <div><strong>Người bán hàng</strong><br><i>(Ký số ngày {inv.SignedDate?.ToString("dd/MM/yyyy") ?? inv.InvoiceDate.ToString("dd/MM/yyyy")})</i></div>
  </div>
</div>
</body>
</html>");
            return sb.ToString();
        }

        public async Task<(byte[]? FileBytes, string FileName, List<MisaMissingItemWarning> MissingWarnings)> ExportMisaExcelAsync(
            int companyId,
            string mode,
            string? invoiceType,
            int? month,
            int? year,
            bool strict = true)
        {
            string normalizedMode = (mode ?? "BAN_HANG").Trim().ToUpperInvariant();
            string targetInvType = normalizedMode == "BAN_HANG" ? "OUT" : "IN";
            if (!string.IsNullOrWhiteSpace(invoiceType) && !invoiceType.Equals("ALL", StringComparison.OrdinalIgnoreCase))
            {
                targetInvType = invoiceType.Equals("OUT", StringComparison.OrdinalIgnoreCase) || invoiceType.Equals("SOLD", StringComparison.OrdinalIgnoreCase)
                    ? "OUT"
                    : "IN";
            }

            // Kiểm tra nghiêm ngặt: nếu còn dòng hàng thiếu mã MISA thì CHẶN và trả danh sách cảnh báo chi tiết!
            var missing = await _repo.GetMissingMappingWarningsAsync(companyId, targetInvType, month, year);
            if (strict && missing.Count > 0)
            {
                return (null, "", missing);
            }

            var headers = await _repo.QueryInvoicesAsync(
                companyId,
                targetInvType,
                null,
                null,
                null,
                null,
                month,
                year,
                includeNotForDeclaration: false);

            var validHeaders = headers.Where(h => !h.IsRejectedForDeclaration).ToList();

            using var wb = new XLWorkbook();
            string sheetName = normalizedMode switch
            {
                "BAN_HANG" => "Chứng từ bán hàng",
                "MUA_DICH_VU" => "Chứng từ mua dịch vụ",
                "MUA_QUA_KHO" => "Chứng từ mua hàng nhập kho",
                _ => "Chứng từ mua hàng không qua kho"
            };
            var ws = wb.Worksheets.Add(sheetName);

            string[] cols = normalizedMode == "BAN_HANG"
                ? new[] { "Ngày hạch toán (*)", "Ngày chứng từ (*)", "Số chứng từ (*)", "Mẫu số HĐ", "Ký hiệu HĐ", "Số hóa đơn", "Ngày hóa đơn", "Mã khách hàng", "Tên khách hàng", "Mã hàng (*)", "Tên hàng", "TK Nợ (*)", "TK Có (*)", "ĐVT", "Số lượng", "Đơn giá", "Thành tiền", "Thuế suất GTGT", "Tiền thuế GTGT", "TK thuế GTGT" }
                : new[] { "Ngày hạch toán (*)", "Ngày chứng từ (*)", "Số chứng từ (*)", "Mẫu số HĐ", "Ký hiệu HĐ", "Số hóa đơn", "Ngày hóa đơn", "Mã nhà cung cấp", "Tên nhà cung cấp", "Mã hàng/DV (*)", "Tên hàng/DV", "TK chi phí/TK kho (*)", "TK công nợ/TK tiền (*)", "ĐVT", "Số lượng", "Đơn giá", "Thành tiền", "Thuế suất GTGT", "Tiền thuế GTGT", "TK thuế GTGT" };

            for (int c = 0; c < cols.Length; c++)
            {
                var cell = ws.Cell(1, c + 1);
                cell.Value = cols[c];
                cell.Style.Font.Bold = true;
                cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#1F497D");
                cell.Style.Font.FontColor = XLColor.White;
            }

            int r = 2;
            foreach (var h in validHeaders)
            {
                var detail = await _repo.GetInvoiceWithItemsAsync(h.Id);
                var items = detail?.Items.Where(x => x.LineNature != 4).ToList() ?? new List<EInvoiceItemDto>();

                if (items.Count == 0)
                {
                    items.Add(new EInvoiceItemDto
                    {
                        ItemName = "Hàng hóa / Dịch vụ",
                        Quantity = 1,
                        UnitPrice = h.PreTaxAmount,
                        PreTaxAmount = h.PreTaxAmount,
                        TaxRateLabel = "10%",
                        TaxAmount = h.TaxAmount,
                        MappedMisaItemCode = h.InvoiceType == "OUT" ? "DV_OUT" : "DV_IN",
                        MappedAccountCode = h.InvoiceType == "OUT" ? h.CreditAccount : h.DebitAccount
                    });
                }

                string symbolOnly = h.InvoiceSymbol.StartsWith(h.TemplateCode) && h.InvoiceSymbol.Length > h.TemplateCode.Length
                    ? h.InvoiceSymbol[h.TemplateCode.Length..]
                    : h.InvoiceSymbol;

                foreach (var it in items)
                {
                    string accCode = !string.IsNullOrWhiteSpace(it.MappedAccountCode)
                        ? it.MappedAccountCode
                        : (h.InvoiceType == "OUT" ? h.CreditAccount : h.DebitAccount);
                    string contraAcc = h.InvoiceType == "OUT" ? "131" : "331";
                    string taxAcc = h.InvoiceType == "OUT" ? "33311" : "1331";

                    ws.Cell(r, 1).Value = h.InvoiceDate.ToString("dd/MM/yyyy");
                    ws.Cell(r, 2).Value = h.InvoiceDate.ToString("dd/MM/yyyy");
                    ws.Cell(r, 3).Value = $"{(h.InvoiceType == "OUT" ? "BH" : "MH")}_{h.InvoiceNo}";
                    ws.Cell(r, 4).Value = h.TemplateCode;
                    ws.Cell(r, 5).Value = symbolOnly;
                    ws.Cell(r, 6).Value = h.InvoiceNo;
                    ws.Cell(r, 7).Value = h.InvoiceDate.ToString("dd/MM/yyyy");
                    ws.Cell(r, 8).Value = string.IsNullOrWhiteSpace(h.PartnerCode) ? h.TaxCode : h.PartnerCode;
                    ws.Cell(r, 9).Value = h.PartnerName;
                    ws.Cell(r, 10).Value = it.MappedMisaItemCode ?? "";
                    ws.Cell(r, 11).Value = it.MappedMisaItemName ?? it.ItemName;

                    if (h.InvoiceType == "OUT")
                    {
                        ws.Cell(r, 12).Value = contraAcc;
                        ws.Cell(r, 13).Value = accCode;
                    }
                    else
                    {
                        ws.Cell(r, 12).Value = accCode;
                        ws.Cell(r, 13).Value = contraAcc;
                    }

                    ws.Cell(r, 14).Value = it.Unit;
                    ws.Cell(r, 15).Value = it.Quantity;
                    ws.Cell(r, 16).Value = it.UnitPrice;
                    ws.Cell(r, 17).Value = it.PreTaxAmount;
                    ws.Cell(r, 18).Value = it.TaxRateLabel;
                    ws.Cell(r, 19).Value = it.TaxAmount;
                    ws.Cell(r, 20).Value = taxAcc;
                    r++;
                }
            }

            ExcelFit.Fit(ws, 1);
            using var ms = new MemoryStream();
            wb.SaveAs(ms);

            string fileName = $"MISA_{normalizedMode}_{month ?? 0:D2}_{year ?? 0}.xlsx";
            return (ms.ToArray(), fileName, missing);
        }
    }
}
