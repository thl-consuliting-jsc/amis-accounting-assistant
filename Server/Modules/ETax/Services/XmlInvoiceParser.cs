using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using System.Text.Json;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services.OriginalInvoice;

namespace FdiEInvoice.Core.Services
{
    public class XmlInvoiceParser
    {
        public List<FdiInvoiceEntity> ParseFromStream(
            Stream stream,
            string fileName,
            string companyTaxCode,
            string? saveFolder = null,
            string? forcedInvoiceType = null)
        {
            var results = new List<FdiInvoiceEntity>();
            string ext = Path.GetExtension(fileName).ToLowerInvariant();

            if (ext == ".zip")
            {
                using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
                foreach (var entry in archive.Entries)
                {
                    if (entry.Length == 0) continue;
                    string entryExt = Path.GetExtension(entry.Name).ToLowerInvariant();
                    if (entryExt is ".xml" or ".zip")
                    {
                        using var ms = new MemoryStream();
                        using (var es = entry.Open()) es.CopyTo(ms);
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
                            string subDir = Path.Combine(saveFolder, inv.InvoiceType.ToLowerInvariant(), $"{inv.Tdlap ?? DateTime.Today:yyyy_MM}");
                            Directory.CreateDirectory(subDir);
                            string safeName = Sanitize($"{inv.Khmshdon}_{inv.Khhdon}_{inv.Shdon}.xml");
                            string fullPath = Path.Combine(subDir, safeName);
                            File.WriteAllBytes(fullPath, bytes);
                            inv.FileName = safeName;
                            inv.FolderUrl = subDir;
                        }
                        catch { }
                    }
                    results.Add(inv);
                }
            }

            return results;
        }

        public FdiInvoiceEntity? ParseSingleXml(Stream xmlStream, string companyTaxCode, string? forcedInvoiceType = null)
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

            int khmshdon = (int)ParseDouble(GetVal(ttchung, "KHMSHDon"));
            if (khmshdon <= 0) khmshdon = 1;
            string khhdon = GetVal(ttchung, "KHHDon");
            int shdon = InvoiceStateMachine.ParseInvoiceNumber(GetVal(ttchung, "SHDon"));
            DateTime tdlap = ParseDate(GetVal(ttchung, "NLap")) ?? DateTime.Today;

            string dvtte = GetVal(ttchung, "DVTTe");
            if (string.IsNullOrWhiteSpace(dvtte)) dvtte = "VND";
            double tgia = ParseDouble(GetVal(ttchung, "TGia"));
            if (tgia <= 0) tgia = 1.0;

            var tthdlquan = FindDescendant(ttchung, "TTHDLQuan");
            int tthai = 1;
            string? khmshdgoc = null, khhdgoc = null;
            int? shdgoc = null;
            if (tthdlquan != null)
            {
                string lq = GetVal(tthdlquan, "TChat");
                if (string.IsNullOrWhiteSpace(lq)) lq = GetVal(tthdlquan, "TCHDon");
                if (lq == "1") tthai = 2;
                else if (lq == "2") tthai = 3;

                khmshdgoc = GetVal(tthdlquan, "KHMSHDonHDGoc");
                if (string.IsNullOrWhiteSpace(khmshdgoc)) khmshdgoc = GetVal(tthdlquan, "KHMSHDCLQuan");
                khhdgoc = GetVal(tthdlquan, "KHHDonHDGoc");
                if (string.IsNullOrWhiteSpace(khhdgoc)) khhdgoc = GetVal(tthdlquan, "KHHDCLQuan");
                if (string.IsNullOrWhiteSpace(khhdgoc)) khhdgoc = GetVal(tthdlquan, "KHHDon");
                int origNo = InvoiceStateMachine.ParseInvoiceNumber(GetVal(tthdlquan, "SHDonHDGoc"));
                if (origNo <= 0) origNo = InvoiceStateMachine.ParseInvoiceNumber(GetVal(tthdlquan, "SHDCLQuan"));
                if (origNo <= 0) origNo = InvoiceStateMachine.ParseInvoiceNumber(GetVal(tthdlquan, "SHDon"));
                if (origNo > 0) shdgoc = origNo;
            }

            string nbmst = GetVal(nban, "MST");
            string normComp = (companyTaxCode ?? "").Trim();
            string invType = !string.IsNullOrWhiteSpace(forcedInvoiceType)
                ? forcedInvoiceType
                : (!string.IsNullOrWhiteSpace(normComp) && nbmst.Equals(normComp, StringComparison.OrdinalIgnoreCase)
                    ? "SOLD"
                    : "PURCHASE");

