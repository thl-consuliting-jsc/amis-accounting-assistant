using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services
{
    public sealed class TaxPortalSession : IDisposable
    {
        public string SessionId { get; }
        public string Portal { get; }
        public string CompanyTaxCode { get; set; } = "";
        public string Username { get; set; } = "";
        public string AccountType { get; set; } = "DN"; // DN | CN
        public bool IsAuthenticated { get; set; }
        public string CsrfToken { get; set; } = "";
        public string DseSessionId { get; set; } = "";
        public string DseProcessorId { get; set; } = "";
        public DateTime CreatedUtc { get; } = DateTime.UtcNow;
        public DateTime LastAccessedUtc { get; set; } = DateTime.UtcNow;

        public CookieContainer Cookies { get; }
        public HttpClient Http { get; }
        public SemaphoreSlim Gate { get; } = new(1, 1);

        private readonly bool _ownsHttp;

        public TaxPortalSession(string sessionId, string portal, HttpMessageHandler? customHandler = null)
        {
            SessionId = sessionId;
            Portal = portal;
            Cookies = new CookieContainer();

            if (customHandler != null)
            {
                Http = new HttpClient(customHandler, disposeHandler: false);
                _ownsHttp = false;
            }
            else
            {
                var handler = new HttpClientHandler
                {
                    UseCookies = true,
                    CookieContainer = Cookies,
                    AllowAutoRedirect = false,
                    AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
                    ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
                };
                Http = new HttpClient(handler, disposeHandler: true);
                _ownsHttp = true;
            }

            Http.Timeout = TimeSpan.FromSeconds(120);
        }

        public void Touch() => LastAccessedUtc = DateTime.UtcNow;

        public void RefreshJSessionDseId(Uri uri)
        {
            var jsession = Cookies.GetCookies(uri)
                .Cast<Cookie>()
                .FirstOrDefault(c => c.Name.Equals("JSESSIONID", StringComparison.OrdinalIgnoreCase));
            if (jsession == null || string.IsNullOrWhiteSpace(jsession.Value)) return;

            string raw = jsession.Value;
            if (raw.StartsWith("0000", StringComparison.Ordinal))
                raw = raw[4..];
            int colon = raw.IndexOf(':');
            DseSessionId = colon >= 0 ? raw[..colon] : raw;
        }

        public void SeedCookies(Uri uri, string cookieHeader)
        {
            if (string.IsNullOrWhiteSpace(cookieHeader)) return;
            foreach (var part in cookieHeader.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                string name = part[..eq].Trim();
                string value = part[(eq + 1)..].Trim();
                try { Cookies.Add(uri, new Cookie(name, value)); }
                catch { /* ignore malformed cookie attributes */ }
            }
            RefreshJSessionDseId(uri);
        }

        public void Dispose()
        {
            if (_ownsHttp) Http.Dispose();
            Gate.Dispose();
        }
    }

    public sealed class TaxPortalSessionStore : IDisposable
    {
        private readonly ConcurrentDictionary<string, TaxPortalSession> _sessions = new(StringComparer.OrdinalIgnoreCase);
        private static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(60);

        public TaxPortalSession Create(string portal, HttpMessageHandler? customHandler = null)
        {
            CleanupExpired();
            string id = Guid.NewGuid().ToString("N");
            var session = new TaxPortalSession(id, portal, customHandler);
            _sessions[id] = session;
            return session;
        }

        public TaxPortalSession? Get(string? sessionId)
        {
            if (string.IsNullOrWhiteSpace(sessionId)) return null;
            CleanupExpired();
            if (_sessions.TryGetValue(sessionId.Trim(), out var session))
            {
                session.Touch();
                return session;
            }
            return null;
        }

        public TaxPortalSession? FindLatestAuthenticated(string taxCode, string portal)
        {
            CleanupExpired();
            var match = _sessions.Values
                .Where(s => s.IsAuthenticated
                    && s.Portal.Equals(portal, StringComparison.OrdinalIgnoreCase)
                    && s.CompanyTaxCode.Equals(taxCode.Trim(), StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(s => s.LastAccessedUtc)
                .FirstOrDefault();
            match?.Touch();
            return match;
        }

        public void Remove(string sessionId)
        {
            if (_sessions.TryRemove(sessionId, out var session))
                session.Dispose();
        }

        private void CleanupExpired()
        {
            var cutoff = DateTime.UtcNow - DefaultTtl;
            foreach (var kv in _sessions.ToArray())
            {
                if (kv.Value.LastAccessedUtc < cutoff && _sessions.TryRemove(kv.Key, out var expired))
                    expired.Dispose();
            }
        }

        public void Dispose()
        {
            foreach (var kv in _sessions.ToArray())
            {
                if (_sessions.TryRemove(kv.Key, out var s)) s.Dispose();
            }
        }
    }
}
