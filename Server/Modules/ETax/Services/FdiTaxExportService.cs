using AmisAssistant.Server.BuildingBlocks.Excel;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using ClosedXML.Excel;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services
{
    public class FdiTaxExportService
    {
        private readonly TaxXmlParserService _xmlParser;

        private static readonly string[] AcceptedStatuses =
        {
            "Cơ quan thuế chấp nhận hồ sơ khai thuế điện tử của NNT",
            "Đã chấp nhận"
        };

        private static readonly string[] Match01Gtgt = { "TỜ KHAI THUẾ GIÁ TRỊ GIA TĂNG (TT80/2021)", "01/GTGT" };
        private static readonly string[] Match03Tndn = { "Tờ khai quyết toán thuế TNDN (TT80/2021)", "03/TNDN" };
        private static readonly string[] Match05KkTncn = { "Tờ khai khấu trừ thuế thu nhập cá nhân (TT80)", "05/KK-TNCN" };
        private static readonly string[] Match05QttTncn = { "TỜ KHAI QUYẾT TOÁN THUẾ THU NHẬP CÁ NHÂN (TT80/2021", "05/QTT-TNCN" };

        private static readonly Dictionary<string, string> TieuMucToGroup = new(StringComparer.OrdinalIgnoreCase)
        {
            ["1001"] = "05_QTT", ["1003"] = "05_QTT", ["1004"] = "05_QTT", ["1005"] = "05_QTT",
            ["1006"] = "05_QTT", ["1007"] = "05_QTT", ["1008"] = "05_QTT", ["1012"] = "05_QTT",
            ["1014"] = "05_QTT", ["1015"] = "05_QTT", ["1049"] = "05_QTT",
            ["1052"] = "03_TNDN", ["1053"] = "03_TNDN", ["1055"] = "03_TNDN", ["1056"] = "03_TNDN",
            ["1057"] = "03_TNDN", ["1099"] = "03_TNDN",
            ["1701"] = "01_GTGT", ["1702"] = "01_GTGT", ["1704"] = "01_GTGT", ["1705"] = "01_GTGT",
            ["1749"] = "01_GTGT"
        };

        public FdiTaxExportService(TaxXmlParserService? xmlParser = null)
        {
            _xmlParser = xmlParser ?? new TaxXmlParserService();
        }

        public FdiTaxExportResult ExportPackage(
            string userName,
            string source,
            DateTime dateFrom,
            DateTime dateTo,
            IReadOnlyList<ToKhaiMainEntity> declarations,
            IReadOnlyList<GiayNopTienEntity> paymentVouchers,
            string outputRootDir)
        {
            string normSource = ToKhaiSourceConstants.Normalize(source);
            string companyDir = Path.Combine(outputRootDir, DichVuCongPortalClient.SanitizeFileName(userName));
            string tkXmlDir = Path.Combine(companyDir, "To_Khai_xml");
            string gntXmlDir = Path.Combine(companyDir, "Giay_Nop_Tien_xml");
            Directory.CreateDirectory(companyDir);
            Directory.CreateDirectory(tkXmlDir);
            Directory.CreateDirectory(gntXmlDir);

            var result = new FdiTaxExportResult
            {
                CompanyDir = companyDir,
                ToKhaiCount = declarations.Count,
                GiayNopTienCount = paymentVouchers.Count
            };

            // 1. Copy & parse GiayNopTien XMLs
            var parsedGnts = new List<ParsedGiayNopTienItem>();
            foreach (var gnt in paymentVouchers)
            {
                if (string.IsNullOrWhiteSpace(gnt.FileUrl) || !File.Exists(gnt.FileUrl))
                {
                    result.Warnings.Add($"Thiếu file XML GNT {gnt.MaGiaoDich} ({gnt.FileUrl}).");
                    continue;
                }

                string ext = Path.GetExtension(gnt.FileUrl);
                if (string.IsNullOrWhiteSpace(ext)) ext = ".xml";
                string gntFileName = BuildGntExportFileName(userName, gnt, ext);
                string destPath = Path.Combine(gntXmlDir, gntFileName);
                File.Copy(gnt.FileUrl, destPath, overwrite: true);
                result.CopiedGntFiles++;

                if (!ext.Equals(".xml", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    string xml = File.ReadAllText(gnt.FileUrl, Encoding.UTF8);
                    var xmlData = _xmlParser.ParseGiayNopTienXml(xml);
                    if (xmlData != null)
                        parsedGnts.Add(new ParsedGiayNopTienItem { GiayNopTien = gnt, XmlData = xmlData });
                    else
                        result.Warnings.Add($"Không parse được XML GNT {gnt.MaGiaoDich}.");
                }
                catch (Exception ex)
                {
                    result.Warnings.Add($"Lỗi đọc XML GNT {gnt.MaGiaoDich}: {ex.Message}");
                }
            }

            var successfulGnts = parsedGnts
                .Where(x => string.Equals(x.GiayNopTien.TrangThai?.Trim(), "Nộp thuế thành công", StringComparison.OrdinalIgnoreCase))
                .ToList();

            // 2. Copy all ToKhai files & parse accepted 4 key forms
            var list01Gtgt = new List<ToKhai01GtgtXmlData>();
            var list03Tndn = new List<ToKhai03TndnXmlData>();
            var list05Kk = new List<ToKhai05KkTncnXmlData>();
            var list05Qtt = new List<ToKhai05QttTncnXmlData>();

            var orderedDeclarations = declarations.OrderBy(x => x.ToKhai, StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var tk in orderedDeclarations)
            {
                string slug = ResolveDeclarationSlug(tk.ToKhai);
                if (!string.IsNullOrWhiteSpace(tk.FileUrl) && File.Exists(tk.FileUrl))
                {
                    string ext = Path.GetExtension(tk.FileUrl);
                    if (string.IsNullOrWhiteSpace(ext)) ext = ".xml";
                    string fileName = BuildToKhaiExportFileName(userName, slug, tk, ext);
                    string destPath = Path.Combine(tkXmlDir, fileName);
                    File.Copy(tk.FileUrl, destPath, overwrite: true);
                    result.CopiedToKhaiFiles++;

                    if (IsAcceptedDeclaration(tk.TrangThai) && ext.Equals(".xml", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            string xml = File.ReadAllText(tk.FileUrl, Encoding.UTF8);
                            if (MatchesAny(tk.ToKhai, Match01Gtgt))
                            {
                                var parsed = _xmlParser.Parse01GtgtXml(xml, tk.TrangThai);
                                if (parsed != null) list01Gtgt.Add(parsed);
                            }
                            else if (MatchesAny(tk.ToKhai, Match03Tndn))
                            {
                                var parsed = _xmlParser.Parse03TndnXml(xml, tk.TrangThai);
                                if (parsed != null) list03Tndn.Add(parsed);
                            }
                            else if (MatchesAny(tk.ToKhai, Match05KkTncn))
                            {
                                var parsed = _xmlParser.Parse05KkTncnXml(xml, tk.TrangThai);
                                if (parsed != null) list05Kk.Add(parsed);
                            }
                            else if (MatchesAny(tk.ToKhai, Match05QttTncn))
                            {
                                var parsed = _xmlParser.Parse05QttTncnXml(xml, tk.TrangThai, tk.NgayNop.ToString("dd/MM/yyyy"));
                                if (parsed != null) list05Qtt.Add(parsed);
                            }
                        }
                        catch (Exception ex)
                        {
                            result.Warnings.Add($"Lỗi đọc XML tờ khai {tk.MaGiaoDich}: {ex.Message}");
                        }
                    }
                }
                else if (!string.IsNullOrWhiteSpace(tk.FileUrl))
                {
                    result.Warnings.Add($"Thiếu file tờ khai {tk.MaGiaoDich} ({tk.FileUrl}).");
                }
            }

            list01Gtgt = list01Gtgt.OrderBy(x => x.Header.LanNop).ToList();
            list03Tndn = list03Tndn.OrderBy(x => x.Header.LanNop).ToList();
            list05Kk = list05Kk.OrderBy(x => x.Header.SoLan).ToList();
            list05Qtt = list05Qtt.OrderBy(x => x.Header.LanNop).ToList();

            // 3. Build 11 FDI sheets + 12th period summary reconciliation sheet
            using var wb = new XLWorkbook();
            wb.Style.Font.FontName = "Times New Roman";
            wb.Style.Font.FontSize = 11;
            WriteToKhaiSummarySheet(wb, orderedDeclarations);
            WriteGntSummarySheet(wb, parsedGnts);
            WriteGntDetailSheet(wb, userName, successfulGnts);
            Write01GtgtSheet(wb, list01Gtgt);
            WriteReconcile01GtgtSheet(wb, userName, list01Gtgt, successfulGnts);
            Write03TndnSheet(wb, list03Tndn);
            WriteReconcile03TndnSheet(wb, userName, list03Tndn, successfulGnts);
            Write05KkTncnSheet(wb, list05Kk);
            Write05QttTncnSheet(wb, list05Qtt);
            WriteReconcile05QttSheet(wb, userName, list05Qtt, successfulGnts);
            WriteGntHeaderSheet(wb, userName, parsedGnts);
            WritePeriodReconciliationSummarySheet(wb, list01Gtgt, list03Tndn, list05Qtt, successfulGnts);

            string excelName = $"{DichVuCongPortalClient.SanitizeFileName(userName)}_ThongKe_ThueDienTu_{dateFrom:ddMMyyyy}_{dateTo:ddMMyyyy}_{normSource}.xlsx";
            string excelPath = Path.Combine(companyDir, excelName);
            foreach (var ws in wb.Worksheets)
                if (ws.FirstRowUsed(XLCellsUsedOptions.Contents) is { } header) ExcelFit.Fit(ws, header.RowNumber());
            wb.SaveAs(excelPath);
            result.ExcelFile = excelPath;
            return result;
        }

        public static string BuildToKhaiExportFileName(string userName, string slug, ToKhaiMainEntity tk, string ext)
        {
            int lan = int.TryParse(tk.LanBoSung, out int lb) ? lb + 1 : 1;
            string safeKy = SanitizeToken(tk.KyTinhThue);
            return $"{SanitizeToken(userName)}_{slug}_{safeKy}_{tk.NgayNop:yyyyMMdd}_Lan_{lan}{ext}";
        }

        public static string BuildGntExportFileName(string userName, GiayNopTienEntity gnt, string ext) =>
            $"{SanitizeToken(userName)}_GiayNopTien_{gnt.NgayLapGNT:ddMMyyyy}_{SanitizeToken(gnt.MaGiaoDich)}{ext}";

        public static string ResolveDeclarationSlug(string? toKhai)
        {
            if (MatchesAny(toKhai, Match01Gtgt)) return "01_GTGT";
            if (MatchesAny(toKhai, Match03Tndn)) return "03_TNDN";
            if (MatchesAny(toKhai, Match05KkTncn)) return "05_KK_TNCN";
            if (MatchesAny(toKhai, Match05QttTncn)) return "05_QTT_TNCN";
            return SanitizeToken(string.IsNullOrWhiteSpace(toKhai) ? "ToKhai" : toKhai);
        }

        private static bool IsAcceptedDeclaration(string? trangThai) =>
            !string.IsNullOrWhiteSpace(trangThai) &&
            AcceptedStatuses.Any(s => trangThai.Contains(s, StringComparison.OrdinalIgnoreCase));

        private static bool MatchesAny(string? text, string[] patterns) =>
            !string.IsNullOrWhiteSpace(text) &&
            patterns.Any(p => text.Contains(p, StringComparison.OrdinalIgnoreCase));

        private static string SanitizeToken(string? input)
        {
            if (string.IsNullOrWhiteSpace(input)) return "";
            var sb = new StringBuilder(input.Length);
            foreach (char c in input.Trim())
                sb.Append(char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_');
            return sb.ToString();
        }

        // ==================== SHEET BUILDERS ====================

        private static void WriteToKhaiSummarySheet(XLWorkbook wb, List<ToKhaiMainEntity> rows)
        {
            var ws = wb.Worksheets.Add("Tổng quát Tờ Khai");
            string[] headers = { "STT", "Mã giao dịch", "Tờ khai", "Kỳ tính thuế", "Loại tờ khai", "Lần nộp", "Lần bổ sung", "Ngày nộp", "Nơi nộp", "Trạng thái" };
            int[] widths = { 8, 22, 52, 16, 18, 12, 14, 15, 32, 48 };
            SetupHeader(ws, headers, widths, startRow: 2, freezeRow: 2);

            int r = 3;
            for (int i = 0; i < rows.Count; i++)
            {
                var item = rows[i];
                ws.Cell(r, 1).Value = i + 1;
                ws.Cell(r, 2).Value = item.MaGiaoDich;
                ws.Cell(r, 3).Value = item.ToKhai;
                ws.Cell(r, 4).Value = item.KyTinhThue;
                ws.Cell(r, 5).Value = item.LoaiToKhai;
                ws.Cell(r, 6).Value = item.LanNop;
                ws.Cell(r, 7).Value = item.LanBoSung;
                ws.Cell(r, 8).Value = item.NgayNop.ToString("dd/MM/yyyy");
                ws.Cell(r, 9).Value = item.NoiNop;
                ws.Cell(r, 10).Value = item.TrangThai;
                ApplyRowBorders(ws, r, headers.Length,
                    wrapCols: new[] { 2, 3, 5, 9, 10 },
                    centerCols: new[] { 1, 4, 5, 6, 7, 8 },
                    widths: widths);
                r++;
            }
        }

        private static void WriteGntSummarySheet(XLWorkbook wb, List<ParsedGiayNopTienItem> rows)
        {
            var ws = wb.Worksheets.Add("Tổng quát Giấy Nộp Tiền");
            string[] headers = { "STT", "Số tham chiếu/ Mã giao dịch", "Mã giao dịch DS chi tiết", "Lần nộp", "Số giấy nộp tiền", "Trạng thái", "Ngày lập GNT", "Ngày gửi GNT", "Ngày nộp thuế" };
            int[] widths = { 8, 28, 28, 12, 34, 28, 16, 16, 16 };
            SetupHeader(ws, headers, widths, startRow: 2, freezeRow: 2);

            int r = 3;
            for (int i = 0; i < rows.Count; i++)
            {
                var hdr = rows[i].XmlData.ChungTuHdr;
                var gnt = rows[i].GiayNopTien;
                ws.Cell(r, 1).Value = i + 1;
                ws.Cell(r, 2).Value = hdr.MaThamchieu;
                ws.Cell(r, 3).Value = gnt.MaGiaoDich;
                ws.Cell(r, 4).Value = string.IsNullOrWhiteSpace(gnt.LanNop) ? "0" : gnt.LanNop;
                ws.Cell(r, 5).Value = hdr.SoGnt;
                ws.Cell(r, 6).Value = gnt.TrangThai;
                ws.Cell(r, 7).Value = gnt.NgayLapGNT.ToString("dd/MM/yyyy");
                ws.Cell(r, 8).Value = FormatFlexibleDateOnly(gnt.NgayGuiGNT);
                ws.Cell(r, 9).Value = FormatFlexibleDateOnly(gnt.NgayNopThue);
                ApplyRowBorders(ws, r, headers.Length,
                    wrapCols: new[] { 2, 3, 5, 6 },
                    centerCols: new[] { 1, 4, 7, 8, 9 },
                    widths: widths);
                r++;
            }
        }

        private static void WriteGntDetailSheet(XLWorkbook wb, string userName, List<ParsedGiayNopTienItem> rows)
        {
            var ws = wb.Worksheets.Add("ChiTietGiayNopTien");
            string[] headers =
            {
                "STT", "Ngày lập", "Ngày gửi", "Ngày nộp", "Mã số thuế", "Tên NNT", "Tên cơ quan thu",
                "Số tờ khai / Số quyết định / Số thông báo", "Kỳ thuế / Ngày quyết định / Ngày thông báo",
                "Số tiền", "Loại tiền", "Mã chương", "Mã tiểu mục", "Nội dung các khoản nộp NSNN", "Trạng thái",
                "Mã hiệu chứng từ", "Số chứng từ ngân hàng", "Số tham chiếu", "Số giấy nộp tiền",
                "Hình thức nộp", "Ngân hàng", "Ghi chú", "Tên file Giấy nộp tiền"
            };
            int[] widths = { 8, 15, 15, 15, 16, 38, 36, 24, 24, 20, 12, 14, 14, 52, 24, 18, 22, 22, 28, 22, 38, 26, 60 };
            SetupHeader(ws, headers, widths, startRow: 2, freezeRow: 2, secondaryStartCol: 16);

            int r = 3;
            int stt = 0;
            foreach (var item in rows)
            {
                var hdr = item.XmlData.ChungTuHdr;
                var gnt = item.GiayNopTien;
                foreach (var ct in item.XmlData.RowCtiet)
                {
                    stt++;
                    ws.Cell(r, 1).Value = stt;
                    ws.Cell(r, 2).Value = gnt.NgayLapGNT.ToString("dd/MM/yyyy");
                    ws.Cell(r, 3).Value = FormatFlexibleDateOnly(gnt.NgayGuiGNT);
                    ws.Cell(r, 4).Value = FormatFlexibleDateOnly(gnt.NgayNopThue);
                    ws.Cell(r, 5).Value = hdr.MstNnop;
                    ws.Cell(r, 6).Value = hdr.TenNnop;
                    ws.Cell(r, 7).Value = hdr.TenCqthu;
                    ws.Cell(r, 8).Value = ct.SoTkTbQd;
                    ws.Cell(r, 9).Value = ct.KyThue;
                    ws.Cell(r, 10).Value = ct.TienPnop;
                    ws.Cell(r, 10).Style.NumberFormat.Format = "#,##0";
                    ws.Cell(r, 10).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                    ws.Cell(r, 11).Value = "VND";
                    ws.Cell(r, 12).Value = ct.MaChuong;
                    ws.Cell(r, 13).Value = ct.MaTieuMuc;
                    ws.Cell(r, 14).Value = ct.NdungNop;
                    ws.Cell(r, 15).Value = gnt.TrangThai;
                    ws.Cell(r, 16).Value = item.XmlData.MaHieuCtu;
                    ws.Cell(r, 17).Value = item.XmlData.SoCtu;
                    ws.Cell(r, 18).Value = hdr.MaThamchieu;
                    ws.Cell(r, 19).Value = hdr.SoGnt;
                    ws.Cell(r, 20).Value = gnt.HinhThucNop;
                    ws.Cell(r, 21).Value = hdr.TenNhangNop;
                    ws.Cell(r, 22).Value = ct.GhiChu;
                    ws.Cell(r, 23).Value = string.IsNullOrWhiteSpace(gnt.MaGiaoDich) ? "" : BuildGntExportFileName(userName, gnt, ".xml");
                    ApplyRowBorders(ws, r, headers.Length,
                        wrapCols: new[] { 6, 7, 8, 9, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23 },
                        centerCols: new[] { 1, 2, 3, 4, 5, 9, 11, 12, 13 },
                        widths: widths);
                    r++;
                }
            }
        }

        private static void Write01GtgtSheet(XLWorkbook wb, List<ToKhai01GtgtXmlData> rows)
        {
            var ws = wb.Worksheets.Add("ToKhai01GTGT");
            var headers = Get01GtgtHeaders();
            var widths = Build01GtgtWidths(headers.Length);
            SetupHeader(ws, headers, widths, startRow: 2, freezeRow: 2);

            int r = 3;
            foreach (var item in rows)
            {
                WriteDeclarationRow(ws, r, Get01GtgtRowValues(item), widths, metaCols: 5, centerCols: new[] { 2, 3, 4 });
                r++;
            }
        }

        private static void WriteReconcile01GtgtSheet(
            XLWorkbook wb, string userName, List<ToKhai01GtgtXmlData> declarations, List<ParsedGiayNopTienItem> gnts)
        {
            var ws = wb.Worksheets.Add("Đối_soát_01GTGT");
            var leftHeaders = Get01GtgtHeaders();
            var leftWidths = Build01GtgtWidths(leftHeaders.Length);
            SetupHeader(ws, leftHeaders, leftWidths, startRow: 1, freezeRow: 1, verticalTop: false, withAutoFilter: false);

            for (int i = 0; i < declarations.Count; i++)
            {
                WriteDeclarationRow(ws, i + 2, Get01GtgtRowValues(declarations[i]), leftWidths, metaCols: 5, centerCols: new[] { 2, 3, 4 });
            }

            AppendReconcileGntColumns(ws, userName, gnts, leftHeaders.Length + 2, "01_GTGT");
        }

        private static int[] Build01GtgtWidths(int length)
        {
            var widths = Enumerable.Repeat(22, length).ToArray();
            widths[0] = 38;
            widths[1] = 14;
            widths[2] = 12;
            widths[3] = 18;
            widths[4] = 34;
            if (length > 27) widths[27] = 30; // Chỉ tiêu 40b
            return widths;
        }

        private static void Write03TndnSheet(XLWorkbook wb, List<ToKhai03TndnXmlData> rows)
        {
            var ws = wb.Worksheets.Add("ToKhai03TNDN");
            var headers = Get03TndnHeaders();
            var widths = Build03TndnWidths(headers.Length);
            SetupHeader(ws, headers, widths, startRow: 2, freezeRow: 2);

            int r = 3;
            foreach (var item in rows)
            {
                WriteDeclarationRow(ws, r, Get03TndnRowValues(item), widths, metaCols: 6, centerCols: new[] { 2, 3, 4, 5 });
                r++;
            }
        }

        private static void WriteReconcile03TndnSheet(
            XLWorkbook wb, string userName, List<ToKhai03TndnXmlData> declarations, List<ParsedGiayNopTienItem> gnts)
        {
            var ws = wb.Worksheets.Add("Đối_soát_03TNDN");
            var leftHeaders = Get03TndnHeaders();
            var leftWidths = Build03TndnWidths(leftHeaders.Length);
            SetupHeader(ws, leftHeaders, leftWidths, startRow: 1, freezeRow: 1, verticalTop: false, withAutoFilter: false);

            for (int i = 0; i < declarations.Count; i++)
            {
                WriteDeclarationRow(ws, i + 2, Get03TndnRowValues(declarations[i]), leftWidths, metaCols: 6, centerCols: new[] { 2, 3, 4, 5 });
            }

            AppendReconcileGntColumns(ws, userName, gnts, leftHeaders.Length + 2, "03_TNDN");
        }

        private static int[] Build03TndnWidths(int length)
        {
            var widths = Enumerable.Repeat(24, length).ToArray();
            widths[0] = 46;
            widths[1] = 14;
            widths[2] = 12;
            widths[3] = 15;
            widths[4] = 16;
            widths[5] = 34;
            return widths;
        }

        private static void Write05KkTncnSheet(XLWorkbook wb, List<ToKhai05KkTncnXmlData> rows)
        {
            var ws = wb.Worksheets.Add("ToKhai05KKTNCN");
            string[] headers =
            {
                "Tên tờ khai", "Kỳ kê khai", "Lần nộp", "Ngày lập", "Ngày ký", "Loại tờ khai", "Trạng thái",
                "Chỉ tiêu 16 (Tổng số người lao động)", "Chỉ tiêu 17 (Cá nhân cư trú có hợp đồng lao động)",
                "Chỉ tiêu 18 (Tổng số cá nhân đã khấu trừ thuế)", "Chỉ tiêu 19 (Cá nhân cư trú đã khấu trừ thuế)",
                "Chỉ tiêu 20 (Cá nhân không cư trú đã khấu trừ thuế)", "Chỉ tiêu 21 (Tổng thu nhập chịu thuế (TNCT) trả cho cá nhân)",
                "Chỉ tiêu 22 (Cá nhân cư trú chịu thuế (TNCT) trả cho cá nhân)", "Chỉ tiêu 23 (Cá nhân không cư trú chịu thuế (TNCT) trả cho cá nhân)",
                "Chỉ tiêu 24 (Tổng thu nhập chịu thuế từ tiền phí mua bảo hiểm nhân thọ, bảo hiểm không bắt buộc khác của doanh nghiệp bảo hiểm không thành lập tại Việt Nam cho người lao động)",
                "Chỉ tiêu 25 (Trong đó tổng thu nhập chịu thuế được miễn theo quy định của Hợp đồng dầu khí)",
                "Chỉ tiêu 26 (Tổng thu nhập chịu thuế trả cho cá nhân thuộc diện phải khấu trừ thuế)",
                "Chỉ tiêu 27 (Cá nhân cư trú chịu thuế trả cho cá nhân thuộc diện phải khấu trừ thuế)",
                "Chỉ tiêu 28 (Cá nhân không cư trú chịu thuế trả cho cá nhân thuộc diện phải khấu trừ thuế)",
                "Chỉ tiêu 29 (Tổng số thuế thu nhập cá nhân đã khấu trừ)", "Chỉ tiêu 30 (Cá nhân cư trú)", "Chỉ tiêu 31 (Cá nhân không cư trú)",
                "Chỉ tiêu 32 (Tổng số thuế thu nhập cá nhân đã khấu trừ trên tiền phí mua bảo hiểm nhân thọ, bảo hiểm không bắt buộc khác của doanh nghiệp bảo hiểm không thành lập tại Việt Nam cho người lao động)"
            };
            var widths = Enumerable.Repeat(24, headers.Length).ToArray();
            widths[0] = 42; widths[1] = 14; widths[2] = 12; widths[3] = 15; widths[4] = 15; widths[5] = 16; widths[6] = 34;
            widths[15] = 32; widths[23] = 32;
            SetupHeader(ws, headers, widths, startRow: 2, freezeRow: 2);

            int r = 3;
            foreach (var item in rows)
            {
                var vals = new List<string>(headers.Length)
                {
                    item.Header.TenTKhai,
                    item.Header.KyTinhThue,
                    item.Header.LanNop.ToString(CultureInfo.InvariantCulture),
                    item.Header.NgayLapTKhai,
                    item.Header.NgayKy,
                    item.Header.LoaiTKhai,
                    item.Header.TrangThai
                };
                for (int ct = 16; ct <= 32; ct++)
                    vals.Add(item.ChiTieu.GetValueOrDefault($"ct{ct}", ""));
                WriteDeclarationRow(ws, r, vals.ToArray(), widths, metaCols: 7, centerCols: new[] { 2, 3, 4, 5, 6 });
                r++;
            }
        }

        private static void Write05QttTncnSheet(XLWorkbook wb, List<ToKhai05QttTncnXmlData> rows)
        {
            var ws = wb.Worksheets.Add("ToKhai05QTTTNCN");
            var headers = Get05QttHeaders();
            var widths = Build05QttWidths(headers.Length);
            SetupHeader(ws, headers, widths, startRow: 2, freezeRow: 2);

            int r = 3;
            foreach (var item in rows)
            {
                WriteDeclarationRow(ws, r, Get05QttRowValues(item), widths, metaCols: 7, centerCols: new[] { 2, 3, 4, 5, 6 });
                r++;
            }
        }

        private static void WriteReconcile05QttSheet(
            XLWorkbook wb, string userName, List<ToKhai05QttTncnXmlData> declarations, List<ParsedGiayNopTienItem> gnts)
        {
            var ws = wb.Worksheets.Add("Đối_soát_05QTT_TNCN");
            var leftHeaders = Get05QttHeaders();
            var leftWidths = Build05QttWidths(leftHeaders.Length);
            SetupHeader(ws, leftHeaders, leftWidths, startRow: 1, freezeRow: 1, verticalTop: false, withAutoFilter: false);

            for (int i = 0; i < declarations.Count; i++)
            {
                WriteDeclarationRow(ws, i + 2, Get05QttRowValues(declarations[i]), leftWidths, metaCols: 7, centerCols: new[] { 2, 3, 4, 5, 6 });
            }

            AppendReconcileGntColumns(ws, userName, gnts, leftHeaders.Length + 2, "05_QTT");
        }

        private static int[] Build05QttWidths(int length)
        {
            var widths = Enumerable.Repeat(24, length).ToArray();
            widths[0] = 42;
            widths[1] = 14;
            widths[2] = 12;
            widths[3] = 15;
            widths[4] = 15;
            widths[5] = 16;
            widths[6] = 34;
            return widths;
        }

        private static void WriteGntHeaderSheet(XLWorkbook wb, string userName, List<ParsedGiayNopTienItem> rows)
        {
            var ws = wb.Worksheets.Add("GiayNopTien");
            string[] headers =
            {
                "STT", "Ngày lập", "Ngày gửi", "Ngày nộp", "Mã số thuế", "Tên NNT", "Tên cơ quan thu",
                "Số tiền", "Loại tiền", "Trạng thái", "Mã hiệu chứng từ", "Số chứng từ ngân hàng",
                "Số tham chiếu", "Số giấy nộp tiền", "Hình thức nộp", "Ngân hàng", "Tên file giấy nộp tiền"
            };
            int[] widths = { 8, 15, 15, 15, 16, 38, 36, 20, 12, 24, 16, 20, 20, 30, 22, 38, 60 };
            SetupHeader(ws, headers, widths, startRow: 2, freezeRow: 2, secondaryStartCol: 11);

            int r = 3;
            for (int i = 0; i < rows.Count; i++)
            {
                var hdr = rows[i].XmlData.ChungTuHdr;
                var gnt = rows[i].GiayNopTien;
                ws.Cell(r, 1).Value = i + 1;
                ws.Cell(r, 2).Value = gnt.NgayLapGNT.ToString("dd/MM/yyyy");
                ws.Cell(r, 3).Value = FormatFlexibleDateOnly(gnt.NgayGuiGNT);
                ws.Cell(r, 4).Value = FormatFlexibleDateOnly(gnt.NgayNopThue);
                ws.Cell(r, 5).Value = hdr.MstNnop;
                ws.Cell(r, 6).Value = hdr.TenNnop;
                ws.Cell(r, 7).Value = hdr.TenCqthu;
                ws.Cell(r, 8).Value = hdr.TongTien;
                ws.Cell(r, 8).Style.NumberFormat.Format = "#,##0";
                ws.Cell(r, 8).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                ws.Cell(r, 9).Value = hdr.MaNguyente;
                ws.Cell(r, 10).Value = gnt.TrangThai;
                ws.Cell(r, 11).Value = rows[i].XmlData.MaHieuCtu;
                ws.Cell(r, 12).Value = rows[i].XmlData.SoCtu;
                ws.Cell(r, 13).Value = hdr.MaThamchieu;
                ws.Cell(r, 14).Value = hdr.SoGnt;
                ws.Cell(r, 15).Value = gnt.HinhThucNop;
                ws.Cell(r, 16).Value = hdr.TenNhangNop;
                ws.Cell(r, 17).Value = string.IsNullOrWhiteSpace(gnt.MaGiaoDich) ? "" : BuildGntExportFileName(userName, gnt, ".xml");
                ApplyRowBorders(ws, r, headers.Length,
                    wrapCols: new[] { 6, 7, 10, 11, 12, 13, 14, 15, 16, 17 },
                    centerCols: new[] { 1, 2, 3, 4, 5, 9 },
                    widths: widths);
                r++;
            }
        }

        private static void WritePeriodReconciliationSummarySheet(
            XLWorkbook wb,
            List<ToKhai01GtgtXmlData> gtgt,
            List<ToKhai03TndnXmlData> tndn,
            List<ToKhai05QttTncnXmlData> qtt,
            List<ParsedGiayNopTienItem> successfulGnts)
        {
            var summaryRows = BuildPeriodReconciliationRows(gtgt, tndn, qtt, successfulGnts);
            var ws = wb.Worksheets.Add("Đối_soát_tổng_hợp_kỳ");
            string[] headers =
            {
                "STT", "Sắc thuế / Nhóm tờ khai", "Kỳ tính thuế",
                "Phải nộp theo Tờ khai (VND)", "Đã nộp theo Giấy nộp tiền (VND)",
                "Chênh lệch (Phải nộp - Đã nộp)", "Trạng thái đối soát"
            };
            int[] widths = { 8, 28, 18, 28, 28, 28, 26 };
            SetupHeader(ws, headers, widths, startRow: 2, freezeRow: 2);

            int r = 3;
            for (int i = 0; i < summaryRows.Count; i++)
            {
                var row = summaryRows[i];
                ws.Cell(r, 1).Value = i + 1;
                ws.Cell(r, 2).Value = row.TaxGroup;
                ws.Cell(r, 3).Value = row.KyTinhThue;
                ws.Cell(r, 4).Value = row.TaxPayableFromDeclaration;
                ws.Cell(r, 5).Value = row.TaxPaidFromGnt;
                ws.Cell(r, 6).Value = row.Difference;
                ws.Cell(r, 7).Value = row.Status;
                for (int c = 4; c <= 6; c++)
                {
                    ws.Cell(r, c).Style.NumberFormat.Format = "#,##0";
                    ws.Cell(r, c).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                }
                ApplyRowBorders(ws, r, headers.Length,
                    wrapCols: new[] { 2, 7 },
                    centerCols: new[] { 1, 3, 7 },
                    widths: widths);

                var statusCell = ws.Cell(r, 7);
                statusCell.Style.Font.Bold = true;
                if (row.Difference == 0)
                {
                    statusCell.Style.Fill.BackgroundColor = XLColor.FromHtml("#E2EFDA");
                    statusCell.Style.Font.FontColor = XLColor.FromHtml("#047857");
                }
                else if (row.Difference > 0)
                {
                    statusCell.Style.Fill.BackgroundColor = XLColor.FromHtml("#FCE4D6");
                    statusCell.Style.Font.FontColor = XLColor.FromHtml("#B91C1C");
                }
                else
                {
                    statusCell.Style.Fill.BackgroundColor = XLColor.FromHtml("#FFF2CC");
                    statusCell.Style.Font.FontColor = XLColor.FromHtml("#B45309");
                }
                r++;
            }
        }

        public static List<TaxReconciliationSummaryRow> BuildPeriodReconciliationRows(
            List<ToKhai01GtgtXmlData> gtgt,
            List<ToKhai03TndnXmlData> tndn,
            List<ToKhai05QttTncnXmlData> qtt,
            List<ParsedGiayNopTienItem> successfulGnts)
        {
            var payableByKey = new Dictionary<(string Group, string Period), decimal>();

            foreach (var g in gtgt.GroupBy(x => NormalizePeriodKey(x.Header.KyTinhThue)))
            {
                var latest = g.OrderByDescending(x => x.Header.LanNop).First();
                payableByKey[("01_GTGT", g.Key)] = TaxXmlParserService.ParseDecimal(latest.ChiTieu.GetValueOrDefault("ct40"));
            }

            foreach (var g in tndn.GroupBy(x => NormalizePeriodKey(x.Header.KyTinhThue)))
            {
                var latest = g.OrderByDescending(x => x.Header.LanNop).First();
                payableByKey[("03_TNDN", g.Key)] = TaxXmlParserService.ParseDecimal(latest.ChiTieu.GetValueOrDefault("ctI"));
            }

            foreach (var g in qtt.GroupBy(x => NormalizePeriodKey(x.Header.KyTinhThue)))
            {
                var latest = g.OrderByDescending(x => x.Header.LanNop).First();
                payableByKey[("05_QTT", g.Key)] = TaxXmlParserService.ParseDecimal(latest.NVuQToanThay.GetValueOrDefault("ct40"));
            }

            var paidByKey = new Dictionary<(string Group, string Period), decimal>();
            foreach (var gnt in successfulGnts)
            {
                foreach (var ct in gnt.XmlData.RowCtiet)
                {
                    if (!TieuMucToGroup.TryGetValue(ct.MaTieuMuc.Trim(), out string? group)) continue;
                    string period = NormalizePeriodKey(ct.KyThue);
                    var key = (group, period);
                    paidByKey[key] = paidByKey.GetValueOrDefault(key) + ct.TienPnop;
                }
            }

            var allKeys = payableByKey.Keys.Union(paidByKey.Keys)
                .OrderBy(k => k.Group, StringComparer.OrdinalIgnoreCase)
                .ThenBy(k => k.Period, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var rows = new List<TaxReconciliationSummaryRow>(allKeys.Count);
            foreach (var key in allKeys)
            {
                decimal payable = payableByKey.GetValueOrDefault(key);
                decimal paid = paidByKey.GetValueOrDefault(key);
                decimal diff = payable - paid;
                string status = diff == 0 ? "Khớp" : diff > 0 ? "Còn phải nộp" : "Nộp thừa / Chờ kiểm tra";
                rows.Add(new TaxReconciliationSummaryRow
                {
                    TaxGroup = key.Group,
                    KyTinhThue = key.Period,
                    TaxPayableFromDeclaration = payable,
                    TaxPaidFromGnt = paid,
                    Status = status
                });
            }
            return rows;
        }

        private static string NormalizePeriodKey(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = raw.Trim().ToUpperInvariant();
            // Strip leading M/Q/Y prefixes only if formatted as e.g. M01/2025 -> 01/2025, keep Q1/2025
            if (s.Length > 1 && (s[0] == 'M' || s[0] == 'Y') && char.IsDigit(s[1]))
                s = s[1..];
            return s;
        }

        private static void AppendReconcileGntColumns(
            IXLWorksheet ws, string userName, List<ParsedGiayNopTienItem> gnts, int startCol, string taxGroup)
        {
            string[] rightHeaders =
            {
                "STT", "Số tiền", "Loại tiền", "Ngày lập", "Ngày gửi", "Ngày nộp", "Mã số thuế", "Tên NNT", "Tên cơ quan thu",
                "Số tờ khai / Số quyết định / Số thông báo", "Kỳ thuế / Ngày quyết định / Ngày thông báo", "Mã chương", "Mã tiểu mục",
                "Nội dung các khoản nộp NSNN", "Trạng thái", "Mã hiệu chứng từ", "Số chứng từ ngân hàng", "Số tham chiếu",
                "Số giấy nộp tiền", "Hình thức nộp", "Ngân hàng", "Ghi chú", "Tên file Giấy nộp tiền"
            };
            int[] rightWidths = { 8, 16, 16, 16, 16, 16, 16, 40, 40, 20, 24, 14, 14, 60, 22, 18, 20, 22, 28, 24, 40, 24, 64 };

            for (int i = 0; i < rightHeaders.Length; i++)
            {
                int col = startCol + i;
                ws.Column(col).Width = rightWidths[i];
                var cell = ws.Cell(1, col);
                cell.Value = rightHeaders[i];
                StyleHeaderCell(cell, i + 1 >= 16 ? "FFD9E1F2" : "FF9BC2E6", verticalTop: false);
            }
            double rightHeaderHeight = CalculateHeaderRowHeight(rightHeaders, rightWidths, 40);
            ws.Row(1).Height = Math.Max(ws.Row(1).Height, rightHeaderHeight);

            int r = 2;
            int stt = 0;
            int[] centerRel = { 0, 2, 3, 4, 5, 6, 10, 11, 12 };
            foreach (var item in gnts)
            {
                var hdr = item.XmlData.ChungTuHdr;
                var gnt = item.GiayNopTien;
                foreach (var ct in item.XmlData.RowCtiet)
                {
                    if (!TieuMucToGroup.TryGetValue(ct.MaTieuMuc.Trim(), out string? grp) || grp != taxGroup)
                        continue;

                    stt++;
                    object[] vals =
                    {
                        stt, ct.TienPnop, "VND",
                        gnt.NgayLapGNT.ToString("dd/MM/yyyy"),
                        FormatFlexibleDateOnly(gnt.NgayGuiGNT),
                        FormatFlexibleDateOnly(gnt.NgayNopThue),
                        hdr.MstNnop, hdr.TenNnop, hdr.TenCqthu, ct.SoTkTbQd, ct.KyThue,
                        ct.MaChuong, ct.MaTieuMuc, ct.NdungNop, gnt.TrangThai,
                        item.XmlData.MaHieuCtu, item.XmlData.SoCtu, hdr.MaThamchieu, hdr.SoGnt,
                        gnt.HinhThucNop, hdr.TenNhangNop, ct.GhiChu,
                        string.IsNullOrWhiteSpace(gnt.MaGiaoDich) ? "" : BuildGntExportFileName(userName, gnt, ".xml")
                    };

                    int maxLines = 1;
                    for (int i = 0; i < vals.Length; i++)
                    {
                        var cell = ws.Cell(r, startCol + i);
                        if (vals[i] is decimal dec) cell.Value = dec;
                        else if (vals[i] is int num) cell.Value = num;
                        else cell.Value = vals[i]?.ToString() ?? "";

                        cell.Style.Font.FontName = "Times New Roman";
                        cell.Style.Font.FontSize = 11;
                        if (i == 1)
                        {
                            cell.Style.NumberFormat.Format = "#,##0";
                            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                        }
                        else if (Array.IndexOf(centerRel, i) >= 0)
                        {
                            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                        }
                        cell.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                        cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                        cell.Style.Alignment.WrapText = true;
                        maxLines = Math.Max(maxLines, EstimateWrappedLines(vals[i]?.ToString(), rightWidths[i], isBold: false));
                    }
                    double neededH = Math.Clamp(maxLines * 15.0 + 8, 28, 120);
                    ws.Row(r).Height = Math.Max(ws.Row(r).Height, neededH);
                    r++;
                }
            }
        }

        private static string[] Get01GtgtHeaders() => new[]
        {
            "Tên tờ khai", "Kỳ kê khai", "Lần nộp", "Tiểu mục hoạch toán", "Trạng thái",
            "Chỉ tiêu 22 (Thuế giá trị gia tăng còn được khấu trừ kỳ trước chuyển sang)",
            "Chỉ tiêu 23 (Giá trị hàng hóa, dịch vụ mua vào)",
            "Chỉ tiêu 24 (Thuế giá trị gia tăng của hàng hóa, dịch vụ mua vào)",
            "Chỉ tiêu 23a (Giá trị hàng hóa, dịch vụ nhập khẩu)",
            "Chỉ tiêu 24a (Thuế giá trị gia tăng của hàng hóa, dịch vụ nhập khẩu)",
            "Chỉ tiêu 25 (Thuế giá trị gia tăng của hàng hóa, dịch vụ mua vào được khấu trừ kỳ này)",
            "Chỉ tiêu 26 (Hàng hóa, dịch vụ bán ra không chịu thuế giá trị gia tăng)",
            "Chỉ tiêu 27 (Giá trị hàng hóa, dịch vụ bán ra chịu thuế giá trị gia tăng)",
            "Chỉ tiêu 28 (Thuế giá trị gia tăng của hàng hóa, dịch vụ bán ra)",
            "Chỉ tiêu 29 (Giá trị hàng hóa, dịch vụ bán ra chịu thuế suất 0%)",
            "Chỉ tiêu 30 (Giá trị hàng hóa, dịch vụ bán ra chịu thuế suất 5%)",
            "Chỉ tiêu 31 (Thuế giá trị gia tăng của hàng hóa, dịch vụ bán ra chịu thuế suất 5% )",
            "Chỉ tiêu 32 (Giá trị hàng hóa, dịch vụ bán ra chịu thuế suất 10%)",
            "Chỉ tiêu 33 (Thuế giá trị gia tăng của hàng hóa, dịch vụ bán ra chịu thuế suất 10%)",
            "Chỉ tiêu 32a (Giá trị hàng hóa, dịch vụ bán ra không tính thuế)",
            "Chỉ tiêu 34 (Tổng doanh thu hàng hóa, dịch vụ bán ra)",
            "Chỉ tiêu 35 (Tổng thuế giá trị gia tăng của hàng hóa, dịch vụ bán ra)",
            "Chỉ tiêu 36 (Thuế giá trị gia tăng phát sinh trong kỳ)",
            "Chỉ tiêu 37 (Điều chỉnh giảm thuế giá trị gia tăng còn được khấu trừ của các kỳ trước)",
            "Chỉ tiêu 38 (Điều chỉnh tăng thuế giá trị gia tăng còn được khấu trừ của các kỳ trước)",
            "Chỉ tiêu 39a (Thuế giá trị gia tăng nhận bàn giao được khấu trừ trong kỳ)",
            "Chỉ tiêu 40a (Thuế giá trị gia tăng phải nộp của hoạt động sản xuất kinh doanh trong kỳ )",
            "Chỉ tiêu 40b (Thuế giá trị gia tăng mua vào của dự án đầu tư được bù trừ với thuế GTGT còn phải nộp của hoạt động sản xuất kinh doanh cùng kỳ tính thuế)",
            "Chỉ tiêu 40 (Thuế giá trị gia tăng còn phải nộp trong kỳ )",
            "Chỉ tiêu 41 (Thuế giá trị gia tăng chưa khấu trừ hết kỳ này )",
            "Chỉ tiêu 42 (Thuế giá trị gia tăng đề nghị hoàn)",
            "Chỉ tiêu 43 (Thuế giá trị gia tăng còn được khấu trừ chuyển kỳ sau)"
        };

        private static string[] Get01GtgtRowValues(ToKhai01GtgtXmlData item)
        {
            string Ct(string k) => item.ChiTieu.GetValueOrDefault(k, "");
            return new[]
            {
                item.Header.TenTKhai, item.Header.KyTinhThue, item.Header.LanNop.ToString(CultureInfo.InvariantCulture),
                item.TieuMucHachToan, item.Header.TrangThai,
                Ct("ct22"), Ct("ct23"), Ct("ct24"), Ct("ct23a"), Ct("ct24a"), Ct("ct25"),
                Ct("ct26"), Ct("ct27"), Ct("ct28"), Ct("ct29"), Ct("ct30"), Ct("ct31"),
                Ct("ct32"), Ct("ct33"), Ct("ct32a"), Ct("ct34"), Ct("ct35"), Ct("ct36"),
                Ct("ct37"), Ct("ct38"), Ct("ct39a"), Ct("ct40a"), Ct("ct40b"), Ct("ct40"),
                Ct("ct41"), Ct("ct42"), Ct("ct43")
            };
        }

        private static string[] Get03TndnHeaders() => new[]
        {
            "Tên tờ khai", "Kỳ kê khai", "Lần nộp", "Ngày lập", "Loại tờ khai", "Trạng thái",
            "Chỉ tiêu A1 (Tổng lợi nhuận kế toán trước thuế thu nhập doanh nghiệp)",
            "Chỉ tiêu B1 (Điều chỉnh tăng tổng lợi nhuận trước thuế thu nhập doanh nghiệp)",
            "Chỉ tiêu B2 (Các khoản điều chỉnh tăng doanh thu)",
            "Chỉ tiêu B3 (Chi phí của phần doanh thu điều chỉnh giảm)",
            "Chỉ tiêu B4 (Các khoản chi không được trừ khi xác định thu nhập chịu thuế)",
            "Chỉ tiêu B5 (Thuế thu nhập đã nộp cho phần thu nhập nhận được ở nước ngoài)",
            "Chỉ tiêu B6 (Điều chỉnh tăng lợi nhuận do xác định giá thị trường đối với giao dịch liên kết)",
            "Chỉ tiêu B7 (Các khoản điều chỉnh làm tăng lợi nhuận trước thuế khác)",
            "Chỉ tiêu B8 (Điều chỉnh giảm tổng lợi nhuận trước thuế thu nhập doanh nghiệp)",
            "Chỉ tiêu B9 (Giảm trừ các khoản doanh thu đã tính thuế năm trước)",
            "Chỉ tiêu B10 (Chi phí của phần doanh thu điều chỉnh tăng )",
            "Chỉ tiêu B11 (Chi phí lãi vay không được trừ kỳ trước được chuyển sang kỳ này của doanh nghiệp có giao dịch liên kết)",
            "Chỉ tiêu B12 (Các khoản điều chỉnh làm giảm lợi nhuận trước thuế khác)",
            "Chỉ tiêu B13 (Tổng thu nhập chịu thuế)",
            "Chỉ tiêu B14 (Thu nhập chịu thuế từ hoạt động sản xuất kinh doanh)",
            "Chỉ tiêu B15 (Thu nhập chịu thuế từ hoạt động chuyển nhượng BĐS)",
            "Chỉ tiêu C1 (Thu nhập chịu thuế)",
            "Chỉ tiêu C2 (Thu nhập miễn thuế)",
            "Chỉ tiêu C3 (Chuyển lỗ và bù trừ lãi, lỗ)",
            "Chỉ tiêu C3a (+ Lỗ từ hoạt động SXKD được chuyển trong kỳ)",
            "Chỉ tiêu C3b (+ Lỗ từ chuyển nhượng BĐS được bù trừ với lãi của hoạt động SXKD)",
            "Chỉ tiêu C4 (Thu nhập tính thuế (TNTT) (C4=C1-C2-C3))",
            "Chỉ tiêu C5 (Trích lập quỹ khoa học công nghệ (nếu có))",
            "Chỉ tiêu C6 (TNTT sau khi đã trích lập quỹ khoa học công nghệ (C6=C4-C5=C7+C8))",
            "Chỉ tiêu C7 (+ Thu nhập tính thuế áp dụng thuế suất 20%)",
            "Chỉ tiêu C8 (+ Thu nhập tính thuế tính theo thuế suất không ưu đãi khác)",
            "Chỉ tiêu C8a (+ Thuế suất không ưu đãi khác (%))",
            "Chỉ tiêu C9 (Thuế TNDN từ hoạt động SXKD tính theo thuế suất không ưu đãi(C9 =(C7 x 20%) + (C8 x C8a)))",
            "Chỉ tiêu C10 (Thuế TNDN được ưu đãi theo Luật thuế TNDN(C10 = C11 + C12 + C13))",
            "Chỉ tiêu C11 (+ Thuế TNDN chênh lệch do áp dụng mức thuế suất ưu đãi)",
            "Chỉ tiêu C12 (+ Thuế TNDN được miễn trong kỳ)",
            "Chỉ tiêu C13 (+ Thuế TNDN được giảm trong kỳ)",
            "Chỉ tiêu C14 (Thuế TNDN được miễn, giảm theo Hiệp định thuế)",
            "Chỉ tiêu C15 (Thuế TNDN được miễn, giảm theo từng thời kỳ)",
            "Chỉ tiêu C16 (Thuế thu nhập đã nộp ở nước ngoài được trừ trong kỳ tính thuế)",
            "Chỉ tiêu C17 (Thuế TNDN phải nộp của hoạt động sản xuất kinh doanh(C17=C9-C10-C14-C15-C16))",
            "Chỉ tiêu D1 (Thu nhập chịu thuế (D1 = B15))",
            "Chỉ tiêu D2 (Lỗ từ hoạt động chuyển nhượng BĐS được chuyển trong kỳ )",
            "Chỉ tiêu D3 (Thu nhập tính thuế (D3=D1-D2))",
            "Chỉ tiêu D4 (Trích lập quỹ khoa học công nghệ (nếu có))",
            "Chỉ tiêu D5 (TNTT sau khi đã trích lập quỹ khoa học công nghệ (D5=D3-D4))",
            "Chỉ tiêu D6 (Thuế TNDN phải nộp của hoạt động chuyển nhượng BĐS trong kỳ)",
            "Chỉ tiêu D7 (Thuế TNDN chênh lệch do áp dụng mức thuế suất ưu đãi đối với thu nhập từ thực hiện dự án đầu tư - kinh doanh nhà ở xã hội để bán, cho thuê, cho thuê mua)",
            "Chỉ tiêu D8 (Thuế TNDN của hoạt động chuyển nhượng BĐS còn phải nộp kỳ này (D8=D6-D7))",
            "Chỉ tiêu E (Số thuế TNDN phải nộp quyết toán trong kỳ (E=E1+E2+E5))",
            "Chỉ tiêu E1 (Thuế TNDN của hoạt động sản xuất kinh doanh )",
            "Chỉ tiêu E2 (Thuế TNDN từ hoạt động chuyển nhượng bất động sản (E2=E3+E4))",
            "Chỉ tiêu E3 (Thuế TNDN từ hoạt động chuyển nhượng bất động sản)",
            "Chỉ tiêu E4 (Thuế TNDN từ hoạt động chuyển nhượng cơ sở hạ tầng, nhà có thu tiền theo tiến độ)",
            "Chỉ tiêu E5 (Thuế TNDN phải nộp khác (nếu có))",
            "Chỉ tiêu E6 (Trong đó thuế TNDN từ xử lý Quỹ phát triển khoa học công nghệ)",
            "Chỉ tiêu G (Số thuế TNDN đã tạm nộp (G=G1+G2+G3+G4+G5))",
            "Chỉ tiêu G1 (Thuế TNDN nộp thừa kỳ trước chuyển sang kỳ này)",
            "Chỉ tiêu G2 (Thuế TNDN đã tạm nộp trong năm)",
            "Chỉ tiêu G3 (Thuế TNDN nộp thừa kỳ trước chuyển sang kỳ này của hoạt động chuyển nhượng BĐS)",
            "Chỉ tiêu G4 (Thuế TNDN đã tạm nộp trong năm của hoạt động chuyển nhượng BĐS)",
            "Chỉ tiêu G5 (Thuế TNDN đã tạm nộp các kỳ trước và trong năm quyết toán của hoạt động chuyển nhượng cơ sở hạ tầng, nhà có thu tiền theo tiến độ)",
            "Chỉ tiêu H1 (Chênh lệch giữa số thuế phải nộp và số thuế đã tạm nộp trong năm của hoạt động sản xuất kinh doanh (H1=E1+E5-G2))",
            "Chỉ tiêu H2 (Chênh lệch giữa số thuế phải nộp và số thuế đã tạm nộp trong năm của hoạt động chuyển nhượng BĐS (H2=E3-G4))",
            "Chỉ tiêu H3 (Chênh lệch giữa số thuế phải nộp và số thuế đã tạm nộp của hoạt động chuyển nhượng cơ sở hạ tầng, nhà có thu tiền theo tiến độ (H3=E4-G5))",
            "Chỉ tiêu I (Số thuế TNDN còn phải nộp đến thời hạn nộp hồ sơ khai quyết toán thuế (I=E-G=I1+I2))",
            "Chỉ tiêu I1 (Thuế TNDN còn phải nộp của hoạt động sản xuất kinh doanh)",
            "Chỉ tiêu I2 (Thuế TNDN còn phải nộp của hoạt động chuyển nhượng BĐS)"
        };

        private static string[] Get03TndnRowValues(ToKhai03TndnXmlData item)
        {
            string Ct(string k) => item.ChiTieu.GetValueOrDefault(k, "");
            return new[]
            {
                item.Header.TenTKhai, item.Header.KyTinhThue, item.Header.LanNop.ToString(CultureInfo.InvariantCulture),
                item.Header.NgayLapTKhai, item.Header.LoaiTKhai, item.Header.TrangThai,
                Ct("ctA1"), Ct("ctB1"), Ct("ctB2"), Ct("ctB3"), Ct("ctB4"), Ct("ctB5"), Ct("ctB6"),
                Ct("ctB7"), Ct("ctB8"), Ct("ctB9"), Ct("ctB10"), Ct("ctB11"), Ct("ctB12"),
                Ct("ctB13"), Ct("ctB14"), Ct("ctB15"), Ct("ctC1"), Ct("ctC2"), Ct("ctC3"),
                Ct("ctC3a"), Ct("ctC3b"), Ct("ctC4"), Ct("ctC5"), Ct("ctC6"), Ct("ctC7"),
                Ct("ctC8"), Ct("ctC8a"), Ct("ctC9"), Ct("ctC10"), Ct("ctC11"), Ct("ctC12"),
                Ct("ctC13"), Ct("ctC14"), Ct("ctC15"), Ct("ctC16"), Ct("ctC17"), Ct("ctD1"),
                Ct("ctD2"), Ct("ctD3"), Ct("ctD4"), Ct("ctD5"), Ct("ctD6"), Ct("ctD7"),
                Ct("ctD8"), Ct("ctE"), Ct("ctE1"), Ct("ctE2"), Ct("ctE3"), Ct("ctE4"),
                Ct("ctE5"), Ct("ctE6"), Ct("ctG"), Ct("ctG1"), Ct("ctG2"), Ct("ctG3"),
                Ct("ctG4"), Ct("ctG5"), Ct("ctH1"), Ct("ctH2"), Ct("ctH3"), Ct("ctI"),
                Ct("ctI1"), Ct("ctI2")
            };
        }

        private static string[] Get05QttHeaders() => new[]
        {
            "Tên tờ khai", "Kỳ kê khai", "Lần nộp", "Ngày lập", "Ngày ký", "Loại tờ khai", "Trạng thái",
            "Chỉ tiêu 16 (Tổng số người lao động)",
            "Chỉ tiêu 17 (Cá nhân cư trú có hợp đồng lao động )",
            "Chỉ tiêu 18 (Tổng số cá nhân đã khấu trừ thuế [18]=[19]+[20])",
            "Chỉ tiêu 19 (Cá nhân cư trú)",
            "Chỉ tiêu 20 (Cá nhân không cư trú)",
            "Chỉ tiêu 21 (Tổng số cá nhân thuộc diện được miễn, giảm thuế theo Hiệp định tránh đánh thuế hai lần)",
            "Chỉ tiêu 22 (Tổng số cá nhân giảm trừ gia cảnh)",
            "Chỉ tiêu 23 (Tổng thu nhập chịu thuế trả cho cá nhân [23]=[24]+[25])",
            "Chỉ tiêu 24 (Cá nhân cư trú)",
            "Chỉ tiêu 25 (Cá nhân không cư trú)",
            "Chỉ tiêu 26 (Trong đó: Tổng thu nhập chịu thuế từ tiền phí mua bảo hiểm nhân thọ, bảo hiểm không bắt buộc khác của doanh nghiệp bảo hiểm không thành lập tại Việt Nam cho người lao động)",
            "Chỉ tiêu 27 (Trong đó tổng thu nhập chịu thuế được miễn theo quy định của Hợp đồng dầu khí)",
            "Chỉ tiêu 28 (Tổng thu nhập chịu thuế trả cho cá nhân thuộc diện phải khấu trừ thuế [28]=[29]+[30])",
            "Chỉ tiêu 29 (Cá nhân cư trú)",
            "Chỉ tiêu 30 (Cá nhân không cư trú)",
            "Chỉ tiêu 31 (Tổng số thuế thu nhập cá nhân đã khấu trừ [31]=[32]+[33])",
            "Chỉ tiêu 32 (Cá nhân cư trú)",
            "Chỉ tiêu 33 (Cá nhân không cư trú)",
            "Chỉ tiêu 34 (Trong đó: Tổng số thuế thu nhập cá nhân đã khấu trừ trên tiền phí mua bảo hiểm nhân thọ, bảo hiểm không bắt buộc khác của doanh nghiệp bảo hiểm không thành lập tại Việt Nam cho người lao động)",
            "Chỉ tiêu 35 (Tổng số cá nhân uỷ quyền cho tổ chức, cá nhân trả thu nhập quyết toán thay)",
            "Chỉ tiêu 36 (Tổng số thuế thu nhập cá nhân đã khấu trừ)",
            "Chỉ tiêu 37 (Trong đó: Số thuế thu nhập cá nhân đã khấu trừ tại tổ chức trước khi điều chuyển (trường hợp có đánh dấu vào chỉ tiêu [04]))",
            "Chỉ tiêu 38 (Tổng số thuế thu nhập cá nhân phải nộp)",
            "Chỉ tiêu 39 (Tổng số thuế thu nhập cá nhân được miễn do cá nhân có số thuế còn phải nộp sau ủy quyền quyết toán từ 50.000 đồng trở xuống)",
            "Chỉ tiêu 40 (Tổng số thuế thu nhập cá nhân còn phải nộp)",
            "Chỉ tiêu 41 (Tổng số thuế thu nhập cá nhân đã nộp thừa)"
        };

        private static string[] Get05QttRowValues(ToKhai05QttTncnXmlData item)
        {
            var list = new List<string>(33)
            {
                item.Header.TenTKhai, item.Header.KyTinhThue, item.Header.LanNop.ToString(CultureInfo.InvariantCulture),
                item.NgayLapDisplay, item.Header.NgayKy, item.Header.LoaiTKhai, item.Header.TrangThai
            };
            for (int i = 16; i <= 34; i++) list.Add(item.NVuKhauTruThue.GetValueOrDefault($"ct{i}", ""));
            for (int i = 35; i <= 41; i++) list.Add(item.NVuQToanThay.GetValueOrDefault($"ct{i}", ""));
            return list.ToArray();
        }

        private static void WriteDeclarationRow(
            IXLWorksheet ws, int row, string[] vals, int[] widths, int metaCols, int[] centerCols)
        {
            for (int c = 0; c < vals.Length; c++)
            {
                var cell = ws.Cell(row, c + 1);
                string raw = vals[c] ?? "";
                if (c >= metaCols && !string.IsNullOrWhiteSpace(raw) &&
                    decimal.TryParse(raw.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out decimal num))
                {
                    cell.Value = num;
                    cell.Style.NumberFormat.Format = "#,##0";
                    cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                }
                else
                {
                    cell.Value = raw;
                }
            }
            var wrapCols = Enumerable.Range(1, metaCols).ToArray();
            ApplyRowBorders(ws, row, vals.Length, wrapCols: wrapCols, centerCols: centerCols, widths: widths);
        }

        private static void SetupHeader(
            IXLWorksheet ws,
            string[] headers,
            int[] widths,
            int startRow,
            int freezeRow,
            int secondaryStartCol = int.MaxValue,
            bool verticalTop = false,
            bool withAutoFilter = true)
        {
            ws.Style.Font.FontName = "Times New Roman";
            ws.Style.Font.FontSize = 11;
            if (startRow == 2) ws.Row(1).Height = 18;
            for (int i = 0; i < headers.Length; i++)
            {
                ws.Column(i + 1).Width = widths[i];
                var cell = ws.Cell(startRow, i + 1);
                cell.Value = headers[i];
                StyleHeaderCell(cell, (i + 1) >= secondaryStartCol ? "FFD9E1F2" : "FF9BC2E6", verticalTop);
            }
            ws.Row(startRow).Height = CalculateHeaderRowHeight(headers, widths, minHeight: 38);
            ws.SheetView.FreezeRows(freezeRow);
            if (withAutoFilter) ws.Range(startRow, 1, startRow, headers.Length).SetAutoFilter();
        }

        private static void StyleHeaderCell(IXLCell cell, string argbHex, bool verticalTop)
        {
            cell.Style.Fill.PatternType = XLFillPatternValues.Solid;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#" + argbHex[2..]);
            cell.Style.Font.FontName = "Times New Roman";
            cell.Style.Font.FontSize = 11;
            cell.Style.Font.Bold = true;
            cell.Style.Font.FontColor = XLColor.FromHtml("#0F172A");
            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            cell.Style.Alignment.Vertical = verticalTop ? XLAlignmentVerticalValues.Top : XLAlignmentVerticalValues.Center;
            cell.Style.Alignment.WrapText = true;
            cell.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        }

        private static void ApplyRowBorders(
            IXLWorksheet ws,
            int row,
            int colCount,
            int[]? wrapCols = null,
            int[]? centerCols = null,
            int[]? widths = null)
        {
            int maxLines = 1;
            for (int c = 1; c <= colCount; c++)
            {
                var cell = ws.Cell(row, c);
                cell.Style.Font.FontName = "Times New Roman";
                cell.Style.Font.FontSize = 11;
                cell.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                if (centerCols != null && Array.IndexOf(centerCols, c) >= 0)
                    cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

                bool wrap = wrapCols != null && Array.IndexOf(wrapCols, c) >= 0;
                if (wrap)
                {
                    cell.Style.Alignment.WrapText = true;
                    if (widths != null && c - 1 < widths.Length)
                        maxLines = Math.Max(maxLines, EstimateWrappedLines(cell.GetString(), widths[c - 1], isBold: false));
                }
            }
            double needed = Math.Clamp(maxLines * 15.0 + 8, 28, 120);
            if (ws.Row(row).Height < needed)
                ws.Row(row).Height = needed;
        }

        private static double CalculateHeaderRowHeight(IReadOnlyList<string> headers, IReadOnlyList<int> widths, double minHeight = 36)
        {
            int maxLines = 1;
            int count = Math.Min(headers.Count, widths.Count);
            for (int i = 0; i < count; i++)
                maxLines = Math.Max(maxLines, EstimateWrappedLines(headers[i], widths[i], isBold: true));
            return Math.Clamp(maxLines * 15.5 + 10, minHeight, 135);
        }

        private static int EstimateWrappedLines(string? text, int colWidth, bool isBold)
        {
            if (string.IsNullOrWhiteSpace(text)) return 1;
            int maxCharsPerLine = Math.Max(6, (int)Math.Floor((colWidth - 2.5) * (isBold ? 0.88 : 0.96)));
            int totalLines = 0;
            foreach (string paragraph in text.Split('\n'))
            {
                string trimmed = paragraph.Trim();
                if (trimmed.Length == 0) { totalLines++; continue; }

                int currentLen = 0;
                int lines = 1;
                foreach (string word in trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (word.Length > maxCharsPerLine)
                    {
                        if (currentLen > 0) { lines++; currentLen = 0; }
                        lines += (word.Length - 1) / maxCharsPerLine;
                        currentLen = word.Length % maxCharsPerLine;
                        if (currentLen == 0) currentLen = maxCharsPerLine;
                    }
                    else if (currentLen == 0)
                    {
                        currentLen = word.Length;
                    }
                    else if (currentLen + 1 + word.Length <= maxCharsPerLine)
                    {
                        currentLen += 1 + word.Length;
                    }
                    else
                    {
                        lines++;
                        currentLen = word.Length;
                    }
                }
                totalLines += lines;
            }
            return Math.Max(1, totalLines);
        }

        private static string FormatFlexibleDateOnly(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            var dt = TaxPortalHtmlParser.ParseDateTimeFlexible(raw, DateTime.MinValue);
            return dt == DateTime.MinValue ? raw.Trim() : dt.ToString("dd/MM/yyyy");
        }
    }
}
