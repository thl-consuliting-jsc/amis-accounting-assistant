using AmisAssistant.Server.BuildingBlocks.Excel;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClosedXML.Excel;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services
{
    public class FdiExcelExportService
    {
        private const int MaxWorksheetHyperlinks = 65530;

        private static readonly string[] SummaryTokensSold =
            "INDEX MODEL_SYMBOL SERIES NUMBER ISSUE_DATE SELLER_TAX SELLER_NAME BUYER_TAX BUYER_NAME BUYER_ADDRESS PRETAX TAX DISCOUNT FEES TOTAL CURRENCY RATE STATUS LOOKUP_URL LOOKUP_KEY PROCESSING FILE_NAME".Split(' ');
        private static readonly string[] SummaryTokensPurchase =
            "INDEX MODEL_SYMBOL SERIES NUMBER ISSUE_DATE SELLER_TAX SELLER_NAME SELLER_ADDRESS BUYER_TAX BUYER_NAME PRETAX TAX DISCOUNT FEES TOTAL CURRENCY RATE STATUS LOOKUP_URL LOOKUP_KEY PROCESSING FILE_NAME".Split(' ');
        private static readonly string[] DetailTokens =
            "MODEL_SYMBOL SERIES NUMBER ISSUE_DATE SELLER_SIGN_DATE SELLER_NAME SELLER_TAX SELLER_ADDRESS BUYER_NAME BUYER_TAX BUYER_ADDRESS ITEM_CODE ITEM_NAME ITEM_UNIT ITEM_QUANTITY ITEM_PRICE ITEM_DISCOUNT TAX_RATE PRETAX_ORIGINAL TAX_ORIGINAL TOTAL_ORIGINAL PRETAX_VND TAX_VND LINE_TOTAL_VND DISCOUNT_AMOUNT TRADE_DISCOUNT FEES TOTAL INVOICE_TOTAL_VND FILE_NAME REPLACEMENT_NOTE SPECIAL_NOTE GENERAL_NOTE PAYMENT METHOD_NATURE STATUS PROCESSING LICENSE_PLATE SELLER_WEBSITE LOOKUP_URL LOOKUP_KEY LOOKUP_HINT CURRENCY RATE TAX_AUTHORITY_CODE TAX_AUTHORITY_SIGN_DATE".Split(' ');

        private static readonly string[] SummaryHeadersPurchase =
        {
            "STT", "Ký hiệu mẫu số", "Ký hiệu hóa đơn", "Số hóa đơn", "Ngày lập",
            "MST người bán/MST người xuất hàng", "Tên người bán/Tên người xuất hàng", "Địa chỉ người bán",
            "MST người mua/MST người nhận hàng", "Tên người mua/Tên người nhận hàng",
            "Tổng tiền chưa thuế", "Tổng tiền thuế", "Tổng tiền chiết khấu thương mại",
            "Tổng tiền phí", "Tổng tiền thanh toán", "Đơn vị tiền tệ", "Tỷ giá",
            "Trạng thái hóa đơn", "Đường dẫn tra cứu hóa đơn", "Mã tra cứu hóa đơn",
            "Kết quả kiểm tra hóa đơn", "Tên file xuất hóa đơn (XML/HTML/PDF)"
        };

        private static readonly string[] SummaryHeadersSold =
        {
            "STT", "Ký hiệu mẫu số", "Ký hiệu hóa đơn", "Số hóa đơn", "Ngày lập",
            "MST người bán/MST người xuất hàng", "Tên người bán/Tên người xuất hàng",
            "MST người mua/MST người nhận hàng", "Tên người mua/Tên người nhận hàng", "Địa chỉ người mua",
            "Tổng tiền chưa thuế", "Tổng tiền thuế", "Tổng tiền chiết khấu thương mại",
            "Tổng tiền phí", "Tổng tiền thanh toán", "Đơn vị tiền tệ", "Tỷ giá",
            "Trạng thái hóa đơn", "Đường dẫn tra cứu hóa đơn", "Mã tra cứu hóa đơn",
            "Kết quả kiểm tra hóa đơn", "Tên file xuất hóa đơn (XML/HTML/PDF)"
        };

        private static readonly string[] DetailHeaders =
        {
            "Mẫu số HD", "Ký hiệu hóa đơn", "Số hóa đơn", "Ngày lập hóa đơn", "Ngày người bán ký số",
            "Tên người bán", "MST người bán", "Địa chỉ người bán", "Tên người mua", "MST người mua", "Địa chỉ người mua",
            "Mã VT", "Tên hàng hóa, dịch vụ", "Đơn vị tính", "Số lượng", "Đơn giá", "Chiết khấu", "Thuế suất",
            "Tiền chưa thuế nguyên tệ", "Tiền thuế nguyên tệ", "Tiền sau thuế nguyên tệ",
            "Tiền chưa thuế (VND)", "Tiền thuế (VND)", "Tiền sau thuế (VND)",
            "Số tiền chiết khấu", "Tổng tiền chiết khấu thương mại", "Tổng tiền phí",
            "Tổng tiền thanh toán", "Tổng tiền thanh toán (VND)", "Tên file hóa đơn (XML/HTML/PDF)",
            "Ghi chú: Hóa đơn thay thế, điều chỉnh, bị thay thế, bị điều chỉnh",
            "Ghi Chú: Các trường hợp đặc biệt kế toán xem xét kỹ hơn",
            "Ghi chú 1", "Hình thức thanh toán", "Tính chất", "Trạng thái hóa đơn", "Kết quả kiểm tra hóa đơn",
            "Biển số xe", "Website người bán", "url tra cứu hóa đơn gốc", "Mã tra cứu hóa đơn gốc",
            "Copy dòng này lên google để tìm link tra cứu hóa đơn gốc", "Đơn vị tiền tệ", "Tỷ giá", "MCCQT", "Ngày CQT ký số"
        };

        public (List<string> CreatedFiles, List<string> FileNames) ExportInvoiceType(
            List<FdiInvoiceDto> invoices,
            string companyTaxCode,
            string invoiceType,
            DateTime dateFrom,
            DateTime dateTo,
            string outputCompanyDir)
        {
            Directory.CreateDirectory(outputCompanyDir);
            string normType = invoiceType.Trim().ToUpperInvariant();
            string dFrom = dateFrom.ToString("dd-MM-yyyy");
            string dTo = dateTo.ToString("dd-MM-yyyy");

            string summaryCode = normType == "SOLD" ? "HDCTBanRa" : "HDCTMuaVao";
            string summaryFile = Path.Combine(outputCompanyDir, $"{companyTaxCode}_{summaryCode} {dFrom}_{dTo}.xlsx");
            string detailFile = Path.Combine(outputCompanyDir, $"Chi_tiet_HD_{(normType == "PURCHASE" ? "mua_vao" : "ban_ra")}_theo_tung_san_pham_{dFrom}_{dTo}.xlsx");

            // FDI writes the invoice rows in input order; retain the prepared order.
            var ordered = invoices;
            BuildSummaryWorkbook(ordered, normType, dFrom, dTo, summaryFile);
            var detailRows = FdiInvoiceAuditEngine.ConvertInvoicesToDetailRows(ordered, normType, dateFrom, dateTo);
            BuildDetailWorkbook(detailRows, normType, detailFile);

            var fileNames = invoices
                .Select(x => x.FileName)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            return (new List<string> { summaryFile, detailFile }, fileNames);
        }

        /// <summary>
        /// Gộp toàn bộ 12 tháng trong 1 năm thành đúng 2 tệp Excel chuẩn FDI (cùng hệ với 24 tệp tháng):
        /// 1) 00_&lt;MST&gt;_HDCTBanRa/HDCTMuaVao 01-01-YYYY_31-12-YYYY.xlsx
        /// 2) 00_Chi_tiet_HD_ban_ra/mua_vao_theo_tung_san_pham_01-01-YYYY_31-12-YYYY.xlsx
        /// Mỗi tệp gồm: Sheet "Tổng hợp năm YYYY" (bảng tóm tắt 12 tháng + 4 quý có link nhảy nhanh),
        /// Sheet gộp cả năm đúng mẫu FDI ("Danh sách hóa đơn" / "Invoices"),
        /// và 12 sheet riêng "Tháng 01" .. "Tháng 12" đúng mẫu FDI để xem cả năm lẫn từng tháng riêng.
        /// </summary>
        public (List<string> CreatedFiles, List<string> FileNames) ExportAnnualInvoiceType(
            List<FdiInvoiceDto> invoices,
            string companyTaxCode,
            string invoiceType,
            int year,
            string outputCompanyDir)
        {
            Directory.CreateDirectory(outputCompanyDir);
            string normType = invoiceType.Trim().ToUpperInvariant();
            string dFrom = $"01-01-{year:0000}";
            string dTo = $"31-12-{year:0000}";

            string summaryCode = normType == "SOLD" ? "HDCTBanRa" : "HDCTMuaVao";
            string directionSlug = normType == "PURCHASE" ? "mua_vao" : "ban_ra";
            string summaryFile = Path.Combine(outputCompanyDir, $"00_{companyTaxCode}_{summaryCode} {dFrom}_{dTo}.xlsx");
            string detailFile = Path.Combine(outputCompanyDir, $"00_Chi_tiet_HD_{directionSlug}_theo_tung_san_pham_{dFrom}_{dTo}.xlsx");

            var byMonth = GroupInvoicesByLocalMonth(invoices, year);
            var fullYearInvoices = Enumerable.Range(1, 12).SelectMany(m => byMonth[m]).ToList();

            BuildAnnualSummaryWorkbook(fullYearInvoices, byMonth, companyTaxCode, normType, year, summaryFile);
            BuildAnnualDetailWorkbook(byMonth, companyTaxCode, normType, year, detailFile);

            var fileNames = fullYearInvoices
                .Select(x => x.FileName)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            return (new List<string> { summaryFile, detailFile }, fileNames);
        }

        public (List<string> CreatedFiles, List<string> FileNames) ExportRelatedInvoiceType(
            List<FdiInvoiceDto> invoices, string companyTaxCode, string invoiceType,
            DateTime dateFrom, DateTime dateTo, string outputCompanyDir)
        {
            Directory.CreateDirectory(outputCompanyDir);
            string normType = invoiceType.Trim().ToUpperInvariant();
            string range = $"{dateFrom:dd-MM-yyyy}_{dateTo:dd-MM-yyyy}";
            string direction = normType == "PURCHASE" ? "mua_vao" : "ban_ra";
            string summaryFile = Path.Combine(outputCompanyDir,
                $"{companyTaxCode}_Hoa_don_lien_quan_ngoai_ky_{direction}_{range}.xlsx");
            string detailFile = Path.Combine(outputCompanyDir,
                $"Chi_tiet_hoa_don_lien_quan_ngoai_ky_{direction}_{range}.xlsx");
            BuildSummaryWorkbook(invoices, normType, dateFrom.ToString("dd-MM-yyyy"),
                dateTo.ToString("dd-MM-yyyy"), summaryFile, relatedOutsidePeriod: true);
            var detailRows = FdiInvoiceAuditEngine.ConvertInvoicesToDetailRows(
                invoices, normType, dateFrom, dateTo);
            BuildDetailWorkbook(detailRows, normType, detailFile);
            return (new List<string> { summaryFile, detailFile }, invoices
                .Select(x => x.FileName).Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x!).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
        }

        private static Dictionary<int, List<FdiInvoiceDto>> GroupInvoicesByLocalMonth(List<FdiInvoiceDto> invoices, int year)
        {
            var byMonth = new Dictionary<int, List<FdiInvoiceDto>>(12);
            for (int m = 1; m <= 12; m++) byMonth[m] = new List<FdiInvoiceDto>();

            foreach (var inv in invoices)
            {
                var dt = GetLocalIssueDate(inv);
                if (dt.HasValue && dt.Value.Year == year)
                    byMonth[dt.Value.Month].Add(inv);
            }
            return byMonth;
        }

        private static void BuildAnnualSummaryWorkbook(
            List<FdiInvoiceDto> fullYearInvoices,
            Dictionary<int, List<FdiInvoiceDto>> byMonth,
            string companyTaxCode,
            string normType,
            int year,
            string outPath)
        {
            using var wb = OpenTemplate(normType == "PURCHASE" ? "SummaryPurchase.xlsx" : "SummarySold.xlsx");
            var wsFullYear = wb.Worksheet("Danh sách hóa đơn");

            // Clone 12 pristine template sheets before populating data
            var monthSheets = new Dictionary<int, IXLWorksheet>(12);
            for (int m = 1; m <= 12; m++)
                monthSheets[m] = wsFullYear.CopyTo($"Tháng {m:00}");

            string[] columnTokens = PopulateSummaryTemplateSheet(
                wsFullYear, fullYearInvoices, normType, $"01-01-{year:0000}", $"31-12-{year:0000}", enableAutoFilter: true);

            for (int m = 1; m <= 12; m++)
            {
                var mStart = new DateTime(year, m, 1);
                var mEnd = mStart.AddMonths(1).AddDays(-1);
                PopulateSummaryTemplateSheet(
                    monthSheets[m], byMonth[m], normType, mStart.ToString("dd-MM-yyyy"), mEnd.ToString("dd-MM-yyyy"),
                    enableAutoFilter: true);
            }

            var wsOverview = wb.Worksheets.Add($"Tổng hợp năm {year}", 1);
            PopulateAnnualSummaryOverviewSheet(wsOverview, byMonth, columnTokens, companyTaxCode, normType, year, wsFullYear.Name);

            wb.SaveAs(outPath);
        }

        private static void BuildAnnualDetailWorkbook(
            Dictionary<int, List<FdiInvoiceDto>> byMonth,
            string companyTaxCode,
            string normType,
            int year,
            string outPath)
        {
            using var wb = OpenTemplate(normType == "PURCHASE" ? "DetailPurchase.xlsx" : "DetailSold.xlsx");
            var wsFullYear = wb.Worksheet("Invoices");

            // Clone 12 pristine template sheets before populating data
            var monthSheets = new Dictionary<int, IXLWorksheet>(12);
            for (int m = 1; m <= 12; m++)
                monthSheets[m] = wsFullYear.CopyTo($"Tháng {m:00}");

            var detailByMonth = new Dictionary<int, List<InvoiceDetailLineViewDto>>(12);
            var allDetailRows = new List<InvoiceDetailLineViewDto>();
            for (int m = 1; m <= 12; m++)
            {
                var mStart = new DateTime(year, m, 1);
                var mEnd = mStart.AddMonths(1).AddDays(-1);
                var mRows = FdiInvoiceAuditEngine.ConvertInvoicesToDetailRows(byMonth[m], normType, mStart, mEnd);
                detailByMonth[m] = mRows;
                allDetailRows.AddRange(mRows);
            }

            string[] columnTokens = PopulateDetailTemplateSheet(wsFullYear, allDetailRows, enableAutoFilter: true);
            for (int m = 1; m <= 12; m++)
                PopulateDetailTemplateSheet(monthSheets[m], detailByMonth[m], enableAutoFilter: true);

            var wsOverview = wb.Worksheets.Add($"Tổng hợp năm {year}", 1);
            PopulateAnnualDetailOverviewSheet(wsOverview, byMonth, detailByMonth, columnTokens, companyTaxCode, normType, year, wsFullYear.Name);

            wb.SaveAs(outPath);
        }

        private static void PopulateAnnualSummaryOverviewSheet(
            IXLWorksheet ws,
            Dictionary<int, List<FdiInvoiceDto>> byMonth,
            string[] summaryColumnTokens,
            string companyTaxCode,
            string normType,
            int year,
            string fullYearSheetName)
        {
            string dirLabelUpper = normType == "PURCHASE" ? "MUA VÀO" : "BÁN RA";
            ws.Style.Font.FontName = "Times New Roman";
            ws.Style.Font.FontSize = 11;

            string pretaxCol = TokenCol(summaryColumnTokens, "PRETAX");
            string taxCol = TokenCol(summaryColumnTokens, "TAX");
            string discountCol = TokenCol(summaryColumnTokens, "DISCOUNT");
            string feesCol = TokenCol(summaryColumnTokens, "FEES");
            string totalCol = TokenCol(summaryColumnTokens, "TOTAL");

            ws.Range(1, 1, 1, 10).Merge().Value = $"TỔNG HỢP HÓA ĐƠN {dirLabelUpper} NĂM {year}";
            ws.Cell(1, 1).Style.Font.Bold = true;
            ws.Cell(1, 1).Style.Font.FontSize = 15;
            ws.Cell(1, 1).Style.Font.FontColor = XLColor.FromHtml("#1F4E78");
            ws.Cell(1, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            ws.Row(1).Height = 28;

            ws.Range(2, 1, 2, 10).Merge().Value =
                $"Mã số thuế: {companyTaxCode}   |   Kỳ tổng hợp: 01/01/{year} – 31/12/{year}   |   Gộp 12 bảng kê tháng (HDCT{(normType == "PURCHASE" ? "MuaVao" : "BanRa")})";
            ws.Cell(2, 1).Style.Font.Italic = true;
            ws.Cell(2, 1).Style.Font.FontSize = 10;
            ws.Cell(2, 1).Style.Font.FontColor = XLColor.FromHtml("#595959");
            ws.Cell(2, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            ws.Row(2).Height = 20;

            ws.Range(3, 1, 3, 7).Merge().Value =
                "Mẹo: Bấm vào từng tháng bên dưới để xem riêng tháng đó, hoặc mở sheet gộp cả 12 tháng →";
            ws.Cell(3, 1).Style.Font.Italic = true;
            ws.Cell(3, 1).Style.Font.FontSize = 10;
            ws.Cell(3, 1).Style.Font.FontColor = XLColor.FromHtml("#404040");

            ws.Range(3, 8, 3, 10).Merge().Value = $"Xem cả năm ({fullYearSheetName}) →";
            ws.Cell(3, 8).SetHyperlink(new XLHyperlink($"'{fullYearSheetName}'!A1"));
            ws.Cell(3, 8).Style.Font.Bold = true;
            ws.Cell(3, 8).Style.Font.FontColor = XLColor.FromHtml("#0563C1");
            ws.Cell(3, 8).Style.Font.Underline = XLFontUnderlineValues.Single;
            ws.Cell(3, 8).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
            ws.Row(3).Height = 22;

            string[] headers =
            {
                "Tháng",
                "Tổng số HĐ",
                "HĐ hiệu lực",
                "HĐ hủy / bị thay thế",
                "Tổng tiền chưa thuế",
                "Tổng tiền thuế GTGT",
                "Chiết khấu thương mại",
                "Tổng tiền phí",
                "Tổng tiền thanh toán",
                "Tỷ trọng (%)"
            };

            const int headerRow = 5;
            const int firstMonthRow = 6;
            const int lastMonthRow = 17;
            const int totalRow = 18;

            for (int c = 0; c < headers.Length; c++)
            {
                var cell = ws.Cell(headerRow, c + 1);
                cell.Value = headers[c];
                StyleHeaderCell(cell);
            }
            ws.Row(headerRow).Height = 32;

            for (int m = 1; m <= 12; m++)
            {
                int r = firstMonthRow + (m - 1);
                var list = byMonth[m];
                int count = list.Count;
                int canceledOrReplaced = list.Count(x => x.Tthai is 4 or 6);
                int activeCount = count - canceledOrReplaced;
                string monthSheet = $"Tháng {m:00}";

                var monthCell = ws.Cell(r, 1);
                monthCell.Value = $"Tháng {m:00}/{year}";
                monthCell.SetHyperlink(new XLHyperlink($"'{monthSheet}'!A1"));
                monthCell.Style.Font.Bold = true;
                monthCell.Style.Font.FontColor = XLColor.FromHtml("#0563C1");
                monthCell.Style.Font.Underline = XLFontUnderlineValues.Single;
                monthCell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

                ws.Cell(r, 2).Value = count;
                ws.Cell(r, 3).Value = activeCount;
                ws.Cell(r, 4).Value = canceledOrReplaced;

                if (count > 0)
                {
                    int lastDataRow = 6 + count;
                    ws.Cell(r, 5).FormulaA1 = $"=SUM('{monthSheet}'!{pretaxCol}7:{pretaxCol}{lastDataRow})";
                    ws.Cell(r, 6).FormulaA1 = $"=SUM('{monthSheet}'!{taxCol}7:{taxCol}{lastDataRow})";
                    ws.Cell(r, 7).FormulaA1 = $"=SUM('{monthSheet}'!{discountCol}7:{discountCol}{lastDataRow})";
                    ws.Cell(r, 8).FormulaA1 = $"=SUM('{monthSheet}'!{feesCol}7:{feesCol}{lastDataRow})";
                    ws.Cell(r, 9).FormulaA1 = $"=SUM('{monthSheet}'!{totalCol}7:{totalCol}{lastDataRow})";
                }
                else
                {
                    for (int c = 5; c <= 9; c++) ws.Cell(r, c).Value = 0;
                }
                ws.Cell(r, 10).FormulaA1 = $"=IF($I${totalRow}=0,0,I{r}/$I${totalRow})";

                var rowRange = ws.Range(r, 1, r, 10);
                if (m % 2 == 0) rowRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#F7FAFC");
                ApplyThinBorders(rowRange);

                for (int c = 2; c <= 9; c++)
                {
                    ws.Cell(r, c).Style.NumberFormat.Format = "#,##0";
                    ws.Cell(r, c).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                }
                ws.Cell(r, 10).Style.NumberFormat.Format = "0.0%";
                ws.Cell(r, 10).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                if (canceledOrReplaced > 0)
                    ws.Cell(r, 4).Style.Font.FontColor = XLColor.FromHtml("#C00000");
                ws.Row(r).Height = 22;
            }

            WriteOverviewTotalAndQuarterlyTables(ws, headers, firstMonthRow, lastMonthRow, totalRow, totalColIndex: 9, ratioColIndex: 10, year);

            double[] widths = { 22, 13, 13, 18, 22, 20, 20, 16, 22, 14 };
            for (int c = 0; c < widths.Length; c++) ws.Column(c + 1).Width = widths[c];
            ws.SheetView.FreezeRows(headerRow);
        }

        private static void PopulateAnnualDetailOverviewSheet(
            IXLWorksheet ws,
            Dictionary<int, List<FdiInvoiceDto>> byMonth,
            Dictionary<int, List<InvoiceDetailLineViewDto>> detailByMonth,
            string[] detailColumnTokens,
            string companyTaxCode,
            string normType,
            int year,
            string fullYearSheetName)
        {
            string dirLabelUpper = normType == "PURCHASE" ? "MUA VÀO" : "BÁN RA";
            ws.Style.Font.FontName = "Times New Roman";
            ws.Style.Font.FontSize = 11;

            string pretaxVndCol = TokenCol(detailColumnTokens, "PRETAX_VND");
            string taxVndCol = TokenCol(detailColumnTokens, "TAX_VND");
            string lineTotalVndCol = TokenCol(detailColumnTokens, "LINE_TOTAL_VND");

            ws.Range(1, 1, 1, 7).Merge().Value = $"TỔNG HỢP CHI TIẾT HÀNG HÓA {dirLabelUpper} NĂM {year}";
            ws.Cell(1, 1).Style.Font.Bold = true;
            ws.Cell(1, 1).Style.Font.FontSize = 15;
            ws.Cell(1, 1).Style.Font.FontColor = XLColor.FromHtml("#1F4E78");
            ws.Cell(1, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            ws.Row(1).Height = 28;

            ws.Range(2, 1, 2, 7).Merge().Value =
                $"Mã số thuế: {companyTaxCode}   |   Kỳ tổng hợp: 01/01/{year} – 31/12/{year}   |   Gộp 12 bảng kê chi tiết theo từng sản phẩm";
            ws.Cell(2, 1).Style.Font.Italic = true;
            ws.Cell(2, 1).Style.Font.FontSize = 10;
            ws.Cell(2, 1).Style.Font.FontColor = XLColor.FromHtml("#595959");
            ws.Cell(2, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            ws.Row(2).Height = 20;

            ws.Range(3, 1, 3, 4).Merge().Value =
                "Mẹo: Bấm vào từng tháng để xem chi tiết sản phẩm tháng đó, hoặc mở sheet gộp cả năm →";
            ws.Cell(3, 1).Style.Font.Italic = true;
            ws.Cell(3, 1).Style.Font.FontSize = 10;
            ws.Cell(3, 1).Style.Font.FontColor = XLColor.FromHtml("#404040");

            ws.Range(3, 5, 3, 7).Merge().Value = $"Xem cả năm ({fullYearSheetName}) →";
            ws.Cell(3, 5).SetHyperlink(new XLHyperlink($"'{fullYearSheetName}'!A1"));
            ws.Cell(3, 5).Style.Font.Bold = true;
            ws.Cell(3, 5).Style.Font.FontColor = XLColor.FromHtml("#0563C1");
            ws.Cell(3, 5).Style.Font.Underline = XLFontUnderlineValues.Single;
            ws.Cell(3, 5).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
            ws.Row(3).Height = 22;

            string[] headers =
            {
                "Tháng",
                "Số hóa đơn",
                "Số dòng hàng",
                "Tiền chưa thuế (VND)",
                "Tiền thuế (VND)",
                "Tiền sau thuế (VND)",
                "Tỷ trọng (%)"
            };

            const int headerRow = 5;
            const int firstMonthRow = 6;
            const int lastMonthRow = 17;
            const int totalRow = 18;

            for (int c = 0; c < headers.Length; c++)
            {
                var cell = ws.Cell(headerRow, c + 1);
                cell.Value = headers[c];
                StyleHeaderCell(cell);
            }
            ws.Row(headerRow).Height = 32;

            for (int m = 1; m <= 12; m++)
            {
                int r = firstMonthRow + (m - 1);
                int invCount = byMonth[m].Count;
                int lineCount = detailByMonth[m].Count;
                string monthSheet = $"Tháng {m:00}";

                var monthCell = ws.Cell(r, 1);
                monthCell.Value = $"Tháng {m:00}/{year}";
                monthCell.SetHyperlink(new XLHyperlink($"'{monthSheet}'!A1"));
                monthCell.Style.Font.Bold = true;
                monthCell.Style.Font.FontColor = XLColor.FromHtml("#0563C1");
                monthCell.Style.Font.Underline = XLFontUnderlineValues.Single;
                monthCell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

                ws.Cell(r, 2).Value = invCount;
                ws.Cell(r, 3).Value = lineCount;

                if (lineCount > 0)
                {
                    int lastDataRow = 2 + lineCount;
                    ws.Cell(r, 4).FormulaA1 = $"=SUM('{monthSheet}'!{pretaxVndCol}3:{pretaxVndCol}{lastDataRow})";
                    ws.Cell(r, 5).FormulaA1 = $"=SUM('{monthSheet}'!{taxVndCol}3:{taxVndCol}{lastDataRow})";
                    ws.Cell(r, 6).FormulaA1 = $"=SUM('{monthSheet}'!{lineTotalVndCol}3:{lineTotalVndCol}{lastDataRow})";
                }
                else
                {
                    ws.Cell(r, 4).Value = 0;
                    ws.Cell(r, 5).Value = 0;
                    ws.Cell(r, 6).Value = 0;
                }
                ws.Cell(r, 7).FormulaA1 = $"=IF($F${totalRow}=0,0,F{r}/$F${totalRow})";

                var rowRange = ws.Range(r, 1, r, 7);
                if (m % 2 == 0) rowRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#F7FAFC");
                ApplyThinBorders(rowRange);

                for (int c = 2; c <= 6; c++)
                {
                    ws.Cell(r, c).Style.NumberFormat.Format = "#,##0";
                    ws.Cell(r, c).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                }
                ws.Cell(r, 7).Style.NumberFormat.Format = "0.0%";
                ws.Cell(r, 7).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                ws.Row(r).Height = 22;
            }

            WriteOverviewTotalAndQuarterlyTables(ws, headers, firstMonthRow, lastMonthRow, totalRow, totalColIndex: 6, ratioColIndex: 7, year);

            double[] widths = { 22, 14, 15, 22, 20, 22, 14 };
            for (int c = 0; c < widths.Length; c++) ws.Column(c + 1).Width = widths[c];
            ws.SheetView.FreezeRows(headerRow);
        }

        private static void WriteOverviewTotalAndQuarterlyTables(
            IXLWorksheet ws,
            string[] headers,
            int firstMonthRow,
            int lastMonthRow,
            int totalRow,
            int totalColIndex,
            int ratioColIndex,
            int year)
        {
            string totalColLetter = XLHelper.GetColumnLetterFromNumber(totalColIndex);

            ws.Cell(totalRow, 1).Value = $"TỔNG CỘNG NĂM {year}";
            ws.Cell(totalRow, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            for (int c = 2; c <= totalColIndex; c++)
            {
                string col = XLHelper.GetColumnLetterFromNumber(c);
                ws.Cell(totalRow, c).FormulaA1 = $"=SUM({col}{firstMonthRow}:{col}{lastMonthRow})";
                ws.Cell(totalRow, c).Style.NumberFormat.Format = "#,##0";
                ws.Cell(totalRow, c).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
            }
            ws.Cell(totalRow, ratioColIndex).FormulaA1 = $"=IF({totalColLetter}{totalRow}=0,0,1)";
            ws.Cell(totalRow, ratioColIndex).Style.NumberFormat.Format = "0.0%";
            ws.Cell(totalRow, ratioColIndex).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
            StyleTotalRow(ws.Range(totalRow, 1, totalRow, ratioColIndex));
            ws.Row(totalRow).Height = 25;

            int qTitleRow = totalRow + 2;
            int qHeaderRow = qTitleRow + 1;
            int qFirstRow = qHeaderRow + 1;
            int qTotalRow = qFirstRow + 4;

            ws.Range(qTitleRow, 1, qTitleRow, ratioColIndex).Merge().Value = $"TỔNG HỢP THEO QUÝ NĂM {year}";
            ws.Cell(qTitleRow, 1).Style.Font.Bold = true;
            ws.Cell(qTitleRow, 1).Style.Font.FontSize = 12;
            ws.Cell(qTitleRow, 1).Style.Font.FontColor = XLColor.FromHtml("#1F4E78");
            ws.Row(qTitleRow).Height = 24;

            for (int c = 0; c < headers.Length; c++)
            {
                var cell = ws.Cell(qHeaderRow, c + 1);
                cell.Value = c == 0 ? "Quý" : headers[c];
                StyleHeaderCell(cell);
            }
            ws.Row(qHeaderRow).Height = 32;

            string[] quarterLabels =
            {
                $"Quý 1 (T01–T03/{year})",
                $"Quý 2 (T04–T06/{year})",
                $"Quý 3 (T07–T09/{year})",
                $"Quý 4 (T10–T12/{year})"
            };

            for (int q = 0; q < 4; q++)
            {
                int r = qFirstRow + q;
                int mStartRow = firstMonthRow + q * 3;
                int mEndRow = mStartRow + 2;

                ws.Cell(r, 1).Value = quarterLabels[q];
                ws.Cell(r, 1).Style.Font.Bold = true;
                ws.Cell(r, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                for (int c = 2; c <= totalColIndex; c++)
                {
                    string col = XLHelper.GetColumnLetterFromNumber(c);
                    ws.Cell(r, c).FormulaA1 = $"=SUM({col}{mStartRow}:{col}{mEndRow})";
                    ws.Cell(r, c).Style.NumberFormat.Format = "#,##0";
                    ws.Cell(r, c).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                }
                ws.Cell(r, ratioColIndex).FormulaA1 = $"=IF(${totalColLetter}${qTotalRow}=0,0,{totalColLetter}{r}/${totalColLetter}${qTotalRow})";
                ws.Cell(r, ratioColIndex).Style.NumberFormat.Format = "0.0%";
                ws.Cell(r, ratioColIndex).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;

                var qRange = ws.Range(r, 1, r, ratioColIndex);
                if (q % 2 == 1) qRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#F7FAFC");
                ApplyThinBorders(qRange);
                ws.Row(r).Height = 22;
            }

            ws.Cell(qTotalRow, 1).Value = "TỔNG CỘNG 4 QUÝ";
            ws.Cell(qTotalRow, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            for (int c = 2; c <= totalColIndex; c++)
            {
                string col = XLHelper.GetColumnLetterFromNumber(c);
                ws.Cell(qTotalRow, c).FormulaA1 = $"=SUM({col}{qFirstRow}:{col}{qTotalRow - 1})";
                ws.Cell(qTotalRow, c).Style.NumberFormat.Format = "#,##0";
                ws.Cell(qTotalRow, c).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
            }
            ws.Cell(qTotalRow, ratioColIndex).FormulaA1 = $"=IF({totalColLetter}{qTotalRow}=0,0,1)";
            ws.Cell(qTotalRow, ratioColIndex).Style.NumberFormat.Format = "0.0%";
            ws.Cell(qTotalRow, ratioColIndex).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
            StyleTotalRow(ws.Range(qTotalRow, 1, qTotalRow, ratioColIndex));
            ws.Row(qTotalRow).Height = 25;
        }

        private static string TokenCol(string[] tokens, string tokenName)
        {
            int idx = Array.IndexOf(tokens, tokenName);
            if (idx < 0) throw new InvalidDataException($"Không tìm thấy cột biến {tokenName} trong mẫu Excel.");
            return XLHelper.GetColumnLetterFromNumber(idx + 1);
        }

        private static void StyleHeaderCell(IXLCell cell)
        {
            cell.Style.Font.Bold = true;
            cell.Style.Font.FontColor = XLColor.White;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#1F4E78");
            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            cell.Style.Alignment.WrapText = true;
            cell.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            cell.Style.Border.OutsideBorderColor = XLColor.FromHtml("#D9E1F2");
        }

        private static void StyleTotalRow(IXLRange range)
        {
            range.Style.Font.Bold = true;
            range.Style.Fill.BackgroundColor = XLColor.FromHtml("#D9E1F2");
            range.Style.Font.FontColor = XLColor.FromHtml("#1F4E78");
            ApplyThinBorders(range);
        }

        private static void ApplyThinBorders(IXLRange range)
        {
            range.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
            range.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            range.Style.Border.InsideBorderColor = XLColor.FromHtml("#D9E1F2");
            range.Style.Border.OutsideBorderColor = XLColor.FromHtml("#B4C6E7");
        }

        private static DateTime? GetLocalIssueDate(FdiInvoiceDto inv)
        {
            string localDate = FdiInvoiceAuditEngine.SafeDate(inv.Tdlap);
            return DateTime.TryParseExact(localDate, "dd/MM/yyyy",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var dt)
                ? dt
                : null;
        }

        private static void BuildSummaryWorkbook(List<FdiInvoiceDto> invoices, string normType, string dFrom, string dTo,
            string outPath, bool relatedOutsidePeriod = false)
        {
            using var wb = OpenTemplate(normType == "PURCHASE" ? "SummaryPurchase.xlsx" : "SummarySold.xlsx");
            var ws = wb.Worksheet("Danh sách hóa đơn");
            PopulateSummaryTemplateSheet(ws, invoices, normType, dFrom, dTo, relatedOutsidePeriod);
            wb.SaveAs(outPath);
        }

        private static string[] PopulateSummaryTemplateSheet(
            IXLWorksheet ws,
            List<FdiInvoiceDto> invoices,
            string normType,
            string dFrom,
            string dTo,
            bool relatedOutsidePeriod = false,
            bool enableAutoFilter = false)
        {
            string[] headers = normType == "PURCHASE" ? SummaryHeadersPurchase : SummaryHeadersSold;
            ws.Cell(4, 1).Value = relatedOutsidePeriod
                ? $"Hóa đơn liên quan ngoài kỳ {dFrom} đến {dTo}; không cộng vào phát sinh trong kỳ"
                : $"Từ ngày {dFrom} đến ngày {dTo}";
            int headerRowIdx = 6;
            ws.Style.Font.FontName = "Times New Roman";
            var headerRange = ws.Range(headerRowIdx, 1, headerRowIdx, headers.Length);
            headerRange.Style.Font.FontName = "Times New Roman";
            headerRange.Style.Font.Bold = true;
            headerRange.Style.Alignment.WrapText = true;
            headerRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            headerRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            ws.Row(headerRowIdx).Height = Math.Max(ws.Row(headerRowIdx).Height, 38);

            string[] expectedTokens = normType == "PURCHASE" ? SummaryTokensPurchase : SummaryTokensSold;
            string[] columnTokens = ReadColumnTokens(ws, 7, expectedTokens);
            var dataStyles = Enumerable.Range(1, headers.Length).Select(c => ws.Cell(7, c).Style).ToArray();
            for (int i = 1; i < invoices.Count; i++)
            {
                int row = 7 + i;
                ws.Row(row).Height = ws.Row(7).Height;
                for (int c = 0; c < headers.Length; c++) ws.Cell(row, c + 1).Style = dataStyles[c];
            }
            int rowIdx = headerRowIdx + 1;
            for (int i = 0; i < invoices.Count; i++)
            {
                var inv = invoices[i];
                double tgtcthue = inv.Tgtcthue ?? inv.Hdhhdvu.Sum(x => x.Tchat == 3 ? -Math.Abs(x.Thtien) : x.Thtien);
                double tgia = FdiInvoiceAuditEngine.GetTgia(inv);
                string dvtt = FdiInvoiceAuditEngine.GetDvtt(inv);
                string nmTen = !string.IsNullOrWhiteSpace(inv.Nmten) ? inv.Nmten! : (inv.Nmtnmua ?? "");

                object?[] vals = normType == "PURCHASE"
                    ? new object?[]
                    {
                        i + 1, inv.Khmshdon, inv.Khhdon, inv.Shdon, FdiInvoiceAuditEngine.SafeDate(inv.Tdlap),
                        inv.Nbmst, inv.Nbten, inv.Nbdchi, inv.Nmmst, nmTen,
                        tgtcthue, inv.Tgtthue ?? 0, NonZero(inv.Ttcktmai), NonZero(inv.Tgtphi), inv.Tgtttbso,
                        dvtt, tgia, FdiInvoiceAuditEngine.GetInvoiceStatusText(inv.Tthai),
                        inv.TraCuuUrl, inv.TraCuuKey,
                        FdiInvoiceAuditEngine.GetInvoiceProcessingStatusText(inv.Ttxly), inv.FileName ?? ""
                    }
                    : new object?[]
                    {
                        i + 1, inv.Khmshdon, inv.Khhdon, inv.Shdon, FdiInvoiceAuditEngine.SafeDate(inv.Tdlap),
                        inv.Nbmst, inv.Nbten, inv.Nmmst, nmTen, inv.Nmdchi,
                        tgtcthue, inv.Tgtthue ?? 0, NonZero(inv.Ttcktmai), NonZero(inv.Tgtphi), inv.Tgtttbso,
                        dvtt, tgia, FdiInvoiceAuditEngine.GetInvoiceStatusText(inv.Tthai),
                        inv.TraCuuUrl, inv.TraCuuKey,
                        FdiInvoiceAuditEngine.GetInvoiceProcessingStatusText(inv.Ttxly), inv.FileName ?? ""
                    };
                var byToken = expectedTokens.Zip(vals, (key, value) => (key, value))
                    .ToDictionary(x => x.key, x => x.value, StringComparer.Ordinal);

                string? fillHex = null;
                if (inv.IsErrorInvoice) fillHex = "#FFC7CE";
                else if (inv.Tthai is 4 or 6 or 5) fillHex = "#" + FdiInvoiceAuditEngine.GetInvoiceStatusColor(inv.Tthai)[2..];

                for (int c = 0; c < columnTokens.Length; c++)
                {
                    var cell = ws.Cell(rowIdx, c + 1);
                    SetCellValue(cell, byToken[columnTokens[c]]);
                    if (fillHex != null) cell.Style.Fill.BackgroundColor = XLColor.FromHtml(fillHex);
                }
                rowIdx++;
            }

            if (invoices.Count == 0)
            {
                ws.Row(7).Delete();
            }
            else if (enableAutoFilter)
            {
                ws.Range(headerRowIdx, 1, rowIdx - 1, headers.Length).SetAutoFilter();
            }

            ExcelFit.Fit(ws, headerRowIdx);
            if (ws.SheetView.SplitRow == 0) ws.SheetView.FreezeRows(headerRowIdx);
            return columnTokens;
        }

        private static void BuildDetailWorkbook(List<InvoiceDetailLineViewDto> rows, string normType, string outPath)
        {
            using var wb = OpenTemplate(normType == "PURCHASE"
                ? "DetailPurchase.xlsx" : "DetailSold.xlsx");
            var ws = wb.Worksheet("Invoices");
            PopulateDetailTemplateSheet(ws, rows);
            wb.SaveAs(outPath);
        }

        private static string[] PopulateDetailTemplateSheet(
            IXLWorksheet ws,
            List<InvoiceDetailLineViewDto> rows,
            bool enableAutoFilter = false)
        {
            ws.Style.Font.FontName = "Times New Roman";
            var detailHeaderRange = ws.Range(2, 1, 2, DetailHeaders.Length);
            detailHeaderRange.Style.Font.FontName = "Times New Roman";
            detailHeaderRange.Style.Font.Bold = true;
            detailHeaderRange.Style.Alignment.WrapText = true;
            detailHeaderRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            detailHeaderRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            ws.Row(2).Height = Math.Max(ws.Row(2).Height, 46);

            string[] columnTokens = ReadColumnTokens(ws, 3, DetailTokens);
            var dataStyles = Enumerable.Range(1, DetailHeaders.Length).Select(c => ws.Cell(3, c).Style).ToArray();
            for (int i = 1; i < rows.Count; i++)
            {
                int row = 3 + i;
                ws.Row(row).Height = ws.Row(3).Height;
                for (int c = 0; c < DetailHeaders.Length; c++) ws.Cell(row, c + 1).Style = dataStyles[c];
            }

            int hyperlinkCount = 0;
            int rIdx = 3;
            foreach (var d in rows)
            {
                string finalGhiChu = d.GhiChu;
                if (!string.IsNullOrWhiteSpace(d.TrangThaiHoatDongNNT) && d.TrangThaiHoatDongNNT != "NNT đang hoạt động")
                {
                    finalGhiChu = string.IsNullOrEmpty(finalGhiChu)
                        ? $"Trạng thái nhà cung cấp: {d.TrangThaiHoatDongNNT}"
                        : $"{finalGhiChu}\nTrạng thái nhà cung cấp: {d.TrangThaiHoatDongNNT}";
                }

                string ghiChu3 = d.GhiChu3;
                if (d.IsKhongDuDieuKienKhauTru)
                {
                    const string p = "Kế toán đã đánh dấu hóa đơn này không đủ điều kiện khấu trừ.";
                    ghiChu3 = string.IsNullOrEmpty(ghiChu3) ? p : $"{p} {ghiChu3}";
                }
                if (d.IsTuChoiKeKhai)
                {
                    const string p = "Kế toán đã đánh dấu không kê khai hóa đơn này.";
                    ghiChu3 = string.IsNullOrEmpty(ghiChu3) ? p : $"{p} {ghiChu3}";
                }

                object?[] vals =
                {
                    d.Khmshdon, d.Khhdon, d.Shdon, d.Tdlap, d.Nky,
                    d.Nbten, d.Nbmst, d.Nbdchi, d.Nmten, d.Nmmst, d.Nmdchi,
                    0, d.TenHangHoa, d.Dvtinh, d.Sluong, d.Dgia, d.Tlckhau, d.Tsuat,
                    d.ThanhTien, d.TienThue, d.ThanhTien + d.TienThue,
                    d.ThanhTienVND, d.TienThueVND, d.TienThueVND + d.ThanhTienVND,
                    NonZero(d.Stckhau), NonZeroObject(d.Ttcktmai), NonZeroObject(d.TongTienPhi),
                    d.Tgtttbso, d.Tgtttbso, d.ExportXmlStatus,
                    finalGhiChu, ghiChu3, d.Gchu, d.Thtttoan, d.TchatText,
                    d.TthaiText, d.TtxlyText, d.BienSoXe, d.Nbwebsite,
                    d.OriginalInvoiceUrl, d.OriginalInvoiceSearchKey,
                    string.IsNullOrWhiteSpace(d.Ngcnhat) ? "" : $"Tra cứu hóa đơn điện tử {d.Ngcnhat}",
                    d.Dvtt, d.Tgia, d.Mhdon, d.SignTime
                };
                var byToken = DetailTokens.Zip(vals, (key, value) => (key, value))
                    .ToDictionary(x => x.key, x => x.value, StringComparer.Ordinal);

                string? rowHex = DetermineDetailRowColor(d);
                for (int c = 0; c < columnTokens.Length; c++)
                {
                    var cell = ws.Cell(rIdx, c + 1);
                    if (columnTokens[c] == "LOOKUP_URL" && !string.IsNullOrWhiteSpace(d.OriginalInvoiceUrl) && hyperlinkCount < MaxWorksheetHyperlinks)
                    {
                        cell.Value = d.OriginalInvoiceUrl;
                        if (Uri.TryCreate(d.OriginalInvoiceUrl, UriKind.Absolute, out var uri))
                        {
                            cell.SetHyperlink(new XLHyperlink(uri));
                            hyperlinkCount++;
                        }
                    }
                    else
                    {
                        SetCellValue(cell, byToken[columnTokens[c]]);
                    }

                    if (rowHex != null) cell.Style.Fill.BackgroundColor = XLColor.FromHtml(rowHex);
                }
                rIdx++;
            }

            if (rIdx == 3)
            {
                ws.Row(3).Delete();
            }
            else if (enableAutoFilter)
            {
                ws.Range(2, 1, rIdx - 1, DetailHeaders.Length).SetAutoFilter();
            }

            ExcelFit.Fit(ws, 2);
            if (ws.SheetView.SplitRow == 0) ws.SheetView.FreezeRows(2);
            return columnTokens;
        }

        private static string? DetermineDetailRowColor(InvoiceDetailLineViewDto d)
        {
            string? argb = null;
            if (d.IsKhongDuDieuKienKhauTru)
                argb = "FFFDF0E8";

            if (d.Tthai is 4 or 6 or 5 or 2 or 3 || d.IsLechKy || !d.IsAddToSumary)
            {
                argb = (d.IsLechKy || !d.IsAddToSumary) && d.Tthai != 6
                    ? "FFFFFF00"
                    : FdiInvoiceAuditEngine.GetInvoiceStatusColor(d.Tthai);
            }

            if (d.IsErrorInvoice && !(d.IsLechKy || !d.IsAddToSumary))
            {
                argb = d.IsAutoFixVat && d.CheckErrorMessage.Count == 0 ? "FFFFFFFF" : "FFD9D9D9";
            }

            if (!string.IsNullOrWhiteSpace(d.TrangThaiHoatDongNNT) && d.TrangThaiHoatDongNNT != "NNT đang hoạt động")
                argb = "FFFFC7CE";

            return argb == null || argb == "FFFFFFFF" ? null : "#" + argb[2..];
        }

        private static void SetCellValue(IXLCell cell, object? val)
        {
            if (val == null || val == DBNull.Value)
            {
                cell.Value = Blank.Value;
                return;
            }
            cell.Value = XLCellValue.FromObject(val);
        }

        private static XLWorkbook OpenTemplate(string fileName)
        {
            string path = Path.Combine(AppContext.BaseDirectory, "FdiEInvoiceTemplates", "Excel", fileName);
            if (!File.Exists(path))
                throw new FileNotFoundException($"Không tìm thấy mẫu xuất Excel: {path}", path);
            var workbook = new XLWorkbook(path);
            int dataRow = fileName.StartsWith("Summary", StringComparison.Ordinal) ? 7 : 3;
            if (workbook.Worksheet(1).Cell(dataRow, 1).GetString() != "{{" +
                (dataRow == 7 ? "INDEX" : "MODEL_SYMBOL") + "}}")
            {
                workbook.Dispose();
                throw new InvalidDataException($"Mẫu Excel không đúng định dạng biến: {path}");
            }
            return workbook;
        }

        private static string[] ReadColumnTokens(IXLWorksheet sheet, int row, string[] expected)
        {
            var values = Enumerable.Range(1, expected.Length)
                .Select(column => sheet.Cell(row, column).GetString()).ToArray();
            if (values.Any(value => !value.StartsWith("{{", StringComparison.Ordinal) ||
                !value.EndsWith("}}", StringComparison.Ordinal)))
                throw new InvalidDataException($"Mẫu Excel thiếu cú pháp {{{{TÊN_BIẾN}}}} ở hàng {row}.");
            var tokens = values.Select(value => value[2..^2]).ToArray();
            if (tokens.Length != expected.Length || tokens.Distinct(StringComparer.Ordinal).Count() != expected.Length ||
                tokens.Except(expected, StringComparer.Ordinal).Any() ||
                expected.Except(tokens, StringComparer.Ordinal).Any())
                throw new InvalidDataException($"Mẫu Excel có tên biến sai hoặc thiếu ở hàng {row}: " +
                    string.Join(", ", tokens.Except(expected, StringComparer.Ordinal)) + "; missing " +
                    string.Join(", ", expected.Except(tokens, StringComparer.Ordinal)));
            return tokens;
        }

        private static object? NonZero(double? value) => value.HasValue && value.Value != 0 ? value.Value : null;
        private static object? NonZeroObject(object? value) => value is double d && d == 0 ? null : value;

    }
}
