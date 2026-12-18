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

        private static void BuildSummaryWorkbook(List<FdiInvoiceDto> invoices, string normType, string dFrom, string dTo,
            string outPath, bool relatedOutsidePeriod = false)
        {
            using var wb = OpenTemplate(normType == "PURCHASE" ? "SummaryPurchase.xlsx" : "SummarySold.xlsx");
            var ws = wb.Worksheet("Danh sách hóa đơn");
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

            if (invoices.Count == 0) ws.Row(7).Delete();

            wb.SaveAs(outPath);
        }

        private static void BuildDetailWorkbook(List<InvoiceDetailLineViewDto> rows, string normType, string outPath)
        {
            using var wb = OpenTemplate(normType == "PURCHASE"
                ? "DetailPurchase.xlsx" : "DetailSold.xlsx");
            var ws = wb.Worksheet("Invoices");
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

            if (rIdx == 3) ws.Row(3).Delete();

            wb.SaveAs(outPath);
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
