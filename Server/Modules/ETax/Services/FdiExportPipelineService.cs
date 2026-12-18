using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services
{
    public class FdiExportPipelineService
    {
        private readonly FdiExcelExportService _excelService = new();
        private readonly FdiOriginalAssetService _assetService = new();
        private readonly FdiPdfBatchService _pdfService = new();

        public async Task<ExportPipelineResult> ExecuteFullExportAsync(
            string companyTaxCode,
            string invoiceType, // ALL, PURCHASE, SOLD
            DateTime dateFrom,
            DateTime dateTo,
            string baseFolder,
            bool includeHtml,
            bool includeXml,
            bool includePdf,
            List<FdiInvoiceDto> purchaseInvoices,
            List<FdiInvoiceDto> soldInvoices,
            IProgress<(string Message, double Percent)>? progress = null,
            CancellationToken ct = default,
            List<FdiInvoiceDto>? relatedPurchaseInvoices = null,
            List<FdiInvoiceDto>? relatedSoldInvoices = null)
        {
            string cleanMst = companyTaxCode.Trim();
            string companyDir = baseFolder.Trim();
            // If baseFolder does not end with companyTaxCode, append it (standard FDI behavior)
            string lastSegment = new DirectoryInfo(companyDir).Name;
            if (!lastSegment.Equals(cleanMst, StringComparison.OrdinalIgnoreCase))
            {
                companyDir = Path.Combine(companyDir, cleanMst);
            }
            Directory.CreateDirectory(companyDir);

            var result = new ExportPipelineResult { CompanyDir = companyDir };

            bool wantPurchase = invoiceType is "ALL" or "PURCHASE";
            bool wantSold = invoiceType is "ALL" or "SOLD";
            if (wantPurchase && relatedPurchaseInvoices is { Count: > 0 })
                FdiExportPreparation.AttachRelatedRefs(purchaseInvoices, relatedPurchaseInvoices);
            if (wantSold && relatedSoldInvoices is { Count: > 0 })
                FdiExportPreparation.AttachRelatedRefs(soldInvoices, relatedSoldInvoices);
            int queriedCount = (wantPurchase ? purchaseInvoices.Count : 0) + (wantSold ? soldInvoices.Count : 0);
            purchaseInvoices = wantPurchase
                ? FdiExportPreparation.Prepare(purchaseInvoices, cleanMst, "PURCHASE", dateFrom, dateTo)
                : new List<FdiInvoiceDto>();
            soldInvoices = wantSold
                ? FdiExportPreparation.Prepare(soldInvoices, cleanMst, "SOLD", dateFrom, dateTo)
                : new List<FdiInvoiceDto>();
            int excludedCount = queriedCount - purchaseInvoices.Count - soldInvoices.Count;
            if (excludedCount > 0)
                result.Warnings.Add($"Bỏ qua {excludedCount} hóa đơn không thuộc MST {cleanMst} hoặc khoảng {dateFrom:dd/MM/yyyy}–{dateTo:dd/MM/yyyy}.");
            foreach (var invoice in purchaseInvoices.Concat(soldInvoices).Where(x => x.Hdhhdvu.Count == 0))
                result.Warnings.Add($"Hóa đơn {invoice.Khhdon} số {invoice.Shdon} chưa có dòng hàng trong bảng chi tiết.");

            // ── PHA 1: Xuất chuẩn 4 file Excel FDI (HDCTMuaVao, HDCTBanRa, Chi_tiet_HD_mua_vao, Chi_tiet_HD_ban_ra) ──
            progress?.Report(("Đang trích xuất dữ liệu & tạo file Excel tổng hợp / chi tiết...", 15));

            if (wantPurchase)
            {
                var (files, _) = _excelService.ExportInvoiceType(purchaseInvoices, cleanMst, "PURCHASE", dateFrom, dateTo, companyDir);
                result.ExcelFiles.AddRange(files);
            }

            if (wantSold)
            {
                var (files, _) = _excelService.ExportInvoiceType(soldInvoices, cleanMst, "SOLD", dateFrom, dateTo, companyDir);
                result.ExcelFiles.AddRange(files);
            }

            progress?.Report(($"Đã xuất {result.ExcelFiles.Count} file Excel chuẩn FDI.", 35));

            // ── PHA 2: Sao chép tệp hóa đơn gốc (XML / HTML) ──
            int copiedXml = 0;
            if (includeXml || includeHtml)
            {
                progress?.Report(("Đang sao chép hóa đơn gốc (XML / HTML)...", 45));

                if (wantPurchase && purchaseInvoices.Count > 0)
                {
                    string targetPurchaseDir = Path.Combine(companyDir, "purchase");
                    var (copied, paths, warns) = _assetService.CopyOriginalAssets(
                        purchaseInvoices, cleanMst, "PURCHASE", targetPurchaseDir, includeXml, includeHtml, true);
                    copiedXml += paths.Count(path => path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase));
                    result.CopiedAssetCount += copied;
                    result.Warnings.AddRange(warns);
                }

                if (wantSold && soldInvoices.Count > 0)
                {
                    string targetSoldDir = Path.Combine(companyDir, "sold");
                    var (copied, paths, warns) = _assetService.CopyOriginalAssets(
                        soldInvoices, cleanMst, "SOLD", targetSoldDir, includeXml, includeHtml, true);
                    copiedXml += paths.Count(path => path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase));
                    result.CopiedAssetCount += copied;
                    result.Warnings.AddRange(warns);
                }
            }

            // ── PHA 3: Render hàng loạt PDF từ HTML & gộp 0.Tat_ca_hoa_don.pdf ──
            if (includePdf)
            {
                int totalToRender = (wantPurchase ? purchaseInvoices.Count : 0) + (wantSold ? soldInvoices.Count : 0);
                int renderedSoFar = 0;

                progress?.Report(("File excel tổng hợp đã xong. Đang render PDF qua Headless Chromium...", 60));

                if (wantPurchase && purchaseInvoices.Count > 0)
                {
                    string targetPurchaseDir = Path.Combine(companyDir, "purchase");
                    var (rendered, merged, warns) = await _pdfService.GenerateAndMergePdfsAsync(
                        purchaseInvoices, cleanMst, "PURCHASE", targetPurchaseDir, true,
                        inc =>
                        {
                            Interlocked.Add(ref renderedSoFar, inc);
                            double p = 60 + (35.0 * renderedSoFar / Math.Max(1, totalToRender));
                            progress?.Report(($"Đang render PDF ({renderedSoFar}/{totalToRender})...", p));
                        }, ct);

                    result.PdfCount += rendered;
                    if (merged != null) result.MergedPdfs.Add(merged);
                    result.Warnings.AddRange(warns);
                }

                if (wantSold && soldInvoices.Count > 0)
                {
                    string targetSoldDir = Path.Combine(companyDir, "sold");
                    var (rendered, merged, warns) = await _pdfService.GenerateAndMergePdfsAsync(
                        soldInvoices, cleanMst, "SOLD", targetSoldDir, true,
                        inc =>
                        {
                            Interlocked.Add(ref renderedSoFar, inc);
                            double p = 60 + (35.0 * renderedSoFar / Math.Max(1, totalToRender));
                            progress?.Report(($"Đang render PDF ({renderedSoFar}/{totalToRender})...", p));
                        }, ct);

                    result.PdfCount += rendered;
                    if (merged != null) result.MergedPdfs.Add(merged);
                    result.Warnings.AddRange(warns);
                }
            }

            // Count individual invoices only. A merged PDF cannot compensate for a missing invoice.
            int expected = purchaseInvoices.Count + soldInvoices.Count;
            if (includeXml) result.Assets.Add(new("XML", expected, copiedXml));
            if (includeHtml) result.Assets.Add(new("HTML", expected, result.CopiedAssetCount - copiedXml));
            if (includePdf) result.Assets.Add(new("PDF", expected, result.PdfCount));
            // Totals are shown from Assets. Keep Warnings for individual issues so they aren't counted twice.
            bool partial = result.Warnings.Count > 0 || result.Assets.Any(x => x.Missing > 0);
            progress?.Report((partial ? "Đã xuất kèm cảnh báo. Hãy kiểm tra tệp thiếu." : "Xuất file hoàn tất!", 100));
            return result;
        }
    }
}
