using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using FdiEInvoice.Core.Models;
using Microsoft.Extensions.Caching.Memory;

namespace FdiEInvoice.Core.Services.OriginalInvoice;

public sealed record OriginalChallenge(string SessionId, string Image);
public sealed record OriginalSubmission(string SessionId, string Answer, string? LookupKey);
public sealed record OriginalScope(Guid OrgId, string Actor, string TaxCode, string InvoiceId);

/// <summary>Một ảnh, một lần gửi. Cookie của nhà cung cấp không rời máy chủ.</summary>
public sealed class OriginalInvoiceChallengeService(IHttpClientFactory clients) : IDisposable
{
    private const int MaxPdf = 25_000_000;
    private readonly MemoryCache _sessions = new(new MemoryCacheOptions { SizeLimit = 512 });
    private readonly object _gate = new();
    private sealed record Session(string Id, OriginalInvoicePortal Portal, CookieContainer Cookies,
        string? Token, string? Key, string FileName);

    public void Dispose() => _sessions.Dispose();

    private static (OriginalInvoicePortal Portal, string? Key) Resolve(FdiInvoiceEntity invoice)
    {
        var lookup = OriginalInvoiceMetadataExtractor.Lookup(invoice);
        return (lookup.Portal ?? throw new InvalidOperationException("Hãy xác minh trực tiếp trên trang của hãng."), lookup.Key);
    }

    public Task<OriginalChallenge> StartAsync(OriginalScope scope, FdiInvoiceEntity invoice, CancellationToken ct)
        => WithPortal(async (http, token) =>
        {
            var (portal, key) = Resolve(invoice);
            var cookies = new CookieContainer();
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
            string id = Guid.NewGuid().ToString("N");
            var session = new Session(id, portal, cookies, formToken, key,
                OriginalInvoiceMetadataExtractor.BuildCanonicalPdfFileName(invoice));
            lock (_gate)
                _sessions.Set(scope, session, new MemoryCacheEntryOptions()
                    .SetSize(1).SetAbsoluteExpiration(TimeSpan.FromMinutes(3)));
            return new OriginalChallenge(id, $"data:{mime};base64,{Convert.ToBase64String(image)}");
        }, ct);

    public Task<OriginalPdfDownloadResult> DownloadAsync(OriginalScope scope, FdiInvoiceEntity invoice,
        OriginalSubmission request, CancellationToken ct) => WithPortal(async (http, token) =>
    {
        var (portal, knownKey) = Resolve(invoice);
        var key = knownKey ?? request.LookupKey?.Trim();
        if (string.IsNullOrWhiteSpace(key) || key.Length > 256 || key.Any(char.IsControl))
            throw new ArgumentException("Nhập mã tra cứu do bên bán cung cấp.");
        var answer = request.Answer?.Trim();
        if (string.IsNullOrEmpty(answer) || answer.Length > 16 || !answer.All(char.IsAsciiLetterOrDigit))
            throw new ArgumentException("Nhập mã xác nhận trong ảnh.");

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

        using var form = portal.Submission(key, answer, session.Token);
        var data = await SendAsync(http, portal, session.Cookies, portal.Action, form, MaxPdf, token);
        if (!OriginalPdfValidation.IsPdf(data) && !OriginalPdfValidation.IsZip(data))
        {
            if (data.Length > 8_000_000) throw OriginalInvoicePortal.Changed();
            var path = portal.DownloadPath(Encoding.UTF8.GetString(data), key);
            data = await SendAsync(http, portal, session.Cookies, path, null, MaxPdf, token);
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
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or CookieException or RegexMatchTimeoutException)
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
