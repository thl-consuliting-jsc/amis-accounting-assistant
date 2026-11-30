using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Linq;
using FdiEInvoiceStandalone.Models;

namespace FdiEInvoiceStandalone.Services
{
    public class XmlAndRenderService
    {
        public List<FdiInvoice> ParseFromStream(
            Stream stream,
            string fileName,
            string companyTaxCode,
            string? saveFolder = null,
            string? forcedInvoiceType = null)
        {
            var results = new List<FdiInvoice>();
            string ext = Path.GetExtension(fileName).ToLowerInvariant();

            if (ext == ".zip")
            {
                using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
                foreach (var entry in archive.Entries)
                {
                    if (entry.Length == 0) continue;
                    string entryExt = Path.GetExtension(entry.Name).ToLowerInvariant();
                    if (entryExt == ".xml" || entryExt == ".zip")
                    {
                        using var ms = new MemoryStream();
                        using (var es = entry.Open())
                        {
                            es.CopyTo(ms);
                        }
                        ms.Position = 0;
                        results.AddRange(ParseFromStream(ms, entry.Name, companyTaxCode, saveFolder, forcedInvoiceType));
                    }
                }
                return results;
            }

            if (ext == ".xml")
            {
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                byte[] bytes = ms.ToArray();
                ms.Position = 0;

                var inv = ParseSingleXml(ms, companyTaxCode, forcedInvoiceType);
                if (inv != null)
                {
                    if (!string.IsNullOrWhiteSpace(saveFolder))
                    {
                        try
                        {
                            string subDir = Path.Combine(saveFolder, inv.InvoiceType.ToLowerInvariant(), $"{inv.Tdlap:yyyy_MM}");
                            Directory.CreateDirectory(subDir);
                            string safeFile = SanitizeFileName($"{inv.Khmshdon}_{inv.Khhdon}_{inv.Shdon}.xml");
                            string fullPath = Path.Combine(subDir, safeFile);
                            File.WriteAllBytes(fullPath, bytes);
                            inv.XmlFilePath = fullPath;
                        }
                        catch { }
                    }
                    results.Add(inv);
                }
            }

            return results;
        }