            double tgtcthue = ParseDouble(GetVal(ttoan, "TgTCThue"));
            double tgtthue = ParseDouble(GetVal(ttoan, "TgTThue"));
            string ttcktmaiText = GetVal(ttoan, "TTCKTMai");
            double? ttcktmai = string.IsNullOrWhiteSpace(ttcktmaiText) ? null : ParseDouble(ttcktmaiText);
            double tgtttbso = ParseDouble(GetVal(ttoan, "TgTTTBSo"));
            double tgtphi = 0;
            var dslphi = FindDescendant(ttoan, "DSLPhi");
            if (dslphi != null)
            {
                foreach (var lp in FindDescendants(dslphi, "LPhi"))
                    tgtphi += ParseDouble(GetVal(lp, "TPhi"));
            }

            var lines = new List<HdHhdVuEntity>();
            if (dshhdvu != null)
            {
                int idx = 1;
                foreach (var item in FindDescendants(dshhdvu, "HHDVu"))
                {
                    int stt = (int)ParseDouble(GetVal(item, "STT"));
                    if (stt <= 0) stt = idx;
                    int tchat = (int)ParseDouble(GetVal(item, "TChat"));
                    if (tchat <= 0) tchat = 1;

                    var (label, rate) = NormalizeTaxRate(GetVal(item, "TSuat"));
                    double thtien = ParseDouble(GetVal(item, "ThTien"));
                    double tthue = ParseDouble(GetVal(item, "TThue"));
                    if (tthue == 0) tthue = FindExtraDouble(item, "TThue", "Tiền thuế");
                    if (tthue == 0 && rate > 0 && tchat != 4)
                        tthue = (double)Math.Round((decimal)thtien * (decimal)rate / 100m, 0, MidpointRounding.AwayFromZero);

                    lines.Add(new HdHhdVuEntity
                    {
                        Stt = stt,
                        Tchat = tchat,
                        Mhhdvu = GetVal(item, "MHHDVu"),
                        Ten = GetVal(item, "THHDVu"),
                        Dvtinh = GetVal(item, "DVTinh"),
                        Sluong = ParseDouble(GetVal(item, "SLuong")),
                        Dgia = ParseDouble(GetVal(item, "DGia")),
                        Tlckhau = ParseNullableDouble(GetVal(item, "TLCKhau")),
                        Stckhau = ParseDouble(GetVal(item, "STCKhau")),
                        Ltsuat = label,
                        Tsuat = label is "KCT" or "KKKNT" or "KHAC" ? null : rate / 100.0,
                        Thtien = thtien,
                        Tthue = tthue,
                        Dvtte = dvtte,
                        Tgia = tgia,
                        Sxep = idx
                    });
                    idx++;
                }
            }

            if (tgtcthue == 0 && lines.Count > 0)
                tgtcthue = lines.Where(x => x.Tchat != 4).Sum(x => x.Thtien ?? 0);
            if (tgtthue == 0 && lines.Count > 0)
                tgtthue = lines.Where(x => x.Tchat != 4).Sum(x => x.Tthue ?? 0);
            if (tgtttbso == 0)
                tgtttbso = tgtcthue + tgtthue + tgtphi - (ttcktmai ?? 0);

            string nmten = GetVal(nmua, "Ten");
            string nmtnmua = GetVal(nmua, "HVTNMHang");
            if (string.IsNullOrWhiteSpace(nmten)) nmten = nmtnmua;

            var commonExtras = FindDescendant(ttchung, "TTKhac");
            var invoiceExtras = dlhdon.Elements().FirstOrDefault(e => e.Name.LocalName == "TTKhac");
            string lookupCode = FindExtraText(commonExtras, "Mã tra cứu", "Mã tra cứu hóa đơn", "SearchKey", "MTCCU");
            if (string.IsNullOrWhiteSpace(lookupCode))
                lookupCode = FindExtraText(invoiceExtras, "Mã tra cứu", "Mã tra cứu hóa đơn", "SearchKey", "MTCCU");
            string lookupUrl = FindExtraText(commonExtras, "PortalLink", "Trangtracuu", "ĐCTC", "DC TC");
            if (string.IsNullOrWhiteSpace(lookupUrl))
                lookupUrl = FindExtraText(invoiceExtras, "PortalLink", "Trangtracuu", "ĐCTC", "DC TC");
            string providerTaxCode = GetVal(ttchung, "MSTTCGP");
            string provider = providerTaxCode is "0106870211" or "0312303803" ? "tvan_wintech" : "";
            if (string.IsNullOrWhiteSpace(lookupUrl) && provider == "tvan_wintech")
                lookupUrl = "https://tracuuhoadon.vietinvoice.vn/";
            if (providerTaxCode == "0101243150")
            {
                provider = "tvan_misa";
                if (string.IsNullOrWhiteSpace(lookupUrl)) lookupUrl = "https://www.meinvoice.vn/tra-cuu";
                if (string.IsNullOrWhiteSpace(lookupCode)) lookupCode = dlhdon.Attribute("Id")?.Value ?? "";
            }
            var cqtSignature = FindDescendant(hdon, "CQT");
            string cqtSigningTime = GetVal(cqtSignature, "SigningTime");

