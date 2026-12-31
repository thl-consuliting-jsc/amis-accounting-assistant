using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FdiEInvoice.Core.Models;
using Microsoft.Extensions.Caching.Memory;

namespace FdiEInvoice.Core.Services.OriginalInvoice;

public sealed record OriginalChallenge(
    string SessionId,
    string Image,
    string Kind = "IMAGE",
    string? PuzzleImage = null,
    double? OffsetY = null);

public sealed record OriginalSubmission(
    string SessionId,
    string? Answer,
    string? LookupKey,
    double? OffsetX = null);

public sealed record OriginalScope(Guid OrgId, string Actor, string TaxCode, string InvoiceId);

/// <summary>Một ảnh/mảnh ghép, một lần gửi. Cookie &amp; token của nhà cung cấp không rời máy chủ.</summary>
public sealed class OriginalInvoiceChallengeService(IHttpClientFactory clients) : IDisposable
{
    private const int MaxPdf = 25_000_000;
    private readonly MemoryCache _sessions = new(new MemoryCacheOptions { SizeLimit = 512 });
    private readonly object _gate = new();
    private sealed record Session(string Id, OriginalInvoicePortal Portal, CookieContainer Cookies,
        string? Token, string? Key, string FileName);

    public void Dispose() => _sessions.Dispose();

    private static (OriginalInvoicePortal Portal, string? Key) Resolve(FdiInvoiceEntity invoice, string? configuredLookupUrl = null)
    {
        var lookup = OriginalInvoiceMetadataExtractor.Lookup(invoice, configuredLookupUrl);
        return (lookup.Portal ?? throw new InvalidOperationException("Hãy xác minh trực tiếp trên trang của hãng."), lookup.Key);
    }

    public Task<OriginalChallenge> StartAsync(OriginalScope scope, FdiInvoiceEntity invoice, CancellationToken ct,
        string? configuredLookupUrl = null)
        => WithPortal(async (http, token) =>
        {
            var (portal, key) = Resolve(invoice, configuredLookupUrl);
            var cookies = new CookieContainer();
            string id = Guid.NewGuid().ToString("N");
            string fileName = OriginalInvoiceMetadataExtractor.BuildCanonicalPdfFileName(invoice);

            if (portal.Provider == "visnam")
            {
                using var body = new StringContent("{}", Encoding.UTF8, "application/json");
                var raw = await SendAsync(http, portal, cookies, portal.Image, body, 1_000_000, token);
                using var doc = JsonDocument.Parse(raw);
                if (!doc.RootElement.TryGetProperty("result", out var resEl) || resEl.ValueKind != JsonValueKind.Object)
                    throw new InvalidOperationException("Visnam chưa trả ảnh xác nhận. Hãy đổi mã hoặc mở trang tra cứu.");
                string captchaKey = resEl.TryGetProperty("key", out var kEl) ? (kEl.GetString() ?? "").Trim() : "";
                string img = resEl.TryGetProperty("image", out var iEl) ? (iEl.GetString() ?? "").Trim() : "";
                if (string.IsNullOrWhiteSpace(captchaKey) || string.IsNullOrWhiteSpace(img))
                    throw new InvalidOperationException("Visnam chưa trả ảnh xác nhận hợp lệ.");
                string dataUri = img.StartsWith("data:image", StringComparison.OrdinalIgnoreCase)
                    ? img : $"data:image/png;base64,{img}";
                SaveSession(scope, new Session(id, portal, cookies, captchaKey, key, fileName));
                return new OriginalChallenge(id, dataUri, "IMAGE");
            }

            if (portal.Provider == "viettel")
            {
                var raw = await SendAsync(http, portal, cookies, portal.Image, null, 2_000_000, token);
                using var doc = JsonDocument.Parse(raw);
                var root = doc.RootElement;
                JsonElement obj = root.TryGetProperty("result", out var rEl) && rEl.ValueKind == JsonValueKind.Object ? rEl : root;
                string vtToken = ReadAnyString(obj, "token") ?? ReadAnyString(root, "token") ?? "";
                string bg = ReadAnyString(obj, "backgroundUrl", "backgroundImage", "originalImageBase64", "captchaImage", "image") ?? "";
                string puzzle = ReadAnyString(obj, "puzzleUrl", "jigsawImageBase64") ?? "";
                double offsetY = ReadDouble(obj, "offsetY") ?? ReadDouble(root, "offsetY") ?? 0;
                if (string.IsNullOrWhiteSpace(vtToken) || string.IsNullOrWhiteSpace(bg))
                    throw new InvalidOperationException("Viettel chưa trả mảnh ghép xác nhận. Hãy thử lại hoặc mở trang Viettel.");
                string bgUri = EnsureDataImage(bg);
                string? puzzleUri = string.IsNullOrWhiteSpace(puzzle) ? null : EnsureDataImage(puzzle);
                SaveSession(scope, new Session(id, portal, cookies, vtToken, key, fileName));
                return new OriginalChallenge(id, bgUri, "SLIDER", puzzleUri, offsetY);
            }

            var page = await SendAsync(http, portal, cookies, portal.Page, null, 2_000_000, token);
            var formToken = portal.FormToken(Encoding.UTF8.GetString(page));
            var image = await SendAsync(http, portal, cookies, portal.Image, null, 512_000, token);
            string mime = image switch
            {
                [0x89, 0x50, 0x4e, 0x47, ..] => "image/png",
                [0xff, 0xd8, 0xff, ..] => "image/jpeg",
                [0x47, 0x49, 0x46, 0x38, ..] => "image/gif",
                _ => throw new InvalidOperationException("Hãng chưa trả ảnh xác nhận. Hãy đổi mã hoặc mở trang tra cứu.")
            };
            SaveSession(scope, new Session(id, portal, cookies, formToken, key, fileName));
            return new OriginalChallenge(id, $"data:{mime};base64,{Convert.ToBase64String(image)}", "IMAGE");
        }, ct);

