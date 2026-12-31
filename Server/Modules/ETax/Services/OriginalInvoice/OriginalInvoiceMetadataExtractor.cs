using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services.OriginalInvoice
{
    public static class OriginalPdfStatuses
    {
        public const string Pending = "PENDING";
        public const string Downloaded = "DOWNLOADED";
        public const string ManualUploaded = "MANUAL_UPLOADED";
        public const string Unsupported = "UNSUPPORTED";
        public const string Failed = "FAILED";
    }

    public sealed record OriginalInvoiceLookup(string Provider, string? Url, string? Key, string SellerTaxCode)
    {
        internal OriginalInvoicePortal? Portal { get; init; }
        public bool SupportsImageChallenge => Portal != null;
        public string? ChallengeKind => Portal?.ChallengeKind;
    }

    /// <summary>
    /// Nhận diện nhà cung cấp HĐĐT và trích xuất URL + Mã tra cứu hóa đơn gốc
    /// theo chuẩn tổng hợp từ app FDI gốc (hỗ trợ 22+ tên trường cttkhac/ttkhac + ngoại lệ BKAV/MISA/VNPT/WinTech).
    /// </summary>
    public static class OriginalInvoiceMetadataExtractor
    {
        private static readonly Regex InvalidFileChars = new(@"[<>:""/\\|?*]", RegexOptions.Compiled);

        private static readonly string[] LookupKeyFieldNames =
        [
            "Mã tra cứu HĐ",
            "Mã tra cứu hóa đơn",
            "transactionid",
            "fkey",
            "matracuu",
            "mtcuu",
            "MTCCU",
            "Mã Kiểm tra",
            "Số bảo mật",
            "Mã tra cứu",
            "Mã số bí mật",
            "Mã bí mật (c6)",
            "Hilo-SearchKey",
            "keysearch",
            "quanly_sobaomat",
            "MNHDon",
            "Mã TC",
            "searchkey"
        ];

        private static readonly string[] LookupUrlFieldNames =
        [
            "PortalLink",
            "Trangtracuu",
            "ĐCTC",
            "DC TC",
            "LinkTraCuu",
            "UrlTraCuu"
        ];

        private static readonly Dictionary<string, string> ProviderDisplayNames = new(StringComparer.OrdinalIgnoreCase)
        {
            ["misa"] = "MISA (meInvoice)",
            ["bkav"] = "BKAV (eHoaDon)",
            ["ts24"] = "TS24 (xuathoadon)",
            ["wintech"] = "WinTech / WinInvoice",
            ["vietinvoice"] = "VietInvoice",
            ["sapo"] = "Sapo Invoice",
            ["vetc"] = "VETC",
            ["grab"] = "Grab",
            ["nacencomm"] = "CA2 E-Invoice (Nacencomm)",
            ["epass"] = "ePass (Giao thông số)",
            ["winmart"] = "WinMart",
            ["fast"] = "Fast (eInvoice)",
            ["thaison"] = "Thái Sơn (E-Invoice)",
            ["vnpt"] = "VNPT Invoice",
            ["viettel"] = "Viettel (vInvoice)",
            ["easyinvoice"] = "EasyInvoice (SoftDreams)",
            ["minvoice"] = "Minvoice",
            ["cyberlotus"] = "CyberLotus",
            ["visnam"] = "Visnam (vin-hoadon)",
            ["smartsign"] = "SmartSign",
            ["hilo"] = "Hilo",
            ["pvoil"] = "PVOIL",
            ["ipos"] = "iPOS",
            ["dalat_hasfarm"] = "Dalat Hasfarm"
        };

        public static string GetProviderDisplayName(string? providerKey) =>
            !string.IsNullOrWhiteSpace(providerKey) && ProviderDisplayNames.TryGetValue(providerKey.Trim(), out var label)
                ? label
                : (providerKey ?? "");

        public static string? ResolveProviderKey(string? tvandnkntt, string? nbmst, string? ngcnhat, string? traCuuUrl)
        {
            string tvan = (tvandnkntt ?? "").Trim();
            int branch = tvan.IndexOf('-');
            if (branch == 10) tvan = tvan[..branch];
            string seller = (nbmst ?? "").Trim();
            string updater = (ngcnhat ?? "").Trim().ToLowerInvariant();
            string url = (traCuuUrl ?? "").Trim().ToLowerInvariant();

            switch (tvan)
            {
                case "0101243150": return "misa";
                case "0101360697": return "bkav";
                case "0100727825": return "fast";
                case "0106713804":
                    if (seller == "2901607139") return "ipos";
                    if (seller == "0312650437") return "grab";
                    if (updater == "tvan_hilo") return "hilo";
                    return null;
                case "0309478306": return "ts24";
                case "0401486901": return "visnam";
                case "0100109106":
                    if (seller == "5800000167-001") return "dalat_hasfarm";
                    if (seller == "0109266456") return "epass";
                    return "viettel";
                case "0312303803":
                case "0106870211":
                    return url.Contains("wininvoice.vn") ? "wintech" : "vietinvoice";
                case "0309612872": return "smartsign";
                case "0107500414": return "vetc";
                case "0106026495": return "minvoice";
                case "0100684378": return "vnpt";
                case "0105987432": return "easyinvoice";
                case "0105232093": return "cyberlotus";
                case "0104918404": return "winmart";
                case "0305795054": return "pvoil";
                case "0103243195": return "sapo";
                case "0101300842": return "thaison";
                case "0103930279": return "nacencomm";
            }

            // Fallback theo ngcnhat hoặc traCuuUrl khi GDT không trả tvandnkntt
            if (updater.Contains("misa") || url.Contains("meinvoice.vn")) return "misa";
            if (updater.Contains("bkav") || url.Contains("ehoadon.vn")) return "bkav";
            if (url.Contains("xuathoadon.vn")) return "ts24";
            if (url.Contains("vietinvoice.vn")) return "vietinvoice";
            if (url.Contains("wininvoice.vn") || updater == "tvan_wintech") return "wintech";
            if (url.Contains("sapo.vn")) return "sapo";
            if (url.Contains("vetc.com.vn")) return "vetc";
            if (url.Contains("einvoice.grab.com") || seller == "0312650437") return "grab";
            if (url.Contains("nacencomm.vn")) return "nacencomm";
            if (url.Contains("giaothongso.com.vn") || seller == "0109266456") return "epass";
            if (url.Contains("winmart.vn")) return "winmart";
            if (url.Contains("vnpt-invoice.com.vn") || updater == "tvan_buuchinhvt") return "vnpt";
            if (url.Contains("vinvoice.viettel.vn")) return "viettel";
            if (url.Contains("easyinvoice")) return "easyinvoice";
            if (url.Contains("minvoice")) return "minvoice";
            if (url.Contains("xcyber.vn") || updater == "tvan_cyberlotus") return "cyberlotus";
            if (url.Contains("einvoice.fast.com.vn")) return "fast";
            if (url.Contains("einvoice.vn") || url.Contains("einvoice.vng.com.vn") || url.Contains("invoice.zaloplatforms.vn")) return "thaison";

            return null;
        }

        public static string BuildCanonicalPdfFileName(FdiInvoiceEntity inv)
        {
            string datePart = inv.Tdlap.HasValue
                ? inv.Tdlap.Value.ToString("yyyyMMdd")
                : "00000000";
            string raw = $"{inv.Nbmst ?? ""}_{datePart}_{inv.Khmshdon}_{inv.Khhdon ?? ""}_{inv.Shdon}.pdf";
            return InvalidFileChars.Replace(raw, "-");
        }

        public static string? BuildDefaultLookupUrl(string? providerKey, string? nbmst, string? traCuuKey, string? currentUrl)
        {
            if (!string.IsNullOrWhiteSpace(currentUrl) &&
                !currentUrl.Contains("Không tìm thấy", StringComparison.OrdinalIgnoreCase))
            {
                return currentUrl.Trim();
            }

            return providerKey?.ToLowerInvariant() switch
            {
                "misa" => "https://www.meinvoice.vn/tra-cuu",
                "bkav" => !string.IsNullOrWhiteSpace(traCuuKey)
                    ? $"https://van.ehoadon.vn/Lookup?InvoiceGUID={Uri.EscapeDataString(traCuuKey.Trim())}"
                    : "https://van.ehoadon.vn/",
                "ts24" => "https://tracuu.xuathoadon.vn/",
                "vietinvoice" => "https://tracuuhoadon.vietinvoice.vn/",
                "wintech" => "https://tracuu.wininvoice.vn/bill",
                "sapo" => "https://www.sapo.vn/tra-cuu-sapo-invoice.html",
                "vetc" => "https://tracuuhoadon.vetc.com.vn/",
                "grab" => "https://vn.einvoice.grab.com/",
                "nacencomm" => "https://ca2einv.nacencomm.vn/",
                "epass" => !string.IsNullOrWhiteSpace(traCuuKey)
                    ? $"https://giaothongso.com.vn/tra-cuu-hoa-don-mtc/{Uri.EscapeDataString(traCuuKey.Trim())}/"
                    : "https://giaothongso.com.vn/",
                "winmart" => "https://hoadon.winmart.vn/",
                "vnpt" => !string.IsNullOrWhiteSpace(nbmst)
                    ? $"https://{nbmst.Trim()}-tt78.vnpt-invoice.com.vn"
                    : null,
                "easyinvoice" => !string.IsNullOrWhiteSpace(nbmst) ? $"http://{nbmst.Trim()}hd.easyinvoice.vn" : null,
                "thaison" when nbmst?.Trim() == "0303490096" => "https://einvoice.vng.com.vn/",
                "thaison" when nbmst?.Trim() == "0318836678" => "https://invoice.zaloplatforms.vn/",
                "fast" => "https://einvoice.fast.com.vn/",
                "viettel" => "https://vinvoice.viettel.vn/utilities/invoice-search",
                "minvoice" => "https://tracuuhoadon.minvoice.com.vn/",
                "cyberlotus" => "https://tracuuhoadon2.xcyber.vn/",
                "visnam" => "https://tracuu.vin-hoadon.com/",
                "smartsign" => "https://tracuuhd.smartsign.com.vn/",
                "hilo" => "https://tracuuhddt78.hilo.com.vn/",
                _ => null
            };
        }

        public static void ExtractFromGdtJson(JsonElement row, FdiInvoiceEntity inv)
        {
            if (row.ValueKind != JsonValueKind.Object) return;

            string tvandnkntt = ReadJsonString(row, "tvandnkntt");
            if (!string.IsNullOrWhiteSpace(tvandnkntt))
                inv.Tvandnkntt = tvandnkntt;

            string ngcnhat = ReadJsonString(row, "ngcnhat");
            if (!string.IsNullOrWhiteSpace(ngcnhat) && string.IsNullOrWhiteSpace(inv.Ngcnhat))
                inv.Ngcnhat = ngcnhat;

            var extras = new List<(string Name, string Value)>();
            CollectJsonExtras(row, "cttkhac", extras);
            CollectJsonExtras(row, "ttkhac", extras);

            if (string.IsNullOrWhiteSpace(inv.TraCuuKey))
                inv.TraCuuKey = FindFirstExtra(extras, LookupKeyFieldNames);

            if (string.IsNullOrWhiteSpace(inv.TraCuuUrl))
                inv.TraCuuUrl = FindFirstExtra(extras, LookupUrlFieldNames);

            ApplyProviderFallbacks(inv, dlhdonId: null);
        }

        public static void ExtractFromXml(XElement dlhdon, XElement? ttchung, FdiInvoiceEntity inv)
        {
            string? msttCGP = ttchung?.Elements().FirstOrDefault(e => e.Name.LocalName == "MSTTCGP")?.Value?.Trim();
            if (!string.IsNullOrWhiteSpace(msttCGP))
                inv.Tvandnkntt = msttCGP;

            var extras = new List<(string Name, string Value)>();
            CollectXmlExtras(ttchung?.Elements().FirstOrDefault(e => e.Name.LocalName == "TTKhac"), extras);
            CollectXmlExtras(dlhdon.Elements().FirstOrDefault(e => e.Name.LocalName == "TTKhac"), extras);

            if (string.IsNullOrWhiteSpace(inv.TraCuuKey))
                inv.TraCuuKey = FindFirstExtra(extras, LookupKeyFieldNames);

            if (string.IsNullOrWhiteSpace(inv.TraCuuUrl))
                inv.TraCuuUrl = FindFirstExtra(extras, LookupUrlFieldNames);

            string? dlhdonId = dlhdon.Attribute("Id")?.Value?.Trim();
            ApplyProviderFallbacks(inv, dlhdonId);
        }

        /// <summary>
        /// Lấy lại nhà cung cấp và mã tra cứu từ XML đã lưu. Dữ liệu đồng bộ từ trước có thể thiếu mã,
        /// hoặc đang giữ mã cơ quan thuế thế chỗ mã tra cứu.
        /// </summary>
        public static void RefreshFromStoredXml(FdiInvoiceEntity inv)
        {
            string? path = FindStoredXmlPath(inv);
            if (path == null) return;
            try
            {
                var dlhdon = XDocument.Load(path).Descendants().FirstOrDefault(e => e.Name.LocalName == "DLHDon");
                if (dlhdon == null) return;
                var source = new FdiInvoiceEntity { Nbmst = inv.Nbmst, Ngcnhat = inv.Ngcnhat, Mhdon = inv.Mhdon };
                ExtractFromXml(dlhdon, dlhdon.Elements().FirstOrDefault(e => e.Name.LocalName == "TTChung"), source);
                if (!string.IsNullOrWhiteSpace(source.Tvandnkntt)) inv.Tvandnkntt = source.Tvandnkntt;
                if (!string.IsNullOrWhiteSpace(source.TraCuuKey)) inv.TraCuuKey = source.TraCuuKey;
                if (!string.IsNullOrWhiteSpace(source.TraCuuUrl)) inv.TraCuuUrl = source.TraCuuUrl;
                if (!string.IsNullOrWhiteSpace(source.OriginalPdfProvider)) inv.OriginalPdfProvider = source.OriginalPdfProvider;
            }
            catch (Exception ex) when (ex is System.Xml.XmlException or System.IO.IOException or UnauthorizedAccessException)
            {
                // XML hỏng thì dùng thông tin đang có trong cơ sở dữ liệu.
            }
        }

        private static string? FindStoredXmlPath(FdiInvoiceEntity inv)
        {
            if (!string.IsNullOrWhiteSpace(inv.FolderUrl) && !string.IsNullOrWhiteSpace(inv.FileName))
            {
                string direct = System.IO.Path.Combine(inv.FolderUrl, inv.FileName);
                if (System.IO.File.Exists(direct)) return direct;
            }

            if (string.IsNullOrWhiteSpace(inv.CompanyTaxCode)) return null;
            string typeLower = string.Equals(inv.InvoiceType, "SOLD", StringComparison.OrdinalIgnoreCase) ? "sold" : "purchase";
            string[] dirs =
            [
                System.IO.Path.Combine(AppContext.BaseDirectory, "FdiEInvoiceData", "XmlStorage", inv.CompanyTaxCode.Trim(), typeLower),
                System.IO.Path.Combine(AppContext.BaseDirectory, "FdiEInvoiceData", "XmlStorage", inv.CompanyTaxCode.Trim())
            ];

            string[] candidates =
            [
                !string.IsNullOrWhiteSpace(inv.FileName)
                    ? (inv.FileName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ? inv.FileName : inv.FileName + ".xml")
                    : "",
                $"{inv.Khmshdon}_{inv.Khhdon}_{inv.Shdon}.xml"
            ];

            foreach (var dir in dirs)
            {
                if (!System.IO.Directory.Exists(dir)) continue;
                foreach (var name in candidates)
                {
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    string candidatePath = System.IO.Path.Combine(dir, name);
                    if (System.IO.File.Exists(candidatePath)) return candidatePath;
                }
            }

            return null;
        }

        /// <summary>Những gì người dùng cần để tự lấy bản gốc trên trang của hãng.</summary>
        public static OriginalInvoiceLookup Lookup(FdiInvoiceEntity inv, string? configuredLookupUrl = null)
        {
            RefreshFromStoredXml(inv);
            string? effectiveUrl = !string.IsNullOrWhiteSpace(configuredLookupUrl) ? configuredLookupUrl.Trim() : inv.TraCuuUrl;
            string? provider = ResolveProviderKey(inv.Tvandnkntt, inv.Nbmst, inv.Ngcnhat, effectiveUrl) ?? inv.OriginalPdfProvider;
            string? url = BuildDefaultLookupUrl(provider, inv.Nbmst, inv.TraCuuKey, effectiveUrl);
            // Đường dẫn lấy từ XML bên ngoài: chỉ nhận địa chỉ web, thiếu http thì thêm.
            if (url != null && !url.Contains("://") && !url.Contains(':')) url = "https://" + url;
            bool web = Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";
            return new(GetProviderDisplayName(provider), web ? uri!.ToString() : null, NeedsLookupKey(inv, provider) ? null : inv.TraCuuKey!.Trim(), inv.Nbmst ?? "")
            {
                Portal = OriginalInvoicePortal.Resolve(provider, inv.Nbmst ?? "", url)
            };
        }

        /// <summary>Chưa có mã tra cứu thật: đang trống, hoặc đang giữ tạm mã cơ quan thuế (trừ hãng dùng đúng MCCQT như WinTech).</summary>
        public static bool NeedsLookupKey(FdiInvoiceEntity inv, string? provider = null)
        {
            if (string.IsNullOrWhiteSpace(inv.TraCuuKey)) return true;
            if (!string.Equals(inv.TraCuuKey.Trim(), inv.Mhdon?.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
            string? resolved = provider ?? ResolveProviderKey(inv.Tvandnkntt, inv.Nbmst, inv.Ngcnhat, inv.TraCuuUrl) ?? inv.OriginalPdfProvider;
            return !string.Equals(resolved, "wintech", StringComparison.OrdinalIgnoreCase);
        }

        public static void ApplyProviderFallbacks(FdiInvoiceEntity inv, string? dlhdonId)
        {
            string? provider = ResolveProviderKey(inv.Tvandnkntt, inv.Nbmst, inv.Ngcnhat, inv.TraCuuUrl);
            if (!string.IsNullOrWhiteSpace(provider))
                inv.OriginalPdfProvider = provider;

            if (string.Equals(provider, "bkav", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(dlhdonId))
            {
                if (string.IsNullOrWhiteSpace(inv.TraCuuKey))
                    inv.TraCuuKey = dlhdonId;
                if (string.IsNullOrWhiteSpace(inv.TraCuuUrl))
                    inv.TraCuuUrl = $"https://van.ehoadon.vn/Lookup?InvoiceGUID={Uri.EscapeDataString(dlhdonId)}";
            }
            else if (string.Equals(provider, "misa", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(inv.TraCuuKey) && !string.IsNullOrWhiteSpace(dlhdonId))
                    inv.TraCuuKey = dlhdonId;
            }
            else if ((string.Equals(inv.Ngcnhat, "tvan_buuchinhvt", StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(inv.Ngcnhat, "tvan_wintech", StringComparison.OrdinalIgnoreCase)) &&
                     string.IsNullOrWhiteSpace(inv.TraCuuKey) &&
                     !string.IsNullOrWhiteSpace(inv.Mhdon))
            {
                inv.TraCuuKey = inv.Mhdon.Trim();
            }

            if (string.IsNullOrWhiteSpace(inv.TraCuuUrl))
            {
                var defUrl = BuildDefaultLookupUrl(provider, inv.Nbmst, inv.TraCuuKey, inv.TraCuuUrl);
                if (!string.IsNullOrWhiteSpace(defUrl))
                    inv.TraCuuUrl = defUrl;
            }
        }

        private static string? FindFirstExtra(List<(string Name, string Value)> extras, string[] candidateNames)
        {
            foreach (var name in candidateNames)
            {
                foreach (var (k, v) in extras)
                {
                    if (string.Equals(k, name, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(v))
                        return v.Trim();
                }
            }
            return null;
        }

        private static void CollectJsonExtras(JsonElement row, string propName, List<(string Name, string Value)> target)
        {
            if (!row.TryGetProperty(propName, out var arr) || arr.ValueKind != JsonValueKind.Array) return;
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                string k = ReadJsonString(item, "ttruong");
                string v = ReadJsonString(item, "dlieu");
                if (!string.IsNullOrWhiteSpace(k) && !string.IsNullOrWhiteSpace(v))
                    target.Add((k.Trim(), v.Trim()));
            }
        }

        private static void CollectXmlExtras(XElement? ttkhac, List<(string Name, string Value)> target)
        {
            if (ttkhac == null) return;
            foreach (var ttin in ttkhac.Descendants().Where(e => e.Name.LocalName == "TTin"))
            {
                string k = ttin.Elements().FirstOrDefault(e => e.Name.LocalName == "TTruong")?.Value?.Trim() ?? "";
                string v = ttin.Elements().FirstOrDefault(e => e.Name.LocalName == "DLieu")?.Value?.Trim() ?? "";
                if (!string.IsNullOrWhiteSpace(k) && !string.IsNullOrWhiteSpace(v))
                    target.Add((k, v));
            }
        }

        private static string ReadJsonString(JsonElement el, string prop)
        {
            if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(prop, out var v)) return "";
            return v.ValueKind switch
            {
                JsonValueKind.String => v.GetString()?.Trim() ?? "",
                JsonValueKind.Number => v.GetRawText(),
                _ => ""
            };
        }
    }
}
