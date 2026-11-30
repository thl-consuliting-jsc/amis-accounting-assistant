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
        public string RenderInvoiceHtml(FdiInvoiceEntity inv)
        {
            static string E(string? s) => (s ?? "")
                .Replace("&", "&amp;")
                .Replace("<", "&lt;")
                .Replace(">", "&gt;")
                .Replace("\"", "&quot;")
                .Replace("'", "&#39;");
            string stateLabel = InvoiceStateMachine.GetStatusText(inv.Tthai);
            var sb = new StringBuilder();
            sb.Append($@"<!DOCTYPE html>
<html lang=""vi"">
<head>
<meta charset=""utf-8"">
<title>Hóa đơn {E(inv.Khmshdon.ToString())}{E(inv.Khhdon)} - {inv.Shdon}</title>
<style>
  body {{ font-family: 'Times New Roman', serif; margin: 20px auto; max-width: 820px; color: #111827; font-size: 13px; }}
  .box {{ border: 2px solid #1e3a8a; padding: 20px 24px; }}
  .head {{ display: flex; justify-content: space-between; border-bottom: 1.5px solid #1e3a8a; padding-bottom: 10px; margin-bottom: 12px; gap: 16px; }}
  .title {{ text-align: center; font-size: 18px; font-weight: bold; color: #1e3a8a; text-transform: uppercase; margin: 8px 0 4px; }}
  .sub {{ text-align: center; font-style: italic; margin-bottom: 12px; }}
  .info {{ line-height: 1.6; margin-bottom: 12px; border-bottom: 1px dashed #94a3b8; padding-bottom: 10px; }}
  table {{ width: 100%; border-collapse: collapse; margin-top: 8px; }}
  th, td {{ border: 1px solid #475569; padding: 5px 8px; }}
  th {{ background: #eff6ff; text-align: center; font-weight: bold; }}
  .r {{ text-align: right; }}
  .c {{ text-align: center; }}
  .totals td {{ border: none; padding: 3px 6px; }}
  .sign {{ display: flex; justify-content: space-between; margin-top: 28px; text-align: center; }}
  @media print {{ .no-print {{ display: none; }} body {{ margin: 0; }} }}
</style>
</head>
<body>
<div class=""box"">
  <div class=""head"">
    <div>
      <strong style=""font-size:15px;"">{E(inv.Nbten)}</strong><br>
      Mã số thuế: <strong>{E(inv.Nbmst)}</strong><br>
      Địa chỉ: {E(inv.Nbdchi)}<br>
      {(string.IsNullOrWhiteSpace(inv.Nbstkhoan) ? "" : $"Số tài khoản: {E(inv.Nbstkhoan)} {E(inv.Nbtnhang)}<br>")}
    </div>
    <div style=""text-align:right;min-width:170px;line-height:1.6;"">
      Mẫu số: <strong>{inv.Khmshdon}</strong><br>
      Ký hiệu: <strong>{E(inv.Khhdon)}</strong><br>
      Số: <strong style=""color:#b91c1c;font-size:16px;"">{inv.Shdon}</strong>
    </div>
  </div>
  <div class=""title"">HÓA ĐƠN GIÁ TRỊ GIA TĂNG</div>
  <div class=""sub"">Ngày {(inv.Tdlap ?? DateTime.Today):dd} tháng {(inv.Tdlap ?? DateTime.Today):MM} năm {(inv.Tdlap ?? DateTime.Today):yyyy} {(string.IsNullOrWhiteSpace(inv.Mhdon) ? "" : $"— Mã CQT: {E(inv.Mhdon)}")}</div>
  <div class=""info"">
    <div>Đơn vị mua hàng: <strong>{E(string.IsNullOrWhiteSpace(inv.Nmten) ? inv.Nmtnmua : inv.Nmten)}</strong></div>
    <div>Mã số thuế: <strong>{E(inv.Nmmst)}</strong> {(string.IsNullOrWhiteSpace(inv.Nmcmnd) ? "" : $" | CCCD: {E(inv.Nmcmnd)}")}</div>
    <div>Địa chỉ: {E(inv.Nmdchi)}</div>
    <div>Hình thức thanh toán: {E(inv.Thttoan)} &nbsp;|&nbsp; Trạng thái: <strong>{E(stateLabel)}</strong></div>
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

            foreach (var l in inv.Lines)
            {
                sb.Append($@"
      <tr>
        <td class=""c"">{l.Stt}</td>
        <td>{E(l.Ten)}</td>
        <td class=""c"">{E(l.Dvtinh)}</td>
        <td class=""r"">{(l.Sluong ?? 0):N2}</td>
        <td class=""r"">{(l.Dgia ?? 0):N0}</td>
        <td class=""r"">{(l.Thtien ?? 0):N0}</td>
        <td class=""c"">{E(l.Ltsuat)}</td>
        <td class=""r"">{(l.Tthue ?? 0):N0}</td>
      </tr>");
            }

            sb.Append($@"
    </tbody>
  </table>
  <table class=""totals"" style=""margin-top:10px;width:100%;"">
    <tr><td class=""r"">Cộng tiền hàng chưa thuế:</td><td class=""r"" style=""width:160px;""><strong>{(inv.Tgtcthue ?? 0):N0} {E(inv.Dvtte)}</strong></td></tr>
    <tr><td class=""r"">Tiền thuế GTGT:</td><td class=""r""><strong>{(inv.Tgtthue ?? 0):N0} {E(inv.Dvtte)}</strong></td></tr>
    <tr><td class=""r"" style=""font-size:15px;"">Tổng cộng tiền thanh toán:</td><td class=""r"" style=""font-size:15px;color:#b91c1c;""><strong>{(inv.Tgtttbso ?? 0):N0} {E(inv.Dvtte)}</strong></td></tr>
  </table>
</div>
</body>
</html>");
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
            var ws = wb.Worksheets.Add("Trạng thái nhà cung cấp");
            WriteHeader(ws, new[] { "STT", "MST", "MST mới", "Tên công ty", "Địa chỉ", "Trạng thái", "Số HĐ", "Tổng tiền", "Ngày cập nhật" });
            int r = 2, stt = 1;
            foreach (var s in suppliers)
            {
                ws.Cell(r, 1).Value = stt++;
                ws.Cell(r, 2).Value = s.Mst;
                ws.Cell(r, 3).Value = s.NewMst ?? "";
                ws.Cell(r, 4).Value = s.Name ?? "";
                ws.Cell(r, 5).Value = s.Address ?? "";
                ws.Cell(r, 6).Value = s.Status ?? "";
                ws.Cell(r, 7).Value = s.InvoiceCount;
                ws.Cell(r, 8).Value = s.TotalAmount;
                ws.Cell(r, 9).Value = s.UpdatedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm");
                r++;
            }
            ws.Columns().AdjustToContents();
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
            ws.Columns().AdjustToContents();
        }

        private static void WriteHeader(IXLWorksheet ws, string[] headers)
        {
            for (int c = 0; c < headers.Length; c++)
            {
                var cell = ws.Cell(1, c + 1);
                cell.Value = headers[c];
                cell.Style.Font.Bold = true;
                cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#1e40af");
                cell.Style.Font.FontColor = XLColor.White;
            }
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