        public FdiInvoice? ParseSingleXml(Stream xmlStream, string companyTaxCode, string? forcedInvoiceType = null)
        {
            var doc = XDocument.Load(xmlStream);
            var hdon = FindDescendant(doc.Root, "HDon") ?? doc.Root;
            if (hdon == null) return null;

            var dlhdon = FindDescendant(hdon, "DLHDon") ?? hdon;
            var ttchung = FindDescendant(dlhdon, "TTChung");
            var ndhdon = FindDescendant(dlhdon, "NDHDon");
            if (ttchung == null && ndhdon == null) return null;

            var nban = FindDescendant(ndhdon, "NBan");
            var nmua = FindDescendant(ndhdon, "NMua");
            var ttoan = FindDescendant(ndhdon, "TToan");
            var dshhdvu = FindDescendant(ndhdon, "DSHHDVu");

            string khmshdon = GetVal(ttchung, "KHMSHDon");
            if (string.IsNullOrWhiteSpace(khmshdon)) khmshdon = "1";
            string khhdon = GetVal(ttchung, "KHHDon");
            string shdon = LocalStoreService.NormalizeInvoiceNumber(GetVal(ttchung, "SHDon"));
            DateTime tdlap = ParseDate(GetVal(ttchung, "NLap")) ?? DateTime.Today;
            string dvtte = GetVal(ttchung, "DVTTe");
            if (string.IsNullOrWhiteSpace(dvtte)) dvtte = "VND";
            decimal tgia = ParseDec(GetVal(ttchung, "TGia"));
            if (tgia <= 0) tgia = 1m;
            string thttoan = GetVal(ttchung, "HTTToan");

            var tthdlquan = FindDescendant(ttchung, "TTHDLQuan");
            int tthai = 1;
            string? khmshdgoc = null, khhdgoc = null, shdgoc = null;
            if (tthdlquan != null)
            {
                string tchatLq = GetVal(tthdlquan, "TChat");
                if (tchatLq == "1") tthai = 2;
                else if (tchatLq == "2") tthai = 3;
                khmshdgoc = GetVal(tthdlquan, "KHMSHDonHDGoc");
                khhdgoc = GetVal(tthdlquan, "KHHDonHDGoc");
                shdgoc = GetVal(tthdlquan, "SHDonHDGoc");
                if (string.IsNullOrWhiteSpace(khhdgoc)) khhdgoc = GetVal(tthdlquan, "KHHDon");
                if (string.IsNullOrWhiteSpace(shdgoc)) shdgoc = GetVal(tthdlquan, "SHDon");
            }

            string mccqt = GetVal(hdon, "MCCQT");
            DateTime? nky = ParseDate(GetVal(hdon, "SigningTime"));

            string nbmst = GetVal(nban, "MST");
            string nbten = GetVal(nban, "Ten");
            string nbdchi = GetVal(nban, "DChi");
            string nbstkhoan = GetVal(nban, "STKNHang");
            string nbtnhang = GetVal(nban, "TNHang");
            string nbsdthoai = GetVal(nban, "SDThoai");
            string nbwebsite = GetVal(nban, "Website");

            string nmmst = GetVal(nmua, "MST");
            string nmcmnd = GetVal(nmua, "CMND");
            string nmten = GetVal(nmua, "Ten");
            string nmtnmua = GetVal(nmua, "HVTNMHang");
            if (string.IsNullOrWhiteSpace(nmten)) nmten = nmtnmua;
            string nmdchi = GetVal(nmua, "DChi");
            string nmstkhoan = GetVal(nmua, "STKNHang");

            string normComp = (companyTaxCode ?? "").Trim();
            string invType = !string.IsNullOrWhiteSpace(forcedInvoiceType)
                ? forcedInvoiceType
                : (!string.IsNullOrWhiteSpace(normComp) && nbmst.Equals(normComp, StringComparison.OrdinalIgnoreCase)
                    ? "SOLD"
                    : "PURCHASE");

            decimal tgtcthue = ParseDec(GetVal(ttoan, "TgTCThue"));
            decimal tgtthue = ParseDec(GetVal(ttoan, "TgTThue"));
            decimal ttcktmai = ParseDec(GetVal(ttoan, "TTCKTMai"));
            decimal tgtttbso = ParseDec(GetVal(ttoan, "TgTTTBSo"));
            string tgtttbchu = GetVal(ttoan, "TgTTTBChu");
            decimal tgtphi = 0m;
            var dslphi = FindDescendant(ttoan, "DSLPhi");
            if (dslphi != null)
            {
                foreach (var lp in FindDescendants(dslphi, "LPhi"))
                    tgtphi += ParseDec(GetVal(lp, "TPhi"));
            }

            var lines = new List<FdiInvoiceLine>();
            if (dshhdvu != null)
            {
                int idx = 1;
                foreach (var hhdvu in FindDescendants(dshhdvu, "HHDVu"))
                {
                    int stt = (int)ParseDec(GetVal(hhdvu, "STT"));
                    if (stt <= 0) stt = idx;
                    int tchat = (int)ParseDec(GetVal(hhdvu, "TChat"));
                    if (tchat <= 0) tchat = 1;

                    string tsuatStr = GetVal(hhdvu, "TSuat");
                    var (label, rate) = NormalizeTaxRate(tsuatStr);
                    decimal thtien = ParseDec(GetVal(hhdvu, "ThTien"));
                    decimal tthue = ParseDec(GetVal(hhdvu, "TThue"));
                    if (tthue == 0) tthue = FindExtraDecimal(hhdvu, "TThue", "Tiền thuế");
                    if (tthue == 0 && rate > 0 && tchat != 4)
                        tthue = Math.Round(thtien * rate / 100m, 0, MidpointRounding.AwayFromZero);

                    lines.Add(new FdiInvoiceLine
                    {
                        Stt = stt,
                        Tchat = tchat,
                        Mhhdvu = GetVal(hhdvu, "MHHDVu"),
                        Ten = GetVal(hhdvu, "THHDVu"),
                        Dvtinh = GetVal(hhdvu, "DVTinh"),
                        Sluong = ParseDec(GetVal(hhdvu, "SLuong")),
                        Dgia = ParseDec(GetVal(hhdvu, "DGia")),
                        Tlckhau = ParseDec(GetVal(hhdvu, "TLCKhau")),
                        Stckhau = ParseDec(GetVal(hhdvu, "STCKhau")),
                        Ltsuat = label,
                        Tsuat = rate,
                        Thtien = thtien,
                        Tthue = tthue
                    });
                    idx++;
                }
            }

            if (tgtcthue == 0 && lines.Count > 0)
                tgtcthue = lines.Where(x => x.Tchat != 4).Sum(x => x.Thtien);
            if (tgtthue == 0 && lines.Count > 0)
                tgtthue = lines.Where(x => x.Tchat != 4).Sum(x => x.Tthue);
            if (tgtttbso == 0)
                tgtttbso = tgtcthue + tgtthue + tgtphi - ttcktmai;

            return new FdiInvoice
            {
                CompanyTaxCode = normComp,
                InvoiceType = invType,
                Khmshdon = khmshdon,
                Khhdon = khhdon,
                Shdon = shdon,
                Tdlap = tdlap,
                Nky = nky,
                Mhdon = mccqt,
                Thttoan = thttoan,
                Dvtte = dvtte,
                Tgia = tgia,
                Nbmst = nbmst,
                Nbten = nbten,
                Nbdchi = nbdchi,
                Nbstkhoan = nbstkhoan,
                Nbtnhang = nbtnhang,
                Nbsdthoai = nbsdthoai,
                Nbwebsite = nbwebsite,
                Nmmst = nmmst,
                Nmcmnd = nmcmnd,
                Nmten = nmten,
                Nmtnmua = nmtnmua,
                Nmdchi = nmdchi,
                Nmstkhoan = nmstkhoan,
                Tgtcthue = tgtcthue,
                Tgtthue = tgtthue,
                Ttcktmai = ttcktmai,
                Tgtphi = tgtphi,
                Tgtttbso = tgtttbso,
                Tgtttbchu = tgtttbchu,
                Tthai = tthai,
                Ttxly = 5,
                Khmshdgoc = khmshdgoc,
                Khhdgoc = khhdgoc,
                Shdgoc = shdgoc,
                IsNotForDeclaration = tthai == 4 || tthai == 6,
                Source = "XML_IMPORT",
                Lines = lines
            };
        }

