using System.Net;
using System.Text.RegularExpressions;

namespace FdiEInvoice.Core.Services.OriginalInvoice;

// Chỉ gửi yêu cầu HTTPS đến các cổng đã biết. Không dùng URL tùy ý trong XML làm địa chỉ máy chủ.
internal sealed record OriginalInvoicePortal(
    string Provider,
    Uri Origin,
    string Page,
    string Image,
    string Action,
    string ChallengeKind = "IMAGE")
{
    public static OriginalInvoicePortal? Resolve(string? provider, string seller, string? url)
    {
        seller = seller.Trim();
        if (!Regex.IsMatch(seller, @"\A[0-9]{10}(?:-?[0-9]{3})?\z")) return null;
        switch (provider?.ToLowerInvariant())
        {
            case "easyinvoice":
                var suffix = Uri.TryCreate(url, UriKind.Absolute, out var easy) &&
                    easy.Host.Equals(seller + "hd.easyinvoice.com.vn", StringComparison.OrdinalIgnoreCase) ? ".com.vn" : ".vn";
                return new("easyinvoice", new($"https://{seller}hd.easyinvoice{suffix}"),
                    "/Search/Index", "/Captcha/Show", "/Search/Search");
            case "vnpt":
                Uri vnptOrigin = new($"https://{seller}-tt78.vnpt-invoice.com.vn");
                if (Uri.TryCreate(url, UriKind.Absolute, out var customVnpt) &&
                    customVnpt.Scheme is "https" or "http" &&
                    customVnpt.IsDefaultPort &&
                    string.IsNullOrEmpty(customVnpt.UserInfo) &&
                    customVnpt.Host.EndsWith(".vnpt-invoice.com.vn", StringComparison.OrdinalIgnoreCase) &&
                    Regex.IsMatch(customVnpt.Host, @"\A[a-z0-9-]+\.vnpt-invoice\.com\.vn\z", RegexOptions.IgnoreCase))
                {
                    vnptOrigin = new($"https://{customVnpt.Host.ToLowerInvariant()}");
                }
                return new("vnpt", vnptOrigin,
                    "/HomeNoLogin/SearchByFkey/", "/Captcha/Show", "/HomeNoLogin/SearchByFkey");
            case "thaison":
                var host = seller switch
                {
                    "0303490096" => "einvoice.vng.com.vn",
                    "0318836678" => "invoice.zaloplatforms.vn",
                    _ => null
                };
                return host == null ? null : new("thaison", new("https://" + host), "/", "/Captcha", "/xem-hoa-don");
            case "visnam":
                return new("visnam", new("https://tracuu.vin-hoadon.com"),
                    "/", "/api/services/hddt/TraCuuHoaDon/RefreshCaptcha", "/api/services/hddt/TraCuuHoaDon/TraCuu");
            case "pvoil":
                return new("pvoil", new("https://hoadon.pvoil.vn"),
                    "/Invoice/search", "/Captcha/Show", "/Invoice/search");
            case "viettel":
                return new("viettel", new("https://vinvoice.viettel.vn"),
                    "/utilities/invoice-search",
                    "/api/services/einvoiceuaa/api/captcha/generate",
                    "/api/services/einvoiceuaa/api/captcha/verify",
                    ChallengeKind: "SLIDER");
            default:
                return null;
        }
    }

    public FormUrlEncodedContent Submission(string key, string answer, string? token, string? sellerTaxCode = null)
    {
        Dictionary<string, string> values = Provider switch
        {
            "easyinvoice" => new()
            {
                ["typeSearch"] = "",
                ["FKey"] = key,
                ["Capcha"] = answer,
                ["TaxCode"] = (sellerTaxCode ?? "").Trim()
            },
            "vnpt" => new() { ["strFkey"] = key, ["captch"] = answer },
            "thaison" => new() { ["MA_NHAN_HOA_DON"] = key, ["captchaCode"] = answer },
            "pvoil" => new() { ["TT78"] = "true", ["key"] = key, ["captch"] = answer },
            _ => throw new NotSupportedException()
        };
        if (!string.IsNullOrEmpty(token)) values["__RequestVerificationToken"] = token;
        return new(values);
    }

    public (string Token, string HtmlBase64)? TryExtractEasyInvoiceAvailableHtmlPayload(string html)
    {
        if (Provider != "easyinvoice") return null;
        var invMatch = Match(html, """<input\b[^>]*\bid=["']InvData["'][^>]*\bvalue=["']([^"']+)["']""");
        if (!invMatch.Success)
            invMatch = Match(html, """<input\b[^>]*\bvalue=["']([^"']+)["'][^>]*\bid=["']InvData["']""");
        if (!invMatch.Success) return null;

        var tokenMatch = Match(html, """\bshowInv\(\s*data\.str\s*,[^;]{1,2048}?,\s*["']([^"']+)["']\s*\)""");
        if (!tokenMatch.Success)
            tokenMatch = Match(html, """\bdownloadPdfAndFileAttachFromAvailableHtml\(\s*['"]([^'"]+)['"]""");
        if (!tokenMatch.Success) return null;

        string json = WebUtility.HtmlDecode(invMatch.Groups[1].Value);
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("str", out var strEl) || strEl.ValueKind != System.Text.Json.JsonValueKind.String)
            return null;
        string invHtml = strEl.GetString() ?? "";
        if (string.IsNullOrWhiteSpace(invHtml)) return null;

        string token = WebUtility.HtmlDecode(tokenMatch.Groups[1].Value);
        string htmlBase64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(invHtml));
        return (token, htmlBase64);
    }

    private static Match Match(string html, string pattern) =>
        Regex.Match(html, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(500));

    public string? FormToken(string html)
    {
        if (!html.Contains(Action, StringComparison.OrdinalIgnoreCase) ||
            !html.Contains(Image, StringComparison.OrdinalIgnoreCase)) throw Changed();
        var token = Match(html, """<input\b[^>]*\bname=["']__RequestVerificationToken["'][^>]*\bvalue=["']([^"']+)["']""");
        if (!token.Success && Provider == "thaison") throw Changed();
        return token.Success ? WebUtility.HtmlDecode(token.Groups[1].Value) : null;
    }

    public static InvalidOperationException Changed() =>
        new("Chưa lấy được PDF từ phản hồi của hãng. Mở trang tra cứu để kiểm tra và tải PDF lên.");

    // Chỉ đọc dữ liệu và liên kết tải trong kết quả. Không thực thi HTML/JavaScript của hãng.
    public string DownloadPath(string html, string key)
    {
        var message = WebUtility.HtmlDecode(Match(html, """<input\b[^>]*\bid=["']msg["'][^>]*\bvalue=["']([^"']*)""").Groups[1].Value);
        if (message.Contains("không tìm thấy", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Không tìm thấy hóa đơn. Kiểm tra lại mã tra cứu.");
        if (Match(message, @"captcha|capcha|mã xác (?:nhận|thực)|mã bảo (?:vệ|mật)").Success ||
            html.Contains("Nhập đúng mã capcha", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Mã xác nhận không đúng hoặc đã hết hạn. Nhập mã trong ảnh mới.");

        if (Provider == "easyinvoice")
        {
            // Trang kết quả truyền token vào tham số cuối của showInv(..., model, token) hoặc downloadPdfAndFileAttachFromAvailableHtml(token).
            var token = Match(html, """\bshowInv\(\s*data\.str\s*,[^;]{1,2048}?,\s*model\s*,\s*["']([^"']+)["']\s*\)""");
            if (!token.Success)
                token = Match(html, """\bdownload(?:FileFromHtml|Pdf|PdfAndFileAttachFromAvailableHtml)\(\s*['"]([^'"]+)['"]""");
            if (token.Success)
                return "/Invoice/DownloadPdf?token=" + Uri.EscapeDataString(WebUtility.HtmlDecode(token.Groups[1].Value));
        }

        // Không lấy PDF hướng dẫn ở đầu hoặc cuối trang, kể cả khi hãng trả lại biểu mẫu lỗi.
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in Regex.Matches(html, """\b(?:href|src|data-url|data-href)\s*=\s*["']([^"'<>]+)["']""",
            RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(500)))
        {
            if (m.Groups[1].Length > 8192 ||
                !Uri.TryCreate(Origin, WebUtility.HtmlDecode(m.Groups[1].Value), out var link) ||
                link.GetLeftPart(UriPartial.Authority) != Origin.GetLeftPart(UriPartial.Authority)) continue;
            var download = Provider switch
            {
                "thaison" => @"^/(?:Download/(?:Download|Tai|Get|Export)[\w-]*(?:pdf|zip|File|Invoice|HoaDon)|tai-(?:file-)?hoa-don|(?:tai|download)-(?:hoa-don-)?(?:pdf|zip))(?:/|$)",
                "vnpt" => @"^/(?:HomeNoLogin/download(?:PDF|Zip)|Invoice/Download)(?:/|$)",
                "pvoil" => @"^/Invoice/DownloadPDF(?:/|$)",
                _ => @"^/Invoice/Download(?:Pdf)?(?:/|$)"
            };
            if (Match(link.AbsolutePath, download).Success)
                paths.Add(link.PathAndQuery);
        }
        if (paths.Count == 1) return paths.Single();
        if (paths.Count > 1) throw Changed();

        if (Provider == "pvoil")
        {
            var m = Match(WebUtility.HtmlDecode(html), """ajxCall4Portal\(\s*['"]([^'"]+)['"]\s*,\s*['"]([^'"]+)['"]""");
            if (m.Success)
                return "/Invoice/DownloadPDF?id=" + Uri.EscapeDataString(m.Groups[1].Value) + "&pattern=" + Uri.EscapeDataString(m.Groups[2].Value);
        }

        if (Provider == "vnpt")
        {
            foreach (Match m in Regex.Matches(WebUtility.HtmlDecode(html), """\b(?:downloadPDF|downloadZip|download|printInvoice|printScr|ajxCall4Portal)\(\s*['"]([^'"]+)['"](?:\s*,\s*['"]([^'"]*)['"]\s*,\s*['"]([^'"]*)['"])?""",
                RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(500)))
            {
                var checkCode = m.Groups[1].Value;
                if (string.IsNullOrWhiteSpace(checkCode) || checkCode.Contains(" + ")) continue;
                bool hasFileArgs = m.Groups[2].Success && !m.Value.StartsWith("ajxCall4Portal", StringComparison.OrdinalIgnoreCase);
                var fkey = hasFileArgs ? m.Groups[2].Value : key;
                var name = hasFileArgs ? m.Groups[3].Value : "";
                paths.Add("/HomeNoLogin/downloadPDF?checkCode=" + Uri.EscapeDataString(checkCode)
                    + "&fkey=" + Uri.EscapeDataString(fkey) + "&nameCus=" + Uri.EscapeDataString(name));
            }
            if (paths.Count == 1) return paths.Single();
            if (paths.Count > 1) throw Changed();
        }

        if (html.Contains(Action, StringComparison.OrdinalIgnoreCase) || html.Contains("captcha", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Hãng chưa xác nhận mã. Kiểm tra mã tra cứu và nhập lại mã trong ảnh mới.");
        throw Changed();
    }
}