    public Task<OriginalPdfDownloadResult> DownloadAsync(OriginalScope scope, FdiInvoiceEntity invoice,
        OriginalSubmission request, CancellationToken ct, string? configuredLookupUrl = null) => WithPortal(async (http, token) =>
    {
        var (portal, knownKey) = Resolve(invoice, configuredLookupUrl);
        var key = knownKey ?? request.LookupKey?.Trim();
        if (string.IsNullOrWhiteSpace(key) || key.Length > 256 || key.Any(char.IsControl))
            throw new ArgumentException("Nhập mã tra cứu do bên bán cung cấp.");

        bool isSlider = portal.ChallengeKind == "SLIDER";
        string answer = (request.Answer ?? "").Trim();
        if (isSlider)
        {
            if (!request.OffsetX.HasValue || double.IsNaN(request.OffsetX.Value) || request.OffsetX.Value < 0 || request.OffsetX.Value > 1000)
                throw new ArgumentException("Hãy kéo thanh trượt để khớp mảnh ghép.");
        }
        else if (string.IsNullOrEmpty(answer) || answer.Length > 16 || !answer.All(char.IsAsciiLetterOrDigit))
        {
            throw new ArgumentException("Nhập mã xác nhận trong ảnh.");
        }

        Session session;
        lock (_gate)
        {
            if (!_sessions.TryGetValue<Session>(scope, out var active) || active == null ||
                active.Id != request.SessionId || active.Portal != portal || active.Key != knownKey ||
                active.FileName != OriginalInvoiceMetadataExtractor.BuildCanonicalPdfFileName(invoice))
                throw new InvalidOperationException("Ảnh đã hết hạn hoặc đã được sử dụng. Nhập mã trong ảnh mới.");
            session = active;
            _sessions.Remove(scope);
        }

        byte[] data;
        if (portal.Provider == "visnam")
        {
            var payload = JsonSerializer.Serialize(new { captcha = answer, key = session.Token ?? "", maSoBiMat = key });
            using var body = new StringContent(payload, Encoding.UTF8, "application/json");
            var raw = await SendAsync(http, portal, session.Cookies, portal.Action, body, MaxPdf, token);
            using var doc = JsonDocument.Parse(raw);
            if (!doc.RootElement.TryGetProperty("result", out var resEl) || resEl.ValueKind != JsonValueKind.Object)
                throw OriginalInvoicePortal.Changed();
            string msg = resEl.TryGetProperty("message", out var mEl) ? (mEl.GetString() ?? "") : "";
            if (msg.Contains("Mã xác thực", StringComparison.OrdinalIgnoreCase) || msg.Contains("captcha", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Mã xác nhận không đúng hoặc đã hết hạn. Nhập mã trong ảnh mới.");
            if (!resEl.TryGetProperty("filePdf", out var fEl) || fEl.ValueKind != JsonValueKind.Object ||
                !fEl.TryGetProperty("fileData", out var dEl) || dEl.ValueKind != JsonValueKind.String)
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(msg) ? "Không tìm thấy hóa đơn Visnam theo mã bí mật." : msg);
            data = Convert.FromBase64String(dEl.GetString()!);
        }
        else if (portal.Provider == "viettel")
        {
            var verifyPayload = JsonSerializer.Serialize(new { token = session.Token ?? "", offsetX = Math.Round(request.OffsetX!.Value) });
            using var verifyBody = new StringContent(verifyPayload, Encoding.UTF8, "application/json");
            var verifyRaw = await SendAsync(http, portal, session.Cookies, portal.Action, verifyBody, 1_000_000, token);
            using var vDoc = JsonDocument.Parse(verifyRaw);
            bool ok = vDoc.RootElement.TryGetProperty("success", out var sEl) && sEl.ValueKind == JsonValueKind.True;
            if (!ok)
            {
                string msg = vDoc.RootElement.TryGetProperty("message", out var mEl) ? (mEl.GetString() ?? "") : "";
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(msg)
                    ? "Mảnh ghép chưa khớp. Hãy kéo lại trên ảnh mới."
                    : msg);
            }
            string verifiedToken = ReadAnyString(vDoc.RootElement, "token")
                ?? (vDoc.RootElement.TryGetProperty("result", out var vr) ? ReadAnyString(vr, "token") : null)
                ?? session.Token
                ?? "";
            string seller = (invoice.Nbmst ?? "").Trim();
            var dlPayload = JsonSerializer.Serialize(new
            {
                supplierTaxCode = seller,
                reservationCode = key,
                recaptcha = verifiedToken
            });
            using var dlBody = new StringContent(dlPayload, Encoding.UTF8, "application/json");
            data = await SendAsync(
                http, portal, session.Cookies,
                $"/api/services/einvoicequery/sync/utility/downloadPDF?taxCode={Uri.EscapeDataString(seller)}",
                dlBody, MaxPdf, token);
        }
        else
        {
            using var form = portal.Submission(key, answer, session.Token, invoice.Nbmst);
            data = await SendAsync(http, portal, session.Cookies, portal.Action, form, MaxPdf, token);
            if (!OriginalPdfValidation.IsPdf(data) && !OriginalPdfValidation.IsZip(data))
            {
                if (data.Length > 8_000_000) throw OriginalInvoicePortal.Changed();
                string html = Encoding.UTF8.GetString(data);
                if (portal.TryExtractEasyInvoiceAvailableHtmlPayload(html) is { } easyPayload)
                {
                    using var easyForm = new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["token"] = easyPayload.Token,
                        ["html"] = easyPayload.HtmlBase64
                    });
                    var metaRaw = await SendAsync(http, portal, session.Cookies,
                        "/Invoice/DownloadPdfAndFileAttachFromAvailableHtml", easyForm, 1_000_000, token);
                    using var metaDoc = JsonDocument.Parse(metaRaw);
                    string? fileGuid = ReadAnyString(metaDoc.RootElement, "fileGuid");
                    string? fileName = ReadAnyString(metaDoc.RootElement, "fileName");
                    if (string.IsNullOrWhiteSpace(fileGuid) || string.IsNullOrWhiteSpace(fileName))
                        throw OriginalInvoicePortal.Changed();
                    string dlPath = $"/Invoice/Download?fileGuid={Uri.EscapeDataString(fileGuid)}&fileName={Uri.EscapeDataString(fileName)}";
                    data = await SendAsync(http, portal, session.Cookies, dlPath, null, MaxPdf, token);
                }
                else
                {
                    var path = portal.DownloadPath(html, key);
                    data = await SendAsync(http, portal, session.Cookies, path, null, MaxPdf, token);
                }
            }
        }

