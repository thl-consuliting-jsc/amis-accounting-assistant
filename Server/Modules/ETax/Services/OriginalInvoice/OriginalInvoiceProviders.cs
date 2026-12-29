using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services.OriginalInvoice
{
    public sealed class MisaOriginalInvoiceProvider : IOriginalInvoiceProvider
    {
        public string ProviderKey => "misa";
        public string DisplayName => "MISA (meInvoice)";

        public async Task<OriginalPdfDownloadResult> DownloadPdfAsync(FdiInvoiceEntity invoice, HttpClient http, CancellationToken ct)
        {
            string key = (invoice.TraCuuKey ?? "").Trim();
            if (string.IsNullOrWhiteSpace(key))
                return new(false, null, ProviderKey, null, "Thiếu mã tra cứu MISA meInvoice.");

            string url = $"https://www.meinvoice.vn/tra-cuu/DownloadHandler.ashx?Type=pdf&Code={Uri.EscapeDataString(key)}";
            for (int attempt = 0; attempt < 3; attempt++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Accept.ParseAdd("application/pdf,text/html,*/*;q=0.8");
                using var res = await http.SendAsync(req, ct);
                if (!res.IsSuccessStatusCode) continue;
                var raw = await res.Content.ReadAsByteArrayAsync(ct);
                var (pdf, err) = OriginalPdfValidation.ExtractPdfBytes(raw, DisplayName);
                if (pdf != null)
                    return new(true, pdf, ProviderKey, OriginalInvoiceMetadataExtractor.BuildCanonicalPdfFileName(invoice), null);
                if (attempt == 2) return new(false, null, ProviderKey, null, err);
            }

            return new(false, null, ProviderKey, null, "Không tìm thấy hóa đơn gốc trên cổng MISA meInvoice.");
        }
    }

    public sealed class BkavOriginalInvoiceProvider : IOriginalInvoiceProvider
    {
        private static readonly Regex ViewStateRegex = new(
            @"id=[""']__VIEWSTATE[""'][^>]*value=[""']([^""']*)[""']|value=[""']([^""']*)[""'][^>]*id=[""']__VIEWSTATE[""']",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public string ProviderKey => "bkav";
        public string DisplayName => "BKAV (eHoaDon)";

        public async Task<OriginalPdfDownloadResult> DownloadPdfAsync(FdiInvoiceEntity invoice, HttpClient http, CancellationToken ct)
        {
            string key = (invoice.TraCuuKey ?? "").Trim();
            if (string.IsNullOrWhiteSpace(key))
                return new(false, null, ProviderKey, null, "Thiếu mã InvoiceGUID để tra cứu BKAV eHoaDon.");

            string url = $"https://van.ehoadon.vn/Lookup?InvoiceGUID={Uri.EscapeDataString(key)}";
            for (int attempt = 0; attempt < 2; attempt++)
            {
                using var getRes = await http.GetAsync(url, ct);
                if (!getRes.IsSuccessStatusCode) continue;
                string html = await getRes.Content.ReadAsStringAsync(ct);
                var m = ViewStateRegex.Match(html);
                string viewState = m.Success ? WebUtility.HtmlDecode(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value) : "";
                if (string.IsNullOrWhiteSpace(viewState)) continue;

                var form = new Dictionary<string, string>
                {
                    ["__EVENTTARGET"] = "lnkDownloadPDFConversion",
                    ["__VIEWSTATEENCRYPTED"] = "",
                    ["__VIEWSTATE"] = viewState
                };

                using var postReq = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new FormUrlEncodedContent(form)
                };
                postReq.Headers.Referrer = new Uri(url);
                postReq.Headers.TryAddWithoutValidation("Origin", "https://van.ehoadon.vn");
                if (getRes.Headers.TryGetValues("Set-Cookie", out var cookies))
                {
                    string cookieHeader = string.Join("; ", cookies.Select(c => c.Split(';')[0]));
                    if (!string.IsNullOrWhiteSpace(cookieHeader))
                        postReq.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
                }

                using var postRes = await http.SendAsync(postReq, ct);
                if (!postRes.IsSuccessStatusCode) continue;
                var raw = await postRes.Content.ReadAsByteArrayAsync(ct);
                var (pdf, _) = OriginalPdfValidation.ExtractPdfBytes(raw, DisplayName);
                if (pdf != null)
                    return new(true, pdf, ProviderKey, OriginalInvoiceMetadataExtractor.BuildCanonicalPdfFileName(invoice), null);
            }

            return new(false, null, ProviderKey, null, "Không tải được PDF gốc từ cổng BKAV eHoaDon.");
        }
    }

    public sealed class Ts24OriginalInvoiceProvider : IOriginalInvoiceProvider
    {
        public string ProviderKey => "ts24";
        public string DisplayName => "TS24 (xuathoadon)";

        public async Task<OriginalPdfDownloadResult> DownloadPdfAsync(FdiInvoiceEntity invoice, HttpClient http, CancellationToken ct)
        {
            string key = (invoice.TraCuuKey ?? "").Trim();
            if (string.IsNullOrWhiteSpace(key))
                return new(false, null, ProviderKey, null, "Thiếu mã tra cứu TS24.");

            string url = $"https://tracuu.xuathoadon.vn/invoice/download/pdf/1/{Uri.EscapeDataString(key)}?status_image=true";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Accept.ParseAdd("application/pdf,*/*");
            using var res = await http.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode)
                return new(false, null, ProviderKey, null, $"Cổng TS24 trả lỗi HTTP {(int)res.StatusCode}.");

            var raw = await res.Content.ReadAsByteArrayAsync(ct);
            var (pdf, err) = OriginalPdfValidation.ExtractPdfBytes(raw, DisplayName);
            return pdf != null
                ? new(true, pdf, ProviderKey, OriginalInvoiceMetadataExtractor.BuildCanonicalPdfFileName(invoice), null)
                : new(false, null, ProviderKey, null, err);
        }
    }

    public sealed class WinTechOriginalInvoiceProvider : IOriginalInvoiceProvider
    {
        private static readonly Regex CsrfRegex = new(
            @"name=[""']phtcsrf_tkndf-tc[""'][^>]*value=[""']([^""']+)[""']|value=[""']([^""']+)[""'][^>]*name=[""']phtcsrf_tkndf-tc[""']",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex ViewHrefRegex = new(
            @"href=[""'](/bill/view[^""']*)[""']",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex PdfHrefRegex = new(
            @"href=[""'](/pdf[^""']*)[""']",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public string ProviderKey => "wintech";
        public string DisplayName => "WinTech / WinInvoice";

        public async Task<OriginalPdfDownloadResult> DownloadPdfAsync(FdiInvoiceEntity invoice, HttpClient http, CancellationToken ct)
        {
            string key = (invoice.TraCuuKey ?? "").Trim();
            string sellerMst = (invoice.Nbmst ?? "").Trim();
            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(sellerMst))
                return new(false, null, ProviderKey, null, "Thiếu mã tra cứu hoặc MST người bán WinInvoice.");

            const string baseUrl = "https://tracuu.wininvoice.vn";
            using var pageRes = await http.GetAsync($"{baseUrl}/bill", ct);
            if (!pageRes.IsSuccessStatusCode)
                return new(false, null, ProviderKey, null, "Không kết nối được cổng WinInvoice.");

            string cookieHeader = pageRes.Headers.TryGetValues("Set-Cookie", out var setCookies)
                ? string.Join("; ", setCookies.Select(c => c.Split(';')[0]))
                : "";
            string pageHtml = await pageRes.Content.ReadAsStringAsync(ct);
            var csrfMatch = CsrfRegex.Match(pageHtml);
            string csrf = csrfMatch.Success
                ? (csrfMatch.Groups[1].Success ? csrfMatch.Groups[1].Value : csrfMatch.Groups[2].Value)
                : "";
            if (string.IsNullOrWhiteSpace(csrf))
                return new(false, null, ProviderKey, null, "Không tìm thấy CSRF token trên cổng WinInvoice.");

            using var postReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/bill")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["private_code"] = key,
                    ["cmpn_key"] = sellerMst,
                    ["action"] = "submit",
                    ["phtcsrf_tkndf-tc"] = csrf,
                    ["test"] = "1"
                })
            };
            if (!string.IsNullOrWhiteSpace(cookieHeader))
                postReq.Headers.TryAddWithoutValidation("Cookie", cookieHeader);

            using var postRes = await http.SendAsync(postReq, ct);
            string postHtml = await postRes.Content.ReadAsStringAsync(ct);
            var viewMatch = ViewHrefRegex.Match(postHtml);
            if (!viewMatch.Success)
                return new(false, null, ProviderKey, null, "Không tìm thấy hóa đơn trên cổng WinInvoice.");

            string viewUrl = new Uri(new Uri(baseUrl), WebUtility.HtmlDecode(viewMatch.Groups[1].Value)).ToString();
            using var viewReq = new HttpRequestMessage(HttpMethod.Get, viewUrl);
            if (!string.IsNullOrWhiteSpace(cookieHeader))
                viewReq.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
            viewReq.Headers.Referrer = new Uri($"{baseUrl}/bill");
            using var viewRes = await http.SendAsync(viewReq, ct);
            string viewHtml = await viewRes.Content.ReadAsStringAsync(ct);
            var pdfMatch = PdfHrefRegex.Match(viewHtml);
            if (!pdfMatch.Success)
                return new(false, null, ProviderKey, null, "Không tìm thấy liên kết PDF trên WinInvoice.");

            string pdfUrl = new Uri(new Uri(baseUrl), WebUtility.HtmlDecode(pdfMatch.Groups[1].Value)).ToString();
            using var pdfReq = new HttpRequestMessage(HttpMethod.Get, pdfUrl);
            if (!string.IsNullOrWhiteSpace(cookieHeader))
                pdfReq.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
            pdfReq.Headers.Referrer = new Uri(viewUrl);
            using var pdfRes = await http.SendAsync(pdfReq, ct);
            var raw = await pdfRes.Content.ReadAsByteArrayAsync(ct);
            var (pdf, err) = OriginalPdfValidation.ExtractPdfBytes(raw, DisplayName);
            return pdf != null
                ? new(true, pdf, ProviderKey, OriginalInvoiceMetadataExtractor.BuildCanonicalPdfFileName(invoice), null)
                : new(false, null, ProviderKey, null, err);
        }
    }

    public sealed class VietInvoiceOriginalInvoiceProvider : IOriginalInvoiceProvider
    {
        private readonly WinTechOriginalInvoiceProvider _fallback = new();
        public string ProviderKey => "vietinvoice";
        public string DisplayName => "VietInvoice";

        public async Task<OriginalPdfDownloadResult> DownloadPdfAsync(FdiInvoiceEntity invoice, HttpClient http, CancellationToken ct)
        {
            string key = (invoice.TraCuuKey ?? "").Trim();
            string sellerMst = (invoice.Nbmst ?? "").Trim();
            if (string.IsNullOrWhiteSpace(key))
                return new(false, null, ProviderKey, null, "Thiếu mã tra cứu VietInvoice.");

            const string baseUrl = "https://hoadondientu.vietinvoice.vn";
            try
            {
                using var req = new HttpRequestMessage(
                    HttpMethod.Get,
                    $"{baseUrl}/api/v1/misc/find-by-lookup-code?lookupCode={Uri.EscapeDataString(key)}");
                req.Headers.TryAddWithoutValidation("x-domain", "tracuuhoadon.vietinvoice.vn");
                req.Headers.Accept.ParseAdd("application/json, text/plain, */*");

                using var res = await http.SendAsync(req, ct);
                if (res.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
                    var root = doc.RootElement;
                    if (root.TryGetProperty("result", out var rEl) &&
                        string.Equals(rEl.GetString(), "success", StringComparison.OrdinalIgnoreCase) &&
                        root.TryGetProperty("data", out var dataEl) &&
                        dataEl.ValueKind == JsonValueKind.Object)
                    {
                        string? invoicePdf = dataEl.TryGetProperty("invoicePdf", out var pEl) ? pEl.GetString() : null;
                        string? foundTax = dataEl.TryGetProperty("sellerTaxCode", out var tEl) ? tEl.GetString()?.Trim() : null;
                        bool sameSeller = string.IsNullOrWhiteSpace(sellerMst) || string.Equals(foundTax, sellerMst, StringComparison.OrdinalIgnoreCase);
                        // Phần lớn hóa đơn không có sẵn invoicePdf: cổng dựng PDF khi được hỏi, giống nút tải trên trang tra cứu.
                        if (sameSeller && string.IsNullOrWhiteSpace(invoicePdf))
                        {
                            using var exportReq = new HttpRequestMessage(
                                HttpMethod.Get,
                                $"{baseUrl}/api/v1/invoice/export-by-lookup-code?lookupCode={Uri.EscapeDataString(key)}");
                            exportReq.Headers.TryAddWithoutValidation("x-domain", "tracuuhoadon.vietinvoice.vn");
                            exportReq.Headers.Referrer = new Uri("https://tracuuhoadon.vietinvoice.vn/");
                            using var exportRes = await http.SendAsync(exportReq, ct);
                            if (!exportRes.IsSuccessStatusCode)
                                return new(false, null, ProviderKey, null, $"Cổng VietInvoice trả lỗi HTTP {(int)exportRes.StatusCode} khi tải PDF.");
                            var (exported, exportErr) = OriginalPdfValidation.ExtractPdfBytes(await exportRes.Content.ReadAsByteArrayAsync(ct), DisplayName);
                            return exported != null
                                ? new(true, exported, ProviderKey, OriginalInvoiceMetadataExtractor.BuildCanonicalPdfFileName(invoice), null)
                                : new(false, null, ProviderKey, null, exportErr);
                        }
                        if (sameSeller && !string.IsNullOrWhiteSpace(invoicePdf))
                        {
                            var pdfUri = new Uri(new Uri(baseUrl), invoicePdf);
                            if (pdfUri.Host.Equals("hoadondientu.vietinvoice.vn", StringComparison.OrdinalIgnoreCase) &&
                                pdfUri.AbsolutePath.StartsWith("/invoice-pdf/", StringComparison.OrdinalIgnoreCase))
                            {
                                using var pdfReq = new HttpRequestMessage(HttpMethod.Get, pdfUri);
                                pdfReq.Headers.TryAddWithoutValidation("x-domain", "tracuuhoadon.vietinvoice.vn");
                                pdfReq.Headers.Referrer = new Uri("https://tracuuhoadon.vietinvoice.vn/");
                                using var pdfRes = await http.SendAsync(pdfReq, ct);
                                if (pdfRes.IsSuccessStatusCode)
                                {
                                    var raw = await pdfRes.Content.ReadAsByteArrayAsync(ct);
                                    var (pdf, _) = OriginalPdfValidation.ExtractPdfBytes(raw, DisplayName);
                                    if (pdf != null)
                                        return new(true, pdf, ProviderKey, OriginalInvoiceMetadataExtractor.BuildCanonicalPdfFileName(invoice), null);
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                // Fallback sang WinTech giống logic của FDI gốc
            }

            var fallback = await _fallback.DownloadPdfAsync(invoice, http, ct);
            return fallback.Success || !OriginalInvoiceMetadataExtractor.NeedsLookupKey(invoice)
                ? fallback
                : fallback with { Error = "Chưa có mã tra cứu của hóa đơn này. Hãy đồng bộ lại hóa đơn từ cổng thuế rồi thử lại." };
        }
    }

    public sealed class SapoOriginalInvoiceProvider : IOriginalInvoiceProvider
    {
        public string ProviderKey => "sapo";
        public string DisplayName => "Sapo Invoice";

        public async Task<OriginalPdfDownloadResult> DownloadPdfAsync(FdiInvoiceEntity invoice, HttpClient http, CancellationToken ct)
        {
            string key = (invoice.TraCuuKey ?? "").Trim();
            if (string.IsNullOrWhiteSpace(key))
                return new(false, null, ProviderKey, null, "Thiếu mã tra cứu Sapo Invoice.");

            using var req = new HttpRequestMessage(HttpMethod.Post, "https://invoice.sapo.vn/api/invoices/look_up")
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(new { invoice = new { reference_code = key } }),
                    Encoding.UTF8,
                    "application/json")
            };
            req.Headers.Accept.ParseAdd("application/json");
            req.Headers.TryAddWithoutValidation("Origin", "https://www.sapo.vn");
            req.Headers.Referrer = new Uri("https://www.sapo.vn/tra-cuu-sapo-invoice.html");

            using var res = await http.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode)
                return new(false, null, ProviderKey, null, $"Cổng Sapo Invoice trả lỗi HTTP {(int)res.StatusCode}.");

            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            if (!doc.RootElement.TryGetProperty("invoice", out var invEl) ||
                !invEl.TryGetProperty("base64", out var b64El))
            {
                return new(false, null, ProviderKey, null, "Không tìm thấy dữ liệu PDF từ Sapo Invoice.");
            }

            string b64 = (b64El.GetString() ?? "").Trim();
            const string prefix = "data:application/pdf;base64,";
            if (b64.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                b64 = b64[prefix.Length..];

            var raw = Convert.FromBase64String(b64);
            var (pdf, err) = OriginalPdfValidation.ExtractPdfBytes(raw, DisplayName);
            return pdf != null
                ? new(true, pdf, ProviderKey, OriginalInvoiceMetadataExtractor.BuildCanonicalPdfFileName(invoice), null)
                : new(false, null, ProviderKey, null, err);
        }
    }

    public sealed class VetcOriginalInvoiceProvider : IOriginalInvoiceProvider
    {
        public string ProviderKey => "vetc";
        public string DisplayName => "VETC";

        public async Task<OriginalPdfDownloadResult> DownloadPdfAsync(FdiInvoiceEntity invoice, HttpClient http, CancellationToken ct)
        {
            string key = (invoice.TraCuuKey ?? "").Trim();
            if (string.IsNullOrWhiteSpace(key))
                return new(false, null, ProviderKey, null, "Thiếu mã tra cứu VETC.");

            string url = $"https://tracuuhoadon.vetc.com.vn/download/{Uri.EscapeDataString(key)}";
            using var res = await http.GetAsync(url, ct);
            if (!res.IsSuccessStatusCode)
                return new(false, null, ProviderKey, null, $"Cổng VETC trả lỗi HTTP {(int)res.StatusCode}.");

            var raw = await res.Content.ReadAsByteArrayAsync(ct);
            var (pdf, err) = OriginalPdfValidation.ExtractPdfBytes(raw, DisplayName);
            return pdf != null
                ? new(true, pdf, ProviderKey, OriginalInvoiceMetadataExtractor.BuildCanonicalPdfFileName(invoice), null)
                : new(false, null, ProviderKey, null, err);
        }
    }

    public sealed class GrabOriginalInvoiceProvider : IOriginalInvoiceProvider
    {
        public string ProviderKey => "grab";
        public string DisplayName => "Grab";

        public async Task<OriginalPdfDownloadResult> DownloadPdfAsync(FdiInvoiceEntity invoice, HttpClient http, CancellationToken ct)
        {
            string key = (invoice.TraCuuKey ?? "").Trim();
            if (string.IsNullOrWhiteSpace(key))
                return new(false, null, ProviderKey, null, "Thiếu mã Fkey hóa đơn Grab.");

            string url = $"https://vn.einvoice.grab.com/Invoice/DowloadPdf?Fkey={Uri.EscapeDataString(key)}";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Accept.ParseAdd("application/pdf,*/*");
            using var res = await http.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode)
                return new(false, null, ProviderKey, null, $"Cổng Grab trả lỗi HTTP {(int)res.StatusCode}.");

            var raw = await res.Content.ReadAsByteArrayAsync(ct);
            var (pdf, err) = OriginalPdfValidation.ExtractPdfBytes(raw, DisplayName);
            return pdf != null
                ? new(true, pdf, ProviderKey, OriginalInvoiceMetadataExtractor.BuildCanonicalPdfFileName(invoice), null)
                : new(false, null, ProviderKey, null, err);
        }
    }

    public sealed class NacencommOriginalInvoiceProvider : IOriginalInvoiceProvider
    {
        public string ProviderKey => "nacencomm";
        public string DisplayName => "CA2 E-Invoice (Nacencomm)";

        public async Task<OriginalPdfDownloadResult> DownloadPdfAsync(FdiInvoiceEntity invoice, HttpClient http, CancellationToken ct)
        {
            string key = (invoice.TraCuuKey ?? "").Trim();
            if (string.IsNullOrWhiteSpace(key))
                return new(false, null, ProviderKey, null, "Thiếu mã tra cứu Nacencomm.");

            const string baseUrl = "https://ca2einv.nacencomm.vn";
            using var lookupRes = await http.GetAsync($"{baseUrl}/api/hoa-don/ma-tra-cuu/{Uri.EscapeDataString(key)}", ct);
            if (!lookupRes.IsSuccessStatusCode)
                return new(false, null, ProviderKey, null, "Không thể kết nối cổng tra cứu Nacencomm.");

            using var doc = JsonDocument.Parse(await lookupRes.Content.ReadAsStringAsync(ct));
            bool ok = doc.RootElement.TryGetProperty("is_success", out var okEl) && okEl.ValueKind == JsonValueKind.True;
            string id = doc.RootElement.TryGetProperty("data", out var dEl) ? dEl.ToString().Trim() : "";
            if (!ok || string.IsNullOrWhiteSpace(id))
                return new(false, null, ProviderKey, null, "Không tìm thấy hóa đơn Nacencomm theo mã tra cứu.");

            using var pdfRes = await http.GetAsync($"{baseUrl}/api/hoa-don/{Uri.EscapeDataString(id)}/pdf?page_size=10", ct);
            if (!pdfRes.IsSuccessStatusCode)
                return new(false, null, ProviderKey, null, "Không tải được PDF từ cổng Nacencomm.");

            var raw = await pdfRes.Content.ReadAsByteArrayAsync(ct);
            var (pdf, err) = OriginalPdfValidation.ExtractPdfBytes(raw, DisplayName);
            return pdf != null
                ? new(true, pdf, ProviderKey, OriginalInvoiceMetadataExtractor.BuildCanonicalPdfFileName(invoice), null)
                : new(false, null, ProviderKey, null, err);
        }
    }

    public sealed class EpassOriginalInvoiceProvider : IOriginalInvoiceProvider
    {
        public string ProviderKey => "epass";
        public string DisplayName => "ePass (Giao thông số)";

        public async Task<OriginalPdfDownloadResult> DownloadPdfAsync(FdiInvoiceEntity invoice, HttpClient http, CancellationToken ct)
        {
            string seller = (invoice.Nbmst ?? "").Trim();
            string serial = (invoice.Khhdon ?? "").Trim();
            if (string.IsNullOrWhiteSpace(seller) || string.IsNullOrWhiteSpace(serial) || invoice.Shdon <= 0)
                return new(false, null, ProviderKey, null, "Thiếu thông tin MST/Ký hiệu/Số hóa đơn ePass.");

            string file = $"{seller}-{serial}{invoice.Shdon}.pdf";
            string url = $"https://giaothongso.com.vn/wp-content/uploads/pdf/{Uri.EscapeDataString(file)}";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Accept.ParseAdd("application/pdf");
            if (!string.IsNullOrWhiteSpace(invoice.TraCuuKey))
                req.Headers.Referrer = new Uri($"https://giaothongso.com.vn/tra-cuu-hoa-don-mtc/{Uri.EscapeDataString(invoice.TraCuuKey.Trim())}/");

            using var res = await http.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode)
                return new(false, null, ProviderKey, null, $"Cổng ePass trả lỗi HTTP {(int)res.StatusCode}.");

            var raw = await res.Content.ReadAsByteArrayAsync(ct);
            var (pdf, err) = OriginalPdfValidation.ExtractPdfBytes(raw, DisplayName);
            return pdf != null
                ? new(true, pdf, ProviderKey, OriginalInvoiceMetadataExtractor.BuildCanonicalPdfFileName(invoice), null)
                : new(false, null, ProviderKey, null, err);
        }
    }
}