        public string RenderInvoiceHtml(FdiInvoice inv)
        {
            static string E(string? s) => WebUtility.HtmlEncode(s ?? "");
            string stateLabel = GetInvoiceStatusText(inv.Tthai);
            var sb = new StringBuilder();
            sb.Append($@"<!DOCTYPE html>
<html lang=""vi"">
<head>
<meta charset=""utf-8"">
<title>Hóa đơn {E(inv.Khmshdon)}{E(inv.Khhdon)} - {E(inv.Shdon)}</title>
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
<div class=""no-print"" style=""text-align:right;margin-bottom:10px;"">
  <button onclick=""window.print()"" style=""padding:8px 16px;background:#1d4ed8;color:#fff;border:none;border-radius:6px;cursor:pointer;font-weight:bold;"">In / Lưu thành PDF</button>
</div>
<div class=""box"">
  <div class=""head"">
    <div>
      <strong style=""font-size:15px;"">{E(inv.Nbten)}</strong><br>
      Mã số thuế: <strong>{E(inv.Nbmst)}</strong><br>
      Địa chỉ: {E(inv.Nbdchi)}<br>
      {(string.IsNullOrWhiteSpace(inv.Nbstkhoan) ? "" : $"Số tài khoản: {E(inv.Nbstkhoan)} {E(inv.Nbtnhang)}<br>")}
    </div>
    <div style=""text-align:right;min-width:170px;line-height:1.6;"">
      Mẫu số: <strong>{E(inv.Khmshdon)}</strong><br>
      Ký hiệu: <strong>{E(inv.Khhdon)}</strong><br>
      Số: <strong style=""color:#b91c1c;font-size:16px;"">{E(inv.Shdon)}</strong>
    </div>
  </div>
  <div class=""title"">HÓA ĐƠN GIÁ TRỊ GIA TĂNG</div>
  <div class=""sub"">Ngày {inv.Tdlap:dd} tháng {inv.Tdlap:MM} năm {inv.Tdlap:yyyy} {(string.IsNullOrWhiteSpace(inv.Mhdon) ? "" : $"— Mã CQT: {E(inv.Mhdon)}")}</div>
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

            if (inv.Lines.Count == 0)
            {
                sb.Append(@"<tr><td colspan=""8"" class=""c"" style=""color:#64748b;"">(Chưa đồng bộ chi tiết dòng hàng)</td></tr>");
            }
            else
            {
                foreach (var l in inv.Lines)
                {
                    sb.Append($@"
      <tr>
        <td class=""c"">{l.Stt}</td>
        <td>{E(l.Ten)}</td>
        <td class=""c"">{E(l.Dvtinh)}</td>
        <td class=""r"">{l.Sluong:N2}</td>
        <td class=""r"">{l.Dgia:N0}</td>
        <td class=""r"">{l.Thtien:N0}</td>
        <td class=""c"">{E(l.Ltsuat)}</td>
        <td class=""r"">{l.Tthue:N0}</td>
      </tr>");
                }
            }

            sb.Append($@"
    </tbody>
  </table>
  <table class=""totals"" style=""margin-top:10px;width:100%;"">
    <tr><td class=""r"">Cộng tiền hàng chưa thuế:</td><td class=""r"" style=""width:160px;""><strong>{inv.Tgtcthue:N0} {E(inv.Dvtte)}</strong></td></tr>
    <tr><td class=""r"">Tiền thuế GTGT:</td><td class=""r""><strong>{inv.Tgtthue:N0} {E(inv.Dvtte)}</strong></td></tr>
    {(inv.Ttcktmai > 0 ? $"<tr><td class=\"r\">Chiết khấu thương mại:</td><td class=\"r\"><strong>-{inv.Ttcktmai:N0} {E(inv.Dvtte)}</strong></td></tr>" : "")}
    <tr><td class=""r"" style=""font-size:15px;"">Tổng cộng tiền thanh toán:</td><td class=""r"" style=""font-size:15px;color:#b91c1c;""><strong>{inv.Tgtttbso:N0} {E(inv.Dvtte)}</strong></td></tr>
  </table>
  <div class=""sign"">
    <div><strong>Người mua hàng</strong><br><i>(Ký, ghi rõ họ tên)</i></div>
    <div><strong>Người bán hàng</strong><br><i>(Ký số ngày {(inv.Nky ?? inv.Tdlap):dd/MM/yyyy})</i></div>
  </div>
</div>
</body>
</html>");
            return sb.ToString();
        }

        public async Task<(string? HtmlPath, string? PdfPath)> WriteHtmlAndPdfAsync(
            FdiInvoice inv,
            string targetFolder,
            bool createHtml,
            bool createPdf)
        {
            Directory.CreateDirectory(targetFolder);
            string baseName = SanitizeFileName($"{inv.Khmshdon}_{inv.Khhdon}_{inv.Shdon}");
            string htmlPath = Path.Combine(targetFolder, $"{baseName}.html");
            string pdfPath = Path.Combine(targetFolder, $"{baseName}.pdf");

            string html = RenderInvoiceHtml(inv);
            if (createHtml || createPdf)
            {
                await File.WriteAllTextAsync(htmlPath, html, Encoding.UTF8);
            }

            string? finalPdf = null;
            if (createPdf)
            {
                string? browserExe = FindChromiumExecutable();
                if (browserExe != null)
                {
                    bool ok = await ConvertHtmlToPdfAsync(browserExe, htmlPath, pdfPath);
                    if (ok && File.Exists(pdfPath))
                        finalPdf = pdfPath;
                }

                if (!createHtml && File.Exists(htmlPath))
                {
                    try { File.Delete(htmlPath); } catch { }
                    htmlPath = "";
                }
            }

            return (createHtml ? htmlPath : null, finalPdf);
        }

        private static string? FindChromiumExecutable()
        {
            string[] candidates =
            {
                @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
                @"C:\Program Files\Google\Chrome\Application\chrome.exe"
            };
            return candidates.FirstOrDefault(File.Exists);
        }

        private static async Task<bool> ConvertHtmlToPdfAsync(string exePath, string htmlPath, string pdfPath)
        {
            try
            {
                string uri = new Uri(htmlPath).AbsoluteUri;
                var psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = $"--headless --disable-gpu --no-pdf-header-footer --print-to-pdf=\"{pdfPath}\" \"{uri}\"",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                };
                using var proc = Process.Start(psi);
                if (proc == null) return false;
                await proc.WaitForExitAsync();
                return proc.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        }

        public static string GetInvoiceStatusText(int tthai) => tthai switch
        {
            2 => "Hóa đơn thay thế",
            3 => "Hóa đơn điều chỉnh",
            4 => "Đã bị thay thế",
            5 => "Đã bị điều chỉnh",
            6 => "Đã bị hủy",
            _ => "Hóa đơn mới"
        };

        public static (string Label, decimal Rate) NormalizeTaxRate(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return ("10%", 10m);
            string s = raw.Trim().ToUpperInvariant();
            if (s.Contains("KCT")) return ("KCT", 0m);
            if (s.Contains("KKKNT")) return ("KKKNT", 0m);
            if (s.Contains("KHAC")) return ("KHAC", 0m);

            string numOnly = s.Replace("%", "").Trim();
            if (decimal.TryParse(numOnly, NumberStyles.Any, CultureInfo.InvariantCulture, out var rate))
            {
                if (rate > 0 && rate < 1) rate *= 100m;
                return ($"{rate:0.#}%", rate);
            }
            return (s, 0m);
        }

        private static string SanitizeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name;
        }

        private static XElement? FindDescendant(XElement? parent, string localName) =>
            parent?.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase));

