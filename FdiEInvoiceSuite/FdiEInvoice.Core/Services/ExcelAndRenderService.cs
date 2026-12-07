using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using ClosedXML.Excel;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services
{
    public class ExcelAndRenderService
    {
        public string RenderInvoiceHtml(FdiInvoiceEntity inv, bool useStandardFdiTemplate = true)
        {
            static string E(string? s) => (s ?? "")
                .Replace("&", "&amp;")
                .Replace("<", "&lt;")
                .Replace(">", "&gt;")
                .Replace("\"", "&quot;")
                .Replace("'", "&#39;");

            static string N(double? v) => (v ?? 0).ToString("#,##0.##", System.Globalization.CultureInfo.GetCultureInfo("vi-VN"));

            DateTime docDate = inv.Tdlap ?? DateTime.Today;

            string signDateStr = "";
            string signDateFormatted = "";
            if (!string.IsNullOrWhiteSpace(inv.Nky) && DateTime.TryParse(inv.Nky, out var dtSig))
            {
                signDateStr = dtSig.ToLocalTime().ToString("yyyy-MM-ddTHH:mm:ss");
                signDateFormatted = dtSig.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss");
            }
            else if (inv.Tdlap.HasValue)
            {
                signDateStr = inv.Tdlap.Value.ToString("yyyy-MM-ddTHH:mm:ss");
                signDateFormatted = inv.Tdlap.Value.ToString("dd/MM/yyyy HH:mm:ss");
            }

            string qrSvg = BuildDeterministicQrSvg($"{inv.Nbmst}|{inv.Khmshdon}|{inv.Khhdon}|{inv.Shdon}|{inv.Mhdon}");
            string shdonPad = inv.Shdon > 0 ? inv.Shdon.ToString("D8") : "00000000";
            string seri = $"{inv.Khmshdon}{inv.Khhdon}";

            string sellerBank = string.IsNullOrWhiteSpace(inv.Nbstkhoan)
                ? ""
                : $"{E(inv.Nbstkhoan)}{(string.IsNullOrWhiteSpace(inv.Nbtnhang) ? "" : $" - {E(inv.Nbtnhang)}")}";

            string buyerBank = string.IsNullOrWhiteSpace(inv.Nmstkhoan) ? "" : E(inv.Nmstkhoan);

            // Ghi chú thay thế / điều chỉnh nếu có
            string replaceNote = "";
            if (inv.Tthai == 2 || inv.Shdgoc.HasValue)
            {
                replaceNote = $@"<div class=""replace-note"">Thay thế cho hóa đơn mẫu số {inv.Khmshdgoc ?? "1"}, ký hiệu {E(inv.Khhdgoc ?? inv.Khhdon)}, số {(inv.Shdgoc.HasValue ? inv.Shdgoc.Value.ToString("D8") : ".........")}:</div>";
            }
            else if (inv.Tthai == 3)
            {
                replaceNote = $@"<div class=""replace-note"">Điều chỉnh cho hóa đơn mẫu số {inv.Khmshdgoc ?? "1"}, ký hiệu {E(inv.Khhdgoc ?? inv.Khhdon)}, số {(inv.Shdgoc.HasValue ? inv.Shdgoc.Value.ToString("D8") : ".........")}:</div>";
            }

            if (useStandardFdiTemplate)
            {
                // ==================== MẪU CHUẨN FDI / DOANH NGHIỆP (SONG NGỮ, HOA VĂN XANH NGỌC, TRỐNG ĐỒNG) ====================
                string tplPath = Path.Combine(AppContext.BaseDirectory, "Templates", "FdiStandardInvoiceTemplate.html");
                if (!File.Exists(tplPath))
                {
                    // Fallback nếu chưa copy
                    string fallbackPath = Path.Combine(AppContext.BaseDirectory, "Templates", "WebGdtInvoiceTemplate.html");
                    if (File.Exists(fallbackPath)) return RenderInvoiceHtml(inv, false);
                    throw new FileNotFoundException($"Không tìm thấy file template: {tplPath}");
                }

                string template = File.ReadAllText(tplPath, Encoding.UTF8);

                string title = inv.Khmshdon == 2 ? "HÓA ĐƠN BÁN HÀNG" : "HÓA ĐƠN GIÁ TRỊ GIA TĂNG";
                string titleEn = inv.Khmshdon == 2 ? "SALES INVOICE" : "VAT INVOICE";

                string mccqtBlock = string.IsNullOrWhiteSpace(inv.Mhdon)
                    ? ""
                    : $@"<div class=""mccqt-line"">Mã CQT<span class=""lbl-en"">(Code)</span>: <strong>{E(inv.Mhdon)}</strong></div>";

                var itemsSb = new StringBuilder();
                int sttItem = 1;
                foreach (var l in inv.Lines)
                {
                    itemsSb.Append($@"
            <tr>
              <td class=""tx-center"">{l.Stt ?? sttItem}</td>
              <td>{E(l.Ten)}</td>
              <td class=""tx-center"">{E(l.Dvtinh)}</td>
              <td class=""tx-center"">{N(l.Sluong)}</td>
              <td class=""tx-right"">{N(l.Dgia)}</td>
              <td class=""tx-right"">{N(l.Thtien)}</td>
            </tr>");
                    sttItem++;
                }

                if (inv.Lines.Count == 0)
                {
                    itemsSb.Append($@"
            <tr>
              <td class=""tx-center"">1</td>
              <td>Hàng hóa, dịch vụ theo hóa đơn</td>
              <td class=""tx-center""></td>
              <td class=""tx-center"">1</td>
              <td class=""tx-right"">{N(inv.Tgtcthue)}</td>
              <td class=""tx-right"">{N(inv.Tgtcthue)}</td>
            </tr>");
                }

                // Tổng hợp thuế suất
                var taxRates = inv.Lines
                    .Select(x => string.IsNullOrWhiteSpace(x.Ltsuat) ? "KCT" : x.Ltsuat.Trim())
                    .Distinct()
                    .ToList();
                string taxRateSummary = taxRates.Count switch
                {
                    0 => (inv.Tgtthue > 0 ? "10%" : "KCT"),
                    1 => taxRates[0],
                    _ => string.Join(", ", taxRates)
                };

                return template
                    .Replace("{{TITLE}}", title)
                    .Replace("{{TITLE_EN}}", titleEn)
                    .Replace("{{DAY}}", docDate.Day.ToString("D2"))
                    .Replace("{{MONTH}}", docDate.Month.ToString("D2"))
                    .Replace("{{YEAR}}", docDate.Year.ToString())
                    .Replace("{{MCCQT_BLOCK}}", mccqtBlock)
                    .Replace("{{SERI}}", E(seri))
                    .Replace("{{SHDON_PAD}}", E(shdonPad))
                    .Replace("{{QR_SVG}}", qrSvg)
                    .Replace("{{NBTEN}}", E(inv.Nbten))
                    .Replace("{{NBMST}}", E(inv.Nbmst))
                    .Replace("{{NBDCHI}}", E(inv.Nbdchi))
                    .Replace("{{NBSDTHOAI}}", E(inv.Nbsdthoai))
                    .Replace("{{NBSTKHOAN}}", sellerBank)
                    .Replace("{{NMTNMUA}}", E(inv.Nmtnmua))
                    .Replace("{{NMTEN}}", E(inv.Nmten))
                    .Replace("{{NMMST}}", E(inv.Nmmst))
                    .Replace("{{NMDCHI}}", E(inv.Nmdchi))
                    .Replace("{{THTTOAN}}", E(string.IsNullOrWhiteSpace(inv.Thttoan) ? "TM/CK" : inv.Thttoan))
                    .Replace("{{DVTTE}}", E(string.IsNullOrWhiteSpace(inv.Dvtte) ? "VND" : inv.Dvtte))
                    .Replace("{{NMSTKHOAN}}", buyerBank)
                    .Replace("{{REPLACE_NOTE}}", replaceNote)
                    .Replace("{{ITEMS_ROWS}}", itemsSb.ToString())
                    .Replace("{{TGTCTHUE}}", N(inv.Tgtcthue))
                    .Replace("{{TSUAT_SUMMARY}}", E(taxRateSummary))
                    .Replace("{{TGTTHUE}}", N(inv.Tgtthue))
                    .Replace("{{TGTTTBSO}}", N(inv.Tgtttbso))
                    .Replace("{{TGTTTBCHU}}", E(string.IsNullOrWhiteSpace(inv.Tgtttbchu) ? "—" : inv.Tgtttbchu))
                    .Replace("{{SIGN_BY}}", E(inv.Nbten))
                    .Replace("{{SIGN_DATE}}", E(string.IsNullOrWhiteSpace(signDateFormatted) ? signDateStr : signDateFormatted));
            }
            else
            {
                // ==================== MẪU GIAO DIỆN CỔNG THUẾ GDT (10 CỘT BẢNG WEB MODAL) ====================
                string templatePath = Path.Combine(AppContext.BaseDirectory, "Templates", "WebGdtInvoiceTemplate.html");
                string template = File.Exists(templatePath)
                    ? File.ReadAllText(templatePath, Encoding.UTF8)
                    : throw new FileNotFoundException($"Không tìm thấy file template hóa đơn: {templatePath}");

                string title = inv.Khmshdon == 2 ? "HOÁ ĐƠN BÁN HÀNG" : "HOÁ ĐƠN GIÁ TRỊ GIA TĂNG";

                string mccqtBlock = string.IsNullOrWhiteSpace(inv.Mhdon)
                    ? ""
                    : $@"<div class=""mccqt-row""><div class=""idQXUd""><div class=""di-label""><span>MCCQT:</span></div><div class=""di-value"">{E(inv.Mhdon)}</div></div></div>";

                var itemsSb = new StringBuilder();
                int sttItem = 1;
                foreach (var l in inv.Lines)
                {
                    string tchatText = (l.Tchat ?? 1) switch
                    {
                        1 => "Hàng hóa, dịch vụ",
                        2 => "Khuyến mại",
                        3 => "Chiết khấu",
                        4 => "Ghi chú",
                        _ => "Hàng hóa, dịch vụ"
                    };
                    itemsSb.Append($@"
          <tr>
            <td class=""tx-center"">{l.Stt ?? sttItem}</td>
            <td>{E(tchatText)}</td>
            <td style=""max-width: 200px;""></td>
            <td>{E(l.Ten)}</td>
            <td>{E(l.Dvtinh)}</td>
            <td class=""tx-center"">{N(l.Sluong)}</td>
            <td class=""tx-center"">{N(l.Dgia)}</td>
            <td class=""tx-center"">{N(l.Stckhau)}</td>
            <td class=""tx-center"">{E(l.Ltsuat)}</td>
            <td class=""tx-center"">{N(l.Thtien)}</td>
          </tr>");
                    sttItem++;
                }

                if (inv.Lines.Count == 0)
                {
                    itemsSb.Append($@"
          <tr>
            <td class=""tx-center"">1</td>
            <td>Hàng hóa, dịch vụ</td>
            <td style=""max-width: 200px;""></td>
            <td>Hàng hóa, dịch vụ theo hóa đơn</td>
            <td></td>
            <td class=""tx-center"">1</td>
            <td class=""tx-center"">{N(inv.Tgtcthue)}</td>
            <td class=""tx-center"">0</td>
            <td class=""tx-center"">{(inv.Tgtthue > 0 ? "10%" : "KCT")}</td>
            <td class=""tx-center"">{N(inv.Tgtcthue)}</td>
          </tr>");
                }

                var taxSummarySb = new StringBuilder();
                var taxGroups = inv.Lines
                    .GroupBy(l => string.IsNullOrWhiteSpace(l.Ltsuat) ? "KCT" : l.Ltsuat.Trim())
                    .Select(g => new { Rate = g.Key, PreTax = g.Sum(x => x.Thtien ?? 0), Tax = g.Sum(x => x.Tthue ?? 0) })
                    .ToList();

                if (taxGroups.Count > 0)
                {
                    foreach (var tg in taxGroups)
                    {
                        taxSummarySb.Append($@"
              <tr>
                <td class=""tx-center"">{E(tg.Rate)}</td>
                <td class=""tx-center"">{N(tg.PreTax)}</td>
                <td class=""tx-center"">{N(tg.Tax)}</td>
              </tr>");
                    }
                }
                else
                {
                    taxSummarySb.Append($@"
              <tr>
                <td class=""tx-center"">{(inv.Tgtthue > 0 ? "10%" : "KCT")}</td>
                <td class=""tx-center"">{N(inv.Tgtcthue)}</td>
                <td class=""tx-center"">{N(inv.Tgtthue)}</td>
              </tr>");
                }

                return template
                    .Replace("{{TITLE}}", title)
                    .Replace("{{QR_SVG}}", qrSvg)
                    .Replace("{{KHMSHDON}}", E(inv.Khmshdon.ToString()))
                    .Replace("{{KHHDON}}", E(inv.Khhdon))
                    .Replace("{{SHDON}}", E(inv.Shdon.ToString()))
                    .Replace("{{DAY}}", docDate.Day.ToString("D2"))
                    .Replace("{{MONTH}}", docDate.Month.ToString("D2"))
                    .Replace("{{YEAR}}", docDate.Year.ToString())
                    .Replace("{{MCCQT_BLOCK}}", mccqtBlock)
                    .Replace("{{NBTEN}}", E(inv.Nbten))
                    .Replace("{{NBMST}}", E(inv.Nbmst))
                    .Replace("{{NBDCHI}}", E(inv.Nbdchi))
                    .Replace("{{NBSDTHOAI}}", E(inv.Nbsdthoai))
                    .Replace("{{NBSTKHOAN}}", sellerBank)
                    .Replace("{{NMTEN}}", E(inv.Nmten))
                    .Replace("{{NMTNMUA}}", E(inv.Nmtnmua))
                    .Replace("{{NMMST}}", E(inv.Nmmst))
                    .Replace("{{NMCMND}}", E(inv.Nmcmnd))
                    .Replace("{{NMDCHI}}", E(inv.Nmdchi))
                    .Replace("{{NMSTKHOAN}}", buyerBank)
                    .Replace("{{THTTOAN}}", E(string.IsNullOrWhiteSpace(inv.Thttoan) ? "TM/CK" : inv.Thttoan))
                    .Replace("{{DVTTE}}", E(string.IsNullOrWhiteSpace(inv.Dvtte) ? "VND" : inv.Dvtte))
                    .Replace("{{ITEMS_ROWS}}", itemsSb.ToString())
                    .Replace("{{TAX_SUMMARY_ROWS}}", taxSummarySb.ToString())
                    .Replace("{{TGTCTHUE}}", N(inv.Tgtcthue))
                    .Replace("{{TGTTHUE}}", N(inv.Tgtthue))
                    .Replace("{{TGTPHI}}", inv.Tgtphi.HasValue && inv.Tgtphi.Value != 0 ? N(inv.Tgtphi) : "")
                    .Replace("{{TTCKTMAI}}", N(inv.Ttcktmai))
                    .Replace("{{TGTTTBSO}}", N(inv.Tgtttbso))
                    .Replace("{{TGTTTBCHU}}", E(string.IsNullOrWhiteSpace(inv.Tgtttbchu) ? "—" : inv.Tgtttbchu))
                    .Replace("{{SIGN_BY}}", E(inv.Nbten))
                    .Replace("{{SIGN_DATE}}", E(signDateStr));
            }
        }

        private static string BuildDeterministicQrSvg(string seedText)
        {
            const int size = 21;
            bool[,] m = new bool[size, size];

            void DrawFinder(int r0, int c0)
            {
                for (int r = 0; r < 7; r++)
                {
                    for (int c = 0; c < 7; c++)
                    {
                        bool border = r == 0 || r == 6 || c == 0 || c == 6;
                        bool inner = r >= 2 && r <= 4 && c >= 2 && c <= 4;
                        m[r0 + r, c0 + c] = border || inner;
                    }
                }
            }

            DrawFinder(0, 0);
            DrawFinder(0, size - 7);
            DrawFinder(size - 7, 0);

            for (int i = 8; i < size - 8; i++)
            {
                m[6, i] = i % 2 == 0;
                m[i, 6] = i % 2 == 0;
            }

            uint hash = 2166136261u;
            foreach (char ch in seedText)
            {
                hash ^= ch;
                hash *= 16777619u;
            }

            for (int r = 0; r < size; r++)
            {
                for (int c = 0; c < size; c++)
                {
                    bool inFinder = (r < 8 && c < 8) || (r < 8 && c >= size - 8) || (r >= size - 8 && c < 8);
                    if (inFinder || r == 6 || c == 6) continue;
                    hash ^= (uint)(r * 31 + c * 17);
                    hash *= 16777619u;
                    m[r, c] = (hash & 1) == 1;
                }
            }

            var sb = new StringBuilder();
            sb.Append(@"<svg viewBox=""0 0 21 21"" width=""82"" height=""82"" shape-rendering=""crispEdges""><rect width=""21"" height=""21"" fill=""#fff""/>");
            for (int r = 0; r < size; r++)
            {
                for (int c = 0; c < size; c++)
                {
                    if (m[r, c])
                        sb.Append($@"<rect x=""{c}"" y=""{r}"" width=""1"" height=""1"" fill=""#111""/>");
                }
            }
            sb.Append("</svg>");
            return sb.ToString();
        }

        public byte[] BuildInvoicesWorkbookBytes(List<FdiInvoiceEntity> sold, List<FdiInvoiceEntity> purchase)
        {
            using var wb = new XLWorkbook();
            BuildSummarySheet(wb.Worksheets.Add("Tổng quát bán ra"), sold);
            BuildDetailSheet(wb.Worksheets.Add("Chi tiết bán ra"), sold);
            BuildSummarySheet(wb.Worksheets.Add("Tổng quát mua vào"), purchase);
            BuildDetailSheet(wb.Worksheets.Add("Chi tiết mua vào"), purchase);

            using var ms = new MemoryStream();
            wb.SaveAs(ms);
            return ms.ToArray();
        }

        public async Task<(string ExcelPath, int HtmlCount, int XmlCount, int PdfCount)> ExportPackageToFolderAsync(
            string companyTaxCode,
            List<FdiInvoiceEntity> sold,
            List<FdiInvoiceEntity> purchase,
            string outputFolder,
            bool includeHtml,
            bool includeXml,
            bool includePdf)
        {
            Directory.CreateDirectory(outputFolder);
            int htmlCount = 0, xmlCount = 0, pdfCount = 0;

            string? browserExe = includePdf ? FindChromiumExecutable() : null;

            foreach (var inv in sold.Concat(purchase))
            {
                string subFolder = Path.Combine(outputFolder, inv.InvoiceType == "SOLD" ? "sold" : "purchase");
                Directory.CreateDirectory(subFolder);
                string baseName = $"{inv.Khmshdon}_{inv.Khhdon}_{inv.Shdon}";
                foreach (char c in Path.GetInvalidFileNameChars()) baseName = baseName.Replace(c, '_');

                if (includeXml && !string.IsNullOrWhiteSpace(inv.FolderUrl) && !string.IsNullOrWhiteSpace(inv.FileName))
                {
                    string srcXml = Path.Combine(inv.FolderUrl, inv.FileName);
                    if (File.Exists(srcXml))
                    {
                        File.Copy(srcXml, Path.Combine(subFolder, $"{baseName}.xml"), overwrite: true);
                        xmlCount++;
                    }
                }

                if (includeHtml || includePdf)
                {
                    string htmlPath = Path.Combine(subFolder, $"{baseName}.html");
                    await File.WriteAllTextAsync(htmlPath, RenderInvoiceHtml(inv), Encoding.UTF8);
                    if (includeHtml) htmlCount++;

                    if (includePdf && browserExe != null)
                    {
                        string pdfPath = Path.Combine(subFolder, $"{baseName}.pdf");
                        if (await ConvertHtmlToPdfAsync(browserExe, htmlPath, pdfPath) && File.Exists(pdfPath))
                            pdfCount++;
                    }

                    if (!includeHtml && File.Exists(htmlPath))
                    {
                        try { File.Delete(htmlPath); } catch { }
                    }
                }
            }

            byte[] bytes = BuildInvoicesWorkbookBytes(sold, purchase);
            string excelPath = Path.Combine(outputFolder, $"Tong_Hop_Hoa_Don_{companyTaxCode}.xlsx");
            await File.WriteAllBytesAsync(excelPath, bytes);
            return (excelPath, htmlCount, xmlCount, pdfCount);
        }

        public byte[] BuildSuppliersWorkbookBytes(List<NhaCungCapEntity> suppliers)
        {
            using var wb = new XLWorkbook();
            wb.Style.Font.FontName = "Times New Roman";
            wb.Style.Font.FontSize = 11;
            var ws = wb.Worksheets.Add("Trạng thái nhà cung cấp");
            WriteHeader(ws, new[] { "STT", "MST", "MST mới", "Tên công ty", "Địa chỉ", "Trạng thái", "Số HĐ", "Tổng tiền", "Ngày cập nhật" });
            int r = 2, stt = 1;
            foreach (var s in suppliers)
            {
                ws.Cell(r, 1).Value = stt++;
                ws.Cell(r, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                ws.Cell(r, 2).Value = s.Mst;
                ws.Cell(r, 3).Value = s.NewMst ?? "";
                ws.Cell(r, 4).Value = s.Name ?? "";
                ws.Cell(r, 5).Value = s.Address ?? "";
                ws.Cell(r, 6).Value = s.Status ?? "";
                ws.Cell(r, 7).Value = s.InvoiceCount;
                ws.Cell(r, 7).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                ws.Cell(r, 8).Value = s.TotalAmount;
                ws.Cell(r, 8).Style.NumberFormat.Format = "#,##0";
                ws.Cell(r, 8).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                ws.Cell(r, 9).Value = s.UpdatedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm");
                ws.Cell(r, 9).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                for (int c = 1; c <= 9; c++)
                {
                    ws.Cell(r, c).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                    ws.Cell(r, c).Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                    if (c is 4 or 5 or 6) ws.Cell(r, c).Style.Alignment.WrapText = true;
                }
                ws.Row(r).Height = 28;
                r++;
            }
            ws.Columns().AdjustToContents(10, 50);
            using var ms = new MemoryStream();
            wb.SaveAs(ms);
            return ms.ToArray();
        }

        private static void BuildSummarySheet(IXLWorksheet ws, List<FdiInvoiceEntity> list)
        {
            WriteHeader(ws, new[]
            {
                "STT", "Ký hiệu mẫu số", "Ký hiệu hóa đơn", "Số hóa đơn", "Ngày lập",
                "MST người bán", "Tên người bán", "Địa chỉ người bán",
                "MST người mua", "CCCD người mua", "Tên người mua", "Địa chỉ người mua",
                "Tổng tiền chưa thuế", "Tiền thuế GTGT", "Chiết khấu TM", "Tổng tiền phí", "Tổng tiền thanh toán",
                "ĐVT tiền tệ", "Tỷ giá", "Trạng thái HĐ", "Trạng thái NNT", "Không đủ ĐK khấu trừ", "Từ chối kê khai"
            });

            int r = 2, stt = 1;
            foreach (var i in list)
            {
                ws.Cell(r, 1).Value = stt++;
                ws.Cell(r, 2).Value = i.Khmshdon;
                ws.Cell(r, 3).Value = i.Khhdon;
                ws.Cell(r, 4).Value = i.Shdon;
                ws.Cell(r, 5).Value = i.Tdlap?.ToString("dd/MM/yyyy") ?? "";
                ws.Cell(r, 6).Value = i.Nbmst ?? "";
                ws.Cell(r, 7).Value = i.Nbten ?? "";
                ws.Cell(r, 8).Value = i.Nbdchi ?? "";
                ws.Cell(r, 9).Value = i.Nmmst ?? "";
                ws.Cell(r, 10).Value = i.Nmcmnd ?? "";
                ws.Cell(r, 11).Value = i.Nmten ?? i.Nmtnmua ?? "";
                ws.Cell(r, 12).Value = i.Nmdchi ?? "";
                ws.Cell(r, 13).Value = i.Tgtcthue ?? 0;
                ws.Cell(r, 14).Value = i.Tgtthue ?? 0;
                ws.Cell(r, 15).Value = i.Ttcktmai ?? 0;
                ws.Cell(r, 16).Value = i.Tgtphi ?? 0;
                ws.Cell(r, 17).Value = i.Tgtttbso ?? 0;
                ws.Cell(r, 18).Value = i.Dvtte ?? "VND";
                ws.Cell(r, 19).Value = i.Tgia ?? 1;
                ws.Cell(r, 20).Value = InvoiceStateMachine.GetStatusText(i.Tthai);
                ws.Cell(r, 21).Value = i.TrangThaiHoatDongNNT ?? "";
                ws.Cell(r, 22).Value = i.IsKhongDuDieuKienKhauTru ? "Có" : "";
                ws.Cell(r, 23).Value = i.IsTuChoiKeKhai ? "Có" : "";
                r++;
            }
            ws.Columns().AdjustToContents();
        }

        private static void BuildDetailSheet(IXLWorksheet ws, List<FdiInvoiceEntity> list)
        {
            WriteHeader(ws, new[]
            {
                "STT dòng", "Mẫu số", "Ký hiệu HĐ", "Số HĐ", "Ngày lập",
                "MST người bán", "Tên người bán", "MST người mua", "Tên người mua",
                "Tính chất", "Mã hàng", "Tên hàng hóa, dịch vụ", "ĐVT",
                "Số lượng", "Đơn giá", "% CK", "Tiền CK", "Thuế suất", "Thành tiền chưa thuế", "Tiền thuế"
            });

            int r = 2;
            foreach (var inv in list)
            {
                foreach (var l in inv.Lines)
                {
                    ws.Cell(r, 1).Value = l.Stt ?? 0;
                    ws.Cell(r, 2).Value = inv.Khmshdon;
                    ws.Cell(r, 3).Value = inv.Khhdon;
                    ws.Cell(r, 4).Value = inv.Shdon;
                    ws.Cell(r, 5).Value = inv.Tdlap?.ToString("dd/MM/yyyy") ?? "";
                    ws.Cell(r, 6).Value = inv.Nbmst ?? "";
                    ws.Cell(r, 7).Value = inv.Nbten ?? "";
                    ws.Cell(r, 8).Value = inv.Nmmst ?? "";
                    ws.Cell(r, 9).Value = inv.Nmten ?? inv.Nmtnmua ?? "";
                    ws.Cell(r, 10).Value = l.Tchat ?? 1;
                    ws.Cell(r, 11).Value = l.Mhhdvu ?? "";
                    ws.Cell(r, 12).Value = l.Ten ?? "";
                    ws.Cell(r, 13).Value = l.Dvtinh ?? "";
                    ws.Cell(r, 14).Value = l.Sluong ?? 0;
                    ws.Cell(r, 15).Value = l.Dgia ?? 0;
                    ws.Cell(r, 16).Value = l.Tlckhau ?? 0;
                    ws.Cell(r, 17).Value = l.Stckhau ?? 0;
                    ws.Cell(r, 18).Value = l.Ltsuat ?? "";
                    ws.Cell(r, 19).Value = l.Thtien ?? 0;
                    ws.Cell(r, 20).Value = l.Tthue ?? 0;
                    r++;
                }
            }
            ws.Columns().AdjustToContents(10, 48);
        }

        private static void WriteHeader(IXLWorksheet ws, string[] headers)
        {
            ws.Workbook.Style.Font.FontName = "Times New Roman";
            ws.Workbook.Style.Font.FontSize = 11;
            ws.Style.Font.FontName = "Times New Roman";
            ws.Style.Font.FontSize = 11;
            for (int c = 0; c < headers.Length; c++)
            {
                var cell = ws.Cell(1, c + 1);
                cell.Value = headers[c];
                cell.Style.Font.FontName = "Times New Roman";
                cell.Style.Font.FontSize = 11;
                cell.Style.Font.Bold = true;
                cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#1e40af");
                cell.Style.Font.FontColor = XLColor.White;
                cell.Style.Alignment.WrapText = true;
                cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                cell.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            }
            ws.Row(1).Height = 36;
            ws.SheetView.FreezeRows(1);
        }

        private static string? FindChromiumExecutable()
        {
            string[] paths =
            {
                @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
                @"C:\Program Files\Google\Chrome\Application\chrome.exe"
            };
            return paths.FirstOrDefault(File.Exists);
        }

        public async Task<string?> GeneratePdfInvoiceAsync(FdiInvoiceEntity inv, string? targetPdfPath = null, bool useStandardTemplate = true)
        {
            string? exe = FindChromiumExecutable();
            if (string.IsNullOrEmpty(exe)) return null;

            string html = RenderInvoiceHtml(inv, useStandardTemplate);
            string tmpHtml = Path.Combine(Path.GetTempPath(), $"inv_{Guid.NewGuid():N}.html");
            await File.WriteAllTextAsync(tmpHtml, html, Encoding.UTF8);

            string outPdf = targetPdfPath ?? Path.Combine(Path.GetTempPath(), $"HD_{inv.Khmshdon}_{inv.Khhdon}_{inv.Shdon}.pdf");
            bool ok = await ConvertHtmlToPdfAsync(exe, tmpHtml, outPdf);
            try { File.Delete(tmpHtml); } catch { }
            return ok && File.Exists(outPdf) ? outPdf : null;
        }

        private static async Task<bool> ConvertHtmlToPdfAsync(string exe, string htmlPath, string pdfPath)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = $"--headless --disable-gpu --no-pdf-header-footer --print-to-pdf=\"{pdfPath}\" \"{new Uri(htmlPath).AbsoluteUri}\"",
                    CreateNoWindow = true,
                    UseShellExecute = false
                };
                using var p = Process.Start(psi);
                if (p == null) return false;
                await p.WaitForExitAsync();
                return p.ExitCode == 0;
            }
            catch { return false; }
        }
    }
}