            var entity = new FdiInvoiceEntity
            {
                CompanyTaxCode = normComp,
                InvoiceType = invType,
                Khmshdon = khmshdon,
                Khhdon = khhdon,
                Shdon = shdon,
                Tdlap = tdlap,
                Nky = GetVal(hdon, "SigningTime"),
                Cqtcks = string.IsNullOrWhiteSpace(cqtSigningTime) ? null : JsonSerializer.Serialize(new { SigningTime = cqtSigningTime }),
                TraCuuKey = lookupCode,
                TraCuuUrl = lookupUrl,
                Tvandnkntt = providerTaxCode,
                Ngcnhat = provider,
                Mhdon = GetVal(hdon, "MCCQT"),
                Dvtte = dvtte,
                Tgia = tgia,
                Thttoan = GetVal(ttchung, "HTTToan"),
                Nbmst = nbmst,
                Nbten = GetVal(nban, "Ten"),
                Nbdchi = GetVal(nban, "DChi"),
                Nbstkhoan = GetVal(nban, "STKNHang"),
                Nbtnhang = GetVal(nban, "TNHang"),
                Nbsdthoai = GetVal(nban, "SDThoai"),
                Nbwebsite = GetVal(nban, "Website"),
                Nmmst = GetVal(nmua, "MST"),
                Nmcmnd = GetVal(nmua, "CMND"),
                Nmten = nmten,
                Nmtnmua = nmtnmua,
                Nmdchi = GetVal(nmua, "DChi"),
                Nmstkhoan = GetVal(nmua, "STKNHang"),
                Tgtcthue = tgtcthue,
                Tgtthue = tgtthue,
                Ttcktmai = ttcktmai,
                Tgtphi = tgtphi,
                Tgtttbso = tgtttbso,
                Tgtttbchu = GetVal(ttoan, "TgTTTBChu"),
                Tthai = tthai,
                Ttxly = 5,
                Khmshdgoc = khmshdgoc,
                Khhdgoc = khhdgoc,
                Shdgoc = shdgoc,
                RelativeInvoices = shdgoc.HasValue ? new List<FdiRelativeInvoiceRefDto>
                {
                    new() { Shdon = shdgoc.Value,
                        Tdlap = ParseDate(GetVal(tthdlquan, "NLHDCLQuan"))
                            ?? ParseDate(GetVal(tthdlquan, "NLapHDGoc")) }
                } : new List<FdiRelativeInvoiceRefDto>(),
                IsNotForDeclaration = tthai == 4 || tthai == 6,
                Lines = lines
            };
            OriginalInvoiceMetadataExtractor.ExtractFromXml(dlhdon, ttchung, entity);
            return entity;
        }

        public static (string Label, double Rate) NormalizeTaxRate(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return ("10%", 10.0);
            string s = raw.Trim().ToUpperInvariant();
            if (s.Contains("KCT")) return ("KCT", 0.0);
            if (s.Contains("KKKNT")) return ("KKKNT", 0.0);
            if (s.Contains("KHAC")) return ("KHAC", 0.0);

            string numOnly = s.Replace("%", "").Trim();
            if (double.TryParse(numOnly, NumberStyles.Any, CultureInfo.InvariantCulture, out var rate))
            {
                if (rate > 0 && rate < 1) rate *= 100.0;
                return ($"{rate:0.#}%", rate);
            }
            return (s, 0.0);
        }

        private static string Sanitize(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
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

        private static double FindExtraDouble(XElement item, params string[] keys)
        {
            var ttkhac = FindDescendant(item, "TTKhac");
            if (ttkhac == null) return 0;
            foreach (var ttin in FindDescendants(ttkhac, "TTin"))
            {
                string name = GetVal(ttin, "TTruong");
                if (keys.Any(k => name.Contains(k, StringComparison.OrdinalIgnoreCase)))
                    return ParseDouble(GetVal(ttin, "DLieu"));
            }
            return 0;
        }

        private static string FindExtraText(XElement? extras, params string[] keys)
        {
            if (extras == null) return "";
            foreach (var ttin in FindDescendants(extras, "TTin"))
            {
                string name = GetVal(ttin, "TTruong");
                if (keys.Any(k => name.Equals(k, StringComparison.OrdinalIgnoreCase)))
                    return GetVal(ttin, "DLieu");
            }
            return "";
        }

        private static double ParseDouble(string? raw) =>
            !string.IsNullOrWhiteSpace(raw) && double.TryParse(raw.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : 0;

        private static double? ParseNullableDouble(string? raw) =>
            string.IsNullOrWhiteSpace(raw) ? null : ParseDouble(raw);

        private static DateTime? ParseDate(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            if (DateTime.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dt)) return dt;
            if (DateTime.TryParseExact(raw.Trim(), new[] { "yyyy-MM-dd", "dd/MM/yyyy", "yyyy-MM-ddTHH:mm:ss" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt)) return dt;
            return null;
        }
    }
}