        private static IEnumerable<XElement> FindDescendants(XElement? parent, string localName) =>
            parent == null ? Enumerable.Empty<XElement>() : parent.Descendants().Where(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase));

        private static string GetVal(XElement? parent, string localName)
        {
            if (parent == null) return "";
            var el = parent.Elements().FirstOrDefault(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase))
                  ?? parent.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase));
            return el?.Value.Trim() ?? "";
        }

        private static decimal FindExtraDecimal(XElement hhdvu, params string[] keys)
        {
            var ttkhac = FindDescendant(hhdvu, "TTKhac");
            if (ttkhac == null) return 0m;
            foreach (var ttin in FindDescendants(ttkhac, "TTin"))
            {
                string ttruong = GetVal(ttin, "TTruong");
                if (keys.Any(k => ttruong.Contains(k, StringComparison.OrdinalIgnoreCase)))
                    return ParseDec(GetVal(ttin, "DLieu"));
            }
            return 0m;
        }

        private static decimal ParseDec(string? raw) =>
            !string.IsNullOrWhiteSpace(raw) && decimal.TryParse(raw.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var val) ? val : 0m;

        private static DateTime? ParseDate(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            if (DateTime.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dt))
                return dt;
            if (DateTime.TryParseExact(raw.Trim(), new[] { "yyyy-MM-dd", "dd/MM/yyyy", "yyyy-MM-ddTHH:mm:ss" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                return dt;
            return null;
        }
    }
}