        if (OriginalPdfValidation.IsZip(data))
        {
            using var archive = new ZipArchive(new MemoryStream(data, writable: false), ZipArchiveMode.Read);
            var pdfs = archive.Entries.Where(e => e.Name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
            if (pdfs.Count != 1 || pdfs[0].Length > MaxPdf) throw OriginalInvoicePortal.Changed();
            using var entry = pdfs[0].Open();
            using var content = new StreamContent(entry);
            await content.LoadIntoBufferAsync(MaxPdf, token);
            data = await content.ReadAsByteArrayAsync(token);
        }
        if (!OriginalPdfValidation.IsPdf(data) || data.AsSpan(Math.Max(0, data.Length - 1024)).IndexOf("%%EOF"u8) < 0)
            throw OriginalInvoicePortal.Changed();
        return new OriginalPdfDownloadResult(true, data, portal.Provider, session.FileName, null);
    }, ct);

    private void SaveSession(OriginalScope scope, Session session)
    {
        lock (_gate)
            _sessions.Set(scope, session, new MemoryCacheEntryOptions()
                .SetSize(1).SetAbsoluteExpiration(TimeSpan.FromMinutes(3)));
    }

    private static string EnsureDataImage(string raw) =>
        raw.StartsWith("data:image", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? raw : $"data:image/png;base64,{raw}";

    private static string? ReadAnyString(JsonElement el, params string[] names)
    {
        if (el.ValueKind != JsonValueKind.Object) return null;
        foreach (var n in names)
        {
            if (el.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String)
            {
                var s = v.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(s)) return s;
            }
        }
        return null;
    }

    private static double? ReadDouble(JsonElement el, string name)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(name, out var v)) return null;
        return v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : null;
    }

    private async Task<T> WithPortal<T>(Func<HttpClient, CancellationToken, Task<T>> work, CancellationToken ct)
    {
        using var http = clients.CreateClient("OriginalInvoiceChallenge");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try { return await work(http, timeout.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException("Cổng hóa đơn phản hồi quá lâu. Vui lòng thử lại.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or CookieException or RegexMatchTimeoutException or JsonException or FormatException)
        {
            throw new InvalidOperationException("Không đọc được phản hồi của hãng. Thử lại hoặc mở trang tra cứu.");
        }
    }

    private static async Task<byte[]> SendAsync(HttpClient http, OriginalInvoicePortal portal, CookieContainer cookies,
        string path, HttpContent? content, int limit, CancellationToken ct)
    {
        var url = new Uri(portal.Origin, path);
        for (int i = 0; i < 5; i++)
        {
            if (url.GetLeftPart(UriPartial.Authority) != portal.Origin.GetLeftPart(UriPartial.Authority))
                throw OriginalInvoicePortal.Changed();
            using var request = new HttpRequestMessage(content == null ? HttpMethod.Get : HttpMethod.Post, url) { Content = content };
            request.Headers.Referrer = new Uri(portal.Origin, portal.Page);
            var cookie = cookies.GetCookieHeader(url);
            if (cookie.Length > 0) request.Headers.Add("Cookie", cookie);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.Headers.TryGetValues("Set-Cookie", out var values))
                foreach (var value in values) cookies.SetCookies(url, value);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } next)
            {
                if (content != null && (int)response.StatusCode is 307 or 308) throw OriginalInvoicePortal.Changed();
                url = new Uri(url, next);
                content = null;
                continue;
            }
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(limit, ct);
            return await response.Content.ReadAsByteArrayAsync(ct);
        }
        throw OriginalInvoicePortal.Changed();
    }
}
