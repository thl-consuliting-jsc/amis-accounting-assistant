using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FdiEInvoiceStandalone.Models;

namespace FdiEInvoiceStandalone.Services
{
    public class GdtPortalService
    {
        private const string GdtBaseUrl = "https://hoadondientu.gdt.gov.vn/api";
        private readonly IHttpClientFactory _httpFactory;
        private readonly XmlAndRenderService _xmlService;

        public GdtPortalService(IHttpClientFactory httpFactory, XmlAndRenderService xmlService)
        {
            _httpFactory = httpFactory;
            _xmlService = xmlService;
        }

        private HttpClient CreateGdtClient(string? token = null)
        {
            var client = _httpFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(30);
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "vi-VN,vi;q=0.9,en-US;q=0.8,en;q=0.7");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Origin", "https://hoadondientu.gdt.gov.vn");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Referer", "https://hoadondientu.gdt.gov.vn/");
            client.DefaultRequestHeaders.TryAddWithoutValidation("End-Point", "/");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Action", "");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Request-Id", Guid.NewGuid().ToString());
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36");
            if (!string.IsNullOrWhiteSpace(token))
            {
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
            }
            return client;
        }

        public async Task<GdtCaptchaResponse> GetCaptchaAsync()
        {
            try
            {
                var client = CreateGdtClient();
                var res = await client.GetAsync($"{GdtBaseUrl}/captcha");
                string body = await res.Content.ReadAsStringAsync();

                if (!res.IsSuccessStatusCode)
                    return new GdtCaptchaResponse { Success = false, Message = $"Cổng TCT trả HTTP {(int)res.StatusCode}: {body}" };

                using var doc = JsonDocument.Parse(body);
                return new GdtCaptchaResponse
                {
                    Success = true,
                    Key = GetStr(doc.RootElement, "key"),
                    SvgContent = GetStr(doc.RootElement, "content")
                };
            }
            catch (Exception ex)
            {
                return new GdtCaptchaResponse { Success = false, Message = $"Lỗi kết nối cổng TCT: {ex.Message}" };
            }
        }

        public async Task<(bool Success, string? Token, string Message)> AuthenticateAsync(GdtLoginPayload req)
        {
            try
            {
                var client = CreateGdtClient();
                var payload = JsonSerializer.Serialize(new
                {
                    username = req.Username.Trim(),
                    password = req.Password,
                    cvalue = req.CaptchaValue.Trim(),
                    ckey = req.CaptchaKey.Trim()
                });

                using var content = new StringContent(payload, Encoding.UTF8, "application/json");
                var res = await client.PostAsync($"{GdtBaseUrl}/security-taxpayer/authenticate", content);
                string body = await res.Content.ReadAsStringAsync();

                if (!res.IsSuccessStatusCode)
                {
                    string hint = res.StatusCode == HttpStatusCode.Forbidden
                        ? " | Cổng TCT chặn WAF với request HTTP trực tiếp — vui lòng dùng nút 'Mở web TCT & Lấy Token' bên dưới để đăng nhập bằng trình duyệt thật và dán Token vào."
                        : "";
                    return (false, null, $"Đăng nhập thất bại (HTTP {(int)res.StatusCode}): {body}{hint}");
                }

                using var doc = JsonDocument.Parse(body);
                string token = GetStr(doc.RootElement, "token");
                if (!string.IsNullOrWhiteSpace(token))
                    return (true, token, "Đăng nhập cổng Hóa đơn điện tử thành công!");

                return (false, null, "Phản hồi không chứa Token.");
            }
            catch (Exception ex)
            {
                return (false, null, $"Lỗi đăng nhập: {ex.Message}");
            }
        }

        public async Task<(List<FdiInvoice> Invoices, List<string> Warnings)> FetchInvoicesAsync(
            string token,
            string companyTaxCode,
            DateTime dateFrom,
            DateTime dateTo,
            string invoiceType,
            bool includeLineDetails,
            bool downloadXml,
            string storageDir)
        {
            var client = CreateGdtClient(token);
            var list = new List<FdiInvoice>();
            var warnings = new List<string>();

            var queries = new List<(string ListEp, string DetailEp, string XmlEp, string LocalType)>();
            bool wantSold = invoiceType is "ALL" or "SOLD" or "OUT";
            bool wantPurchase = invoiceType is "ALL" or "PURCHASE" or "IN";

            if (wantSold)
            {
                queries.Add(("query/invoices/sold", "query/invoices/detail", "query/invoices/export-xml", "SOLD"));
                queries.Add(("sco-query/invoices/sold", "sco-query/invoices/detail", "sco-query/invoices/export-xml", "SOLD"));
            }
            if (wantPurchase)
            {
                queries.Add(("query/invoices/purchase", "query/invoices/detail", "query/invoices/export-xml", "PURCHASE"));
                queries.Add(("sco-query/invoices/purchase", "sco-query/invoices/detail", "sco-query/invoices/export-xml", "PURCHASE"));
            }

            // TCT giới hạn mỗi truy vấn tối đa 30 ngày
            var cursor = dateFrom.Date;
            while (cursor <= dateTo.Date)
            {
                var chunkEnd = cursor.AddDays(29);
                if (chunkEnd > dateTo.Date) chunkEnd = dateTo.Date;

                string searchParam = Uri.EscapeDataString($"tdlap=ge={cursor:dd/MM/yyyy}T00:00:00;tdlap=le={chunkEnd:dd/MM/yyyy}T23:59:59");

                foreach (var q in queries)
                {
                    string? stateToken = null;
                    do
                    {
                        string url = $"{GdtBaseUrl}/{q.ListEp}?sort=tdlap:desc,khmshdon:asc,shdon:desc&size=50&search={searchParam}";
                        if (!string.IsNullOrEmpty(stateToken))
                            url += $"&state={Uri.EscapeDataString(stateToken)}";

                        var res = await client.GetAsync(url);
                        if (!res.IsSuccessStatusCode)
                        {
                            if (res.StatusCode == HttpStatusCode.Unauthorized)
                                throw new UnauthorizedAccessException("Token cổng TCT đã hết hạn hoặc không hợp lệ (HTTP 401). Vui lòng lấy lại Token.");
                            warnings.Add($"{q.ListEp} ({cursor:dd/MM}-{chunkEnd:dd/MM}): HTTP {(int)res.StatusCode}");
                            break;
                        }

                        string body = await res.Content.ReadAsStringAsync();
                        using var doc = JsonDocument.Parse(body);

                        stateToken = doc.RootElement.TryGetProperty("state", out var stEl) && stEl.ValueKind == JsonValueKind.String
                            ? stEl.GetString()
                            : null;

                        if (!doc.RootElement.TryGetProperty("datas", out var datas) || datas.ValueKind != JsonValueKind.Array)
                            break;

                        foreach (var row in datas.EnumerateArray())
                        {
                            var inv = MapRowToInvoice(row, companyTaxCode, q.LocalType);
                            if (inv == null) continue;

                            if (downloadXml && !string.IsNullOrWhiteSpace(storageDir))
                            {
                                await TryDownloadXmlAsync(client, q.XmlEp, inv, storageDir);
                            }

                            if (includeLineDetails && inv.Lines.Count == 0)
                            {
                                await TryFetchDetailLinesAsync(client, q.DetailEp, inv);
                            }

                            list.Add(inv);
                        }
                    } while (!string.IsNullOrEmpty(stateToken));
                }

                cursor = chunkEnd.AddDays(1);
            }

            return (list, warnings);
        }

        private static FdiInvoice? MapRowToInvoice(JsonElement row, string companyTaxCode, string localType)
        {
            string shdon = LocalStoreService.NormalizeInvoiceNumber(GetStr(row, "shdon"));
            if (string.IsNullOrWhiteSpace(shdon)) return null;

            string khmshdon = GetStr(row, "khmshdon");
            if (string.IsNullOrWhiteSpace(khmshdon)) khmshdon = "1";
            string khhdon = GetStr(row, "khhdon");
            string nbmst = GetStr(row, "nbmst");
            if (string.IsNullOrWhiteSpace(nbmst) && localType == "SOLD")
                nbmst = companyTaxCode.Trim();

            DateTime tdlap = DateTime.TryParse(GetStr(row, "tdlap"), out var d) ? d : DateTime.Today;
            DateTime? nky = DateTime.TryParse(GetStr(row, "nky"), out var sd) ? sd : null;

            int tthai = GetInt(row, "tthai", 1);
            int ttxly = GetInt(row, "ttxly", 5);
            decimal tgia = GetDec(row, "tgia");
            if (tgia <= 0) tgia = 1m;
            string dvtte = GetStr(row, "dvtte");
            if (string.IsNullOrWhiteSpace(dvtte)) dvtte = "VND";

            string nmten = GetStr(row, "nmten");
            string nmtnmua = GetStr(row, "nmtnmua");
            if (string.IsNullOrWhiteSpace(nmten)) nmten = nmtnmua;

            return new FdiInvoice
            {
                CompanyTaxCode = companyTaxCode.Trim(),
                InvoiceType = localType,
                GdtId = GetStr(row, "id"),
                Khmshdon = khmshdon,
                Khhdon = khhdon,
                Shdon = shdon,
                Tdlap = tdlap,
                Nky = nky,
                Mhdon = GetStr(row, "mhdon"),
                Cqt = GetStr(row, "cqt"),
                Thttoan = GetStr(row, "thtttoan"),
                Dvtte = dvtte,
                Tgia = tgia,
                Nbmst = nbmst,
                Nbten = GetStr(row, "nbten"),
                Nbdchi = GetStr(row, "nbdchi"),
                Nbstkhoan = GetStr(row, "nbstkhoan"),
                Nbtnhang = GetStr(row, "nbtnhang"),
                Nbsdthoai = GetStr(row, "nbsdthoai"),
                Nbwebsite = GetStr(row, "nbwebsite"),
                Nmmst = GetStr(row, "nmmst"),
                Nmcmnd = GetStr(row, "nmcmnd"),
                Nmten = nmten,
                Nmtnmua = nmtnmua,
                Nmdchi = GetStr(row, "nmdchi"),
                Nmstkhoan = GetStr(row, "nmstkhoan"),
                Tgtcthue = GetDec(row, "tgtcthue"),
                Tgtthue = GetDec(row, "tgtthue"),
                Ttcktmai = GetDec(row, "ttcktmai"),
                Tgtphi = GetDec(row, "tgtphi"),
                Tgtttbso = GetDec(row, "tgtttbso"),
                Tgtttbchu = GetStr(row, "tgtttbchu"),
                Tthai = tthai,
                Ttxly = ttxly,
                Tchat = GetNullableInt(row, "tchat"),
                Ladhddt = GetNullableInt(row, "ladhddt"),
                Khmshdgoc = GetStr(row, "khmshdgoc"),
                Khhdgoc = GetStr(row, "khhdgoc"),
                Shdgoc = GetStr(row, "shdgoc"),
                IsNotForDeclaration = tthai == 4 || tthai == 6,
                Source = "GDT_PORTAL"
            };
        }

        private static async Task TryFetchDetailLinesAsync(HttpClient client, string detailEp, FdiInvoice inv)
        {
            try
            {
                // QUAN TRỌNG: Luôn truyền Nbmst (MST NGƯỜI BÁN) cho cả HĐ Bán ra lẫn Mua vào!
                string query = $"nbmst={Uri.EscapeDataString(inv.Nbmst)}&khhdon={Uri.EscapeDataString(inv.Khhdon)}&shdon={Uri.EscapeDataString(inv.Shdon)}&khmshdon={Uri.EscapeDataString(inv.Khmshdon)}";
                var res = await client.GetAsync($"{GdtBaseUrl}/{detailEp}?{query}");
                if (!res.IsSuccessStatusCode && detailEp.StartsWith("sco-query"))
                {
                    res = await client.GetAsync($"{GdtBaseUrl}/query/invoices/detail?{query}");
                }
                if (!res.IsSuccessStatusCode) return;

                string body = await res.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("hdhhdvu", out var lines) || lines.ValueKind != JsonValueKind.Array)
                    return;

                int idx = 1;
                foreach (var l in lines.EnumerateArray())
                {
                    int stt = GetInt(l, "stt", idx);
                    int tchat = GetInt(l, "tchat", 1);
                    string ltsuat = GetStr(l, "ltsuat");
                    var (label, rate) = XmlAndRenderService.NormalizeTaxRate(ltsuat);
                    decimal thtien = GetDec(l, "thtien");
                    decimal tthue = GetDec(l, "tthue");
                    if (tthue == 0 && rate > 0 && tchat != 4)
                        tthue = Math.Round(thtien * rate / 100m, 0, MidpointRounding.AwayFromZero);

                    inv.Lines.Add(new FdiInvoiceLine
                    {
                        Stt = stt,
                        Tchat = tchat,
                        Mhhdvu = GetStr(l, "mhhdvu"),
                        Ten = GetStr(l, "ten"),
                        Dvtinh = GetStr(l, "dvtinh"),
                        Sluong = GetDec(l, "sluong"),
                        Dgia = GetDec(l, "dgia"),
                        Tlckhau = GetDec(l, "tlckhau"),
                        Stckhau = GetDec(l, "stckhau"),
                        Ltsuat = label,
                        Tsuat = rate,
                        Thtien = thtien,
                        Tthue = tthue
                    });
                    idx++;
                }
            }
            catch { }
        }

        private async Task TryDownloadXmlAsync(HttpClient client, string xmlEp, FdiInvoice inv, string storageDir)
        {
            try
            {
                string query = $"nbmst={Uri.EscapeDataString(inv.Nbmst)}&khhdon={Uri.EscapeDataString(inv.Khhdon)}&shdon={Uri.EscapeDataString(inv.Shdon)}&khmshdon={Uri.EscapeDataString(inv.Khmshdon)}";
                var res = await client.GetAsync($"{GdtBaseUrl}/{xmlEp}?{query}");
                if (!res.IsSuccessStatusCode && xmlEp.StartsWith("sco-query"))
                {
                    res = await client.GetAsync($"{GdtBaseUrl}/query/invoices/export-xml?{query}");
                }
                if (!res.IsSuccessStatusCode) return;

                byte[] zipBytes = await res.Content.ReadAsByteArrayAsync();
                if (zipBytes.Length == 0) return;

                using var ms = new MemoryStream(zipBytes);
                var parsed = _xmlService.ParseFromStream(ms, $"{inv.Khmshdon}_{inv.Khhdon}_{inv.Shdon}.zip", inv.CompanyTaxCode, storageDir, inv.InvoiceType);
                if (parsed.Count > 0)
                {
                    inv.XmlFilePath = parsed[0].XmlFilePath;
                    if (inv.Lines.Count == 0 && parsed[0].Lines.Count > 0)
                        inv.Lines = parsed[0].Lines;
                }
            }
            catch { }
        }

        private static string GetStr(JsonElement el, string prop)
        {
            if (el.TryGetProperty(prop, out var val))
            {
                if (val.ValueKind == JsonValueKind.String) return val.GetString() ?? "";
                if (val.ValueKind == JsonValueKind.Number) return val.GetRawText();
            }
            return "";
        }

        private static int GetInt(JsonElement el, string prop, int defVal) =>
            el.TryGetProperty(prop, out var val) && val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out int i) ? i : defVal;

        private static int? GetNullableInt(JsonElement el, string prop) =>
            el.TryGetProperty(prop, out var val) && val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out int i) ? i : null;

        private static decimal GetDec(JsonElement el, string prop)
        {
            if (el.TryGetProperty(prop, out var val))
            {
                if (val.ValueKind == JsonValueKind.Number && val.TryGetDecimal(out decimal d)) return d;
                if (val.ValueKind == JsonValueKind.String && decimal.TryParse(val.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var d2)) return d2;
            }
            return 0m;
        }
    }
}
