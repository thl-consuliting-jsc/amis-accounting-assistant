using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services
{
    public class GdtPortalClient
    {
        private const string GdtBaseUrl = "https://hoadondientu.gdt.gov.vn/api";
        private const int MaxXmlRecoveryConcurrency = 3;
        private const int MaxXmlSyncConcurrency = 10;
        private const int MaxDetailSyncConcurrency = 10;
        private readonly HttpClient _http;
        private readonly HttpClient _scoCaptchaHttp;
        private readonly XmlInvoiceParser _xmlParser;
        private readonly Func<string, Task<string>>? _scoCaptchaSolver;
        private long _retryAfterUtcTicks;

        public GdtPortalClient(HttpClient httpClient, XmlInvoiceParser xmlParser,
            Func<string, Task<string>>? scoCaptchaSolver = null, HttpClient? scoCaptchaClient = null)
        {
            _http = httpClient;
            _scoCaptchaHttp = scoCaptchaClient ?? httpClient;
            _xmlParser = xmlParser;
            _scoCaptchaSolver = scoCaptchaSolver;
            ApplyStandardHeaders(_http);
            if (!ReferenceEquals(_scoCaptchaHttp, _http)) ApplyStandardHeaders(_scoCaptchaHttp);
        }

        public static void ApplyStandardHeaders(HttpClient client)
        {
            client.Timeout = TimeSpan.FromSeconds(60);
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "vi");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Origin", "https://hoadondientu.gdt.gov.vn");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Referer", "https://hoadondientu.gdt.gov.vn/");
            client.DefaultRequestHeaders.TryAddWithoutValidation("End-Point", "/");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Action", "");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Priority", "u=1, i");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Request-Id", Guid.NewGuid().ToString());
            if (client.DefaultRequestHeaders.UserAgent.Count == 0)
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36");
            }
        }

        public async Task<(bool Success, string Key, string Svg, string Message)> GetCaptchaAsync(
            CancellationToken cancellationToken = default)
            => await GetCaptchaAsync(_http, cancellationToken);

        private static async Task<(bool Success, string Key, string Svg, string Message)> GetCaptchaAsync(
            HttpClient client, CancellationToken cancellationToken)
        {
            using var res = await client.GetAsync($"{GdtBaseUrl}/captcha", cancellationToken);
            string body = await res.Content.ReadAsStringAsync();
            if (!res.IsSuccessStatusCode)
                return (false, "", "", $"HTTP {(int)res.StatusCode}: {body}");

            using var doc = JsonDocument.Parse(body);
            return (true, GetStr(doc.RootElement, "key"), GetStr(doc.RootElement, "content"), "");
        }

        public async Task<(bool Success, string Token, string Message)> AuthenticateAsync(string username, string password, string ckey, string cvalue)
        {
            var payload = JsonSerializer.Serialize(new
            {
                username = username.Trim(),
                password,
                cvalue = cvalue.Trim(),
                ckey = ckey.Trim()
            });

            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            var res = await _http.PostAsync($"{GdtBaseUrl}/security-taxpayer/authenticate", content);
            string body = await res.Content.ReadAsStringAsync();

            if (!res.IsSuccessStatusCode)
                return (false, "", $"HTTP {(int)res.StatusCode}: {body}");

            using var doc = JsonDocument.Parse(body);
            string token = GetStr(doc.RootElement, "token");
            return string.IsNullOrWhiteSpace(token)
                ? (false, "", "Không nhận được Token.")
                : (true, token, "Đăng nhập thành công!");
        }

        public async Task<(List<FdiInvoiceEntity> Invoices, List<string> Warnings)> FetchInvoicesAsync(
            string token,
            string companyTaxCode,
            DateTime dateFrom,
            DateTime dateTo,
            string invoiceType,
            bool includeLineDetails,
            bool downloadXml,
            string? storageDir,
            IProgress<string>? progress = null)
        {
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());

            var queries = new List<(string ListEp, string DetailEp, string XmlEp, string LocalType)>();
            bool wantSold = invoiceType is "ALL" or "SOLD";
            bool wantPurchase = invoiceType is "ALL" or "PURCHASE";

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

            // Cổng TCT giới hạn tối đa 30 ngày mỗi lượt query.
            var work = new List<(string ListEp, string DetailEp, string XmlEp, string LocalType,
                string FromStr, string ToStr, string SearchParam)>();
            var cursor = dateFrom.Date;
            while (cursor <= dateTo.Date)
            {
                // The portal also rejects a range that crosses more than one
                // calendar month, even when it contains fewer than 30 days.
                var chunkEnd = cursor.AddDays(29);
                var monthEnd = new DateTime(cursor.Year, cursor.Month,
                    DateTime.DaysInMonth(cursor.Year, cursor.Month));
                if (chunkEnd > monthEnd) chunkEnd = monthEnd;
                if (chunkEnd > dateTo.Date) chunkEnd = dateTo.Date;

                string fromStr = cursor.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
                string toStr = chunkEnd.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
                string searchParam = Uri.EscapeDataString($"tdlap=ge={fromStr}T00:00:00;tdlap=le={toStr}T23:59:59");

                foreach (var q in queries)
                    work.Add((q.ListEp, q.DetailEp, q.XmlEp, q.LocalType, fromStr, toStr, searchParam));

                cursor = chunkEnd.AddDays(1);
            }

            int finishedQueries = 0;
            progress?.Report($"Đang tải danh sách: 0/{work.Count} lượt...");
            // Keep one regular request and one SCO request active at a time to avoid
            // overlapping SCO captcha challenges while preserving the two streams.
            using var regularGate = new SemaphoreSlim(1);
            using var scoGate = new SemaphoreSlim(1);
            var tasks = work.Select(async q =>
            {
                var gate = q.ListEp.StartsWith("sco-query/", StringComparison.Ordinal)
                    ? scoGate : regularGate;
                await gate.WaitAsync();
                try
                {
                    var result = await FetchQueryAsync(q.ListEp, q.LocalType,
                        q.FromStr, q.ToStr, q.SearchParam, companyTaxCode);
                    int finished = Interlocked.Increment(ref finishedQueries);
                    progress?.Report($"Đã xử lý {finished}/{work.Count} lượt; lượt này {result.Invoices.Count} HĐ.");
                    return result;
                }
                finally { gate.Release(); }
            }).ToArray();
            var results = await Task.WhenAll(tasks);
            var related = await FetchRelatedInvoicesAsync(results, work, companyTaxCode);
            if (includeLineDetails || (downloadXml && !string.IsNullOrWhiteSpace(storageDir)))
            {
                // Both endpoints may return one invoice. Enrich the last occurrence,
                // matching the repository's final upsert while avoiding duplicate XML writes.
                var duplicateGroups = results.SelectMany((result, index) => result.Invoices.Select(invoice =>
                        (Invoice: invoice, work[index].DetailEp, work[index].XmlEp)))
                    .Concat(related.Invoices)
                    .GroupBy(item => (item.Invoice.InvoiceType.ToUpperInvariant(),
                        item.Invoice.Khmshdon, (item.Invoice.Khhdon ?? "").ToUpperInvariant(), item.Invoice.Shdon))
                    .ToArray();
                var unique = duplicateGroups.Select(group => group.Last()).ToArray();
                bool fetchXml = downloadXml && !string.IsNullOrWhiteSpace(storageDir);
                int xmlCompleted = 0;
                int detailCompleted = 0;
                int xmlFailures = 0;
                int detailFailures = 0;
                var xmlFailureDetails = new ConcurrentBag<(string Invoice, string Reason)>();
                var detailLines = new List<HdHhdVuEntity>?[unique.Length];
                void ReportEnrichmentProgress() => progress?.Report(
                    $"Đang tải XML: {Volatile.Read(ref xmlCompleted)}/{(fetchXml ? unique.Length : 0)} HĐ; " +
                    $"chi tiết: {Volatile.Read(ref detailCompleted)}/{(includeLineDetails ? unique.Length : 0)} HĐ...");
                ReportEnrichmentProgress();

                // Run two independent bounded streams so slow XML downloads do not
                // consume the detail stream's ten available slots (or vice versa).
                Task xmlTask = fetchXml
                    ? Parallel.ForEachAsync(unique,
                        new ParallelOptions { MaxDegreeOfParallelism = MaxXmlSyncConcurrency },
                        async (item, _) =>
                        {
                            var xmlResult = await DownloadXmlWithFallbackAsync(item.XmlEp, item.Invoice, storageDir!);
                            if (!xmlResult.Success)
                            {
                                Interlocked.Increment(ref xmlFailures);
                                xmlFailureDetails.Add(($"{item.Invoice.Khhdon}/{item.Invoice.Shdon}", xmlResult.Reason));
                            }
                            int done = Interlocked.Increment(ref xmlCompleted);
                            if (done == unique.Length || done % 10 == 0) ReportEnrichmentProgress();
                        })
                    : Task.CompletedTask;
                Task detailTask = includeLineDetails
                    ? Parallel.ForEachAsync(Enumerable.Range(0, unique.Length),
                        new ParallelOptions { MaxDegreeOfParallelism = MaxDetailSyncConcurrency },
                        async (index, _) =>
                        {
                            var item = unique[index];
                            // Fetch into a separate object so XML and detail workers never
                            // mutate the same Lines collection concurrently.
                            var detailInvoice = new FdiInvoiceEntity
                            {
                                Nbmst = item.Invoice.Nbmst,
                                CompanyTaxCode = item.Invoice.CompanyTaxCode,
                                Khhdon = item.Invoice.Khhdon,
                                Shdon = item.Invoice.Shdon,
                                Khmshdon = item.Invoice.Khmshdon,
                                Dvtte = item.Invoice.Dvtte,
                                Tgia = item.Invoice.Tgia
                            };
                            if (await TryFetchLineDetailsAsync(item.DetailEp, detailInvoice))
                                detailLines[index] = detailInvoice.Lines;
                            int done = Interlocked.Increment(ref detailCompleted);
                            if (done == unique.Length || done % 10 == 0) ReportEnrichmentProgress();
                        })
                    : Task.CompletedTask;
                await Task.WhenAll(xmlTask, detailTask);
                for (int index = 0; index < unique.Length; index++)
                {
                    if (unique[index].Invoice.Lines.Count == 0 && detailLines[index] != null)
                        unique[index].Invoice.Lines = detailLines[index]!;
                    if (includeLineDetails && detailLines[index] == null && unique[index].Invoice.Lines.Count == 0)
                        detailFailures++;
                }
                foreach (var group in duplicateGroups)
                {
                    var enrichedInvoice = group.Last().Invoice;
                    foreach (var item in group.SkipLast(1))
                    {
                        var invoice = item.Invoice;
                        if (enrichedInvoice.Lines.Count > 0) invoice.Lines = enrichedInvoice.Lines;
                        if (!string.IsNullOrWhiteSpace(enrichedInvoice.FileName)) invoice.FileName = enrichedInvoice.FileName;
                        if (!string.IsNullOrWhiteSpace(enrichedInvoice.FolderUrl)) invoice.FolderUrl = enrichedInvoice.FolderUrl;
                        if (!string.IsNullOrWhiteSpace(enrichedInvoice.Thttoan)) invoice.Thttoan = enrichedInvoice.Thttoan;
                        if (!string.IsNullOrWhiteSpace(enrichedInvoice.TraCuuUrl)) invoice.TraCuuUrl = enrichedInvoice.TraCuuUrl;
                        if (!string.IsNullOrWhiteSpace(enrichedInvoice.TraCuuKey)) invoice.TraCuuKey = enrichedInvoice.TraCuuKey;
                        if (!string.IsNullOrWhiteSpace(enrichedInvoice.Ngcnhat)) invoice.Ngcnhat = enrichedInvoice.Ngcnhat;
                        if (!string.IsNullOrWhiteSpace(enrichedInvoice.Cqtcks)) invoice.Cqtcks = enrichedInvoice.Cqtcks;
                        if (!string.IsNullOrWhiteSpace(enrichedInvoice.Nky)) invoice.Nky = enrichedInvoice.Nky;
                    }
                }
                if (xmlFailures > 0)
                {
                    related.Warnings.Add($"Không tải được XML gốc của {xmlFailures}/{unique.Length} hóa đơn; dữ liệu chưa đầy đủ.");
                    foreach (var group in xmlFailureDetails.GroupBy(x => x.Reason).OrderByDescending(x => x.Count()).Take(5))
                        related.Warnings.Add($"XML gốc: {group.Count()} HĐ gặp {group.Key}. Ví dụ: {string.Join(", ", group.Take(3).Select(x => x.Invoice))}.");
                }
                if (detailFailures > 0)
                    related.Warnings.Add($"Không tải được chi tiết dòng hàng của {detailFailures}/{unique.Length} hóa đơn; dữ liệu chưa đầy đủ.");
            }
            return (results.SelectMany(r => r.Invoices).Concat(related.Invoices.Select(x => x.Invoice)).ToList(),
                results.SelectMany(r => r.Warnings).Concat(related.Warnings).ToList());
        }

        private async Task<(List<(FdiInvoiceEntity Invoice, string DetailEp, string XmlEp)> Invoices,
            List<string> Warnings)> FetchRelatedInvoicesAsync(
            (List<FdiInvoiceEntity> Invoices, List<string> Warnings)[] results,
            List<(string ListEp, string DetailEp, string XmlEp, string LocalType,
                string FromStr, string ToStr, string SearchParam)> work,
            string companyTaxCode)
        {
            var discovered = new List<(FdiInvoiceEntity Invoice, string DetailEp, string XmlEp)>();
            var warnings = new List<string>();
            var known = results.SelectMany(r => r.Invoices)
                .GroupBy(InvoiceKey, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(x => x.Key, x => x.Last(), StringComparer.OrdinalIgnoreCase);
            var checkedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < results.Length; i++)
            {
                foreach (var invoice in results[i].Invoices.Where(x => x.Tthai is 2 or 3 or 4 or 5))
                {
                    string key = InvoiceKey(invoice);
                    if (!checkedKeys.Add(key)) continue;
                    string mode = work[i].ListEp.StartsWith("sco-query/", StringComparison.Ordinal)
                        ? "sco-query" : "query";
                    string qs = $"nbmst={Uri.EscapeDataString(invoice.Nbmst ?? "")}" +
                        $"&khhdon={Uri.EscapeDataString(invoice.Khhdon)}" +
                        $"&shdon={invoice.Shdon}&khmshdon={invoice.Khmshdon}";
                    try
                    {
                        using var response = await GetWithRateLimitAsync($"{GdtBaseUrl}/{mode}/invoices/relative?{qs}");
                        if (!response.IsSuccessStatusCode)
                        {
                            warnings.Add($"Không tra cứu được hóa đơn liên quan {invoice.Khhdon}/{invoice.Shdon}: HTTP {(int)response.StatusCode}.");
                            continue;
                        }

                        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                        var rows = doc.RootElement.ValueKind == JsonValueKind.Array
                            ? doc.RootElement
                            : doc.RootElement.TryGetProperty("datas", out var data) ? data : default;
                        if (rows.ValueKind != JsonValueKind.Array)
                        {
                            warnings.Add($"Dữ liệu hóa đơn liên quan {invoice.Khhdon}/{invoice.Shdon} không hợp lệ.");
                            continue;
                        }

                        var group = new List<FdiInvoiceEntity> { invoice };
                        foreach (var row in rows.EnumerateArray())
                        {
                            if (row.ValueKind != JsonValueKind.Object || string.IsNullOrWhiteSpace(GetStr(row, "tdlap")))
                                continue;
                            var member = MapRow(row, companyTaxCode, invoice.InvoiceType);
                            if (member == null || !string.Equals(member.Nbmst, invoice.Nbmst, StringComparison.OrdinalIgnoreCase) ||
                                (invoice.InvoiceType == "PURCHASE" &&
                                 !string.Equals(member.Nmmst, companyTaxCode, StringComparison.OrdinalIgnoreCase)))
                                continue;
                            string memberKey = InvoiceKey(member);
                            if (known.TryGetValue(memberKey, out var existing)) member = existing;
                            else
                            {
                                known.Add(memberKey, member);
                                discovered.Add((member, work[i].DetailEp, work[i].XmlEp));
                            }
                            if (!group.Any(x => InvoiceKey(x).Equals(memberKey, StringComparison.OrdinalIgnoreCase)))
                                group.Add(member);
                        }

                        var original = group.FirstOrDefault(x => x.Shdgoc is null or 0);
                        if (original == null) continue;
                        string groupId = ($"{companyTaxCode}|{invoice.InvoiceType}|{original.Nbmst}|" +
                            $"{original.Khmshdon}|{original.Khhdon}|{original.Shdon}").ToUpperInvariant();
                        foreach (var member in group)
                        {
                            member.RelativeInvoiceGroupId = groupId;
                            member.RelativeInvoices = group.Where(x => !ReferenceEquals(x, member))
                                .Select(x => new FdiRelativeInvoiceRefDto
                                {
                                    Id = x.Id, Shdon = x.Shdon, Shdgoc = x.Shdgoc,
                                    Tdlap = x.Tdlap, Tthai = x.Tthai
                                }).ToList();
                        }
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
                    {
                        warnings.Add($"Không tra cứu được hóa đơn liên quan {invoice.Khhdon}/{invoice.Shdon}: {ex.GetType().Name}.");
                    }
                }
            }
            return (discovered, warnings);
        }

        private static string InvoiceKey(FdiInvoiceEntity invoice) =>
            $"{invoice.InvoiceType}|{invoice.Khmshdon}|{invoice.Khhdon}|{invoice.Shdon}|{invoice.Nbmst}";

        private async Task<(List<FdiInvoiceEntity> Invoices, List<string> Warnings)> FetchQueryAsync(
            string listEp, string localType, string fromStr, string toStr,
            string searchParam, string companyTaxCode)
        {
            var list = new List<FdiInvoiceEntity>();
            var warnings = new List<string>();
            string? stateToken = null;
            int endpointCount = 0;
            do
            {
                string url = $"{GdtBaseUrl}/{listEp}?sort=tdlap:desc&size=50&search={searchParam}";
                if (!string.IsNullOrEmpty(stateToken))
                    url += $"&state={Uri.EscapeDataString(stateToken)}";

                var (response, requestError) = listEp.StartsWith("sco-query/", StringComparison.Ordinal)
                    ? await GetScoInvoiceListResponseAsync(url)
                    : await GetInvoiceListResponseAsync(url);
                if (response == null)
                {
                    warnings.Add($"{listEp} ({fromStr}-{toStr}): {requestError}");
                    break;
                }
                using var res = response;
                string body = await res.Content.ReadAsStringAsync();
                if (!res.IsSuccessStatusCode)
                {
                    if (res.StatusCode == HttpStatusCode.Unauthorized)
                    {
                        warnings.Add($"{listEp} ({fromStr}-{toStr}): HTTP 401 - Cổng TCT từ chối token hoặc phiên đăng nhập; chưa thể kết luận token đã hết hạn.");
                        break;
                    }
                    string shortBody = body.Length > 160 ? body[..160] : body;
                    warnings.Add($"{listEp} ({fromStr}-{toStr}): HTTP {(int)res.StatusCode} {shortBody}");
                    break;
                }

                JsonDocument doc;
                try { doc = JsonDocument.Parse(body); }
                catch (JsonException)
                {
                    warnings.Add($"{listEp} ({fromStr}-{toStr}): Cổng TCT trả dữ liệu JSON không hợp lệ.");
                    break;
                }
                using var parsedDoc = doc;

                stateToken = doc.RootElement.TryGetProperty("state", out var st) && st.ValueKind == JsonValueKind.String
                    ? st.GetString()
                    : null;

                if (!doc.RootElement.TryGetProperty("datas", out var datas) || datas.ValueKind != JsonValueKind.Array)
                {
                    warnings.Add($"{listEp} ({fromStr}-{toStr}): Không có trường datas.");
                    break;
                }

                var page = new List<FdiInvoiceEntity>();
                foreach (var row in datas.EnumerateArray())
                {
                    var inv = MapRow(row, companyTaxCode, localType);
                    if (inv == null) continue;
                    page.Add(inv);
                }

                list.AddRange(page);
                endpointCount += page.Count;
            } while (!string.IsNullOrEmpty(stateToken));

            if (listEp.StartsWith("query/") && warnings.Count == 0)
                warnings.Add($"OK {listEp} ({fromStr}-{toStr}): {endpointCount} HĐ");

            return (list, warnings);
        }

        private async Task<(HttpResponseMessage? Response, string Error)> GetScoInvoiceListResponseAsync(string url)
        {
            if (_scoCaptchaSolver == null)
                return (null, "Chưa cấu hình nhận diện captcha cho nhánh SCO; chưa thể xác nhận đủ hóa đơn.");

            string lastError = "Không nhận diện được captcha SCO.";
            int transportFailures = 0;
            for (int attempt = 1; attempt <= 5; attempt++)
            {
                try
                {
                    using var captchaTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    var (success, key, svg, message) = await GetCaptchaAsync(_scoCaptchaHttp, captchaTimeout.Token);
                    if (!success || string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(svg))
                    {
                        lastError = string.IsNullOrWhiteSpace(message) ? "Cổng TCT không trả captcha SCO hợp lệ." : message;
                        continue;
                    }

                    string answer = (await _scoCaptchaSolver(svg)).Trim();
                    if (string.IsNullOrWhiteSpace(answer))
                    {
                        lastError = "Không nhận diện được captcha SCO.";
                        continue;
                    }

                    string requestUrl = $"{url}&ckey={Uri.EscapeDataString(key)}&cvalue={Uri.EscapeDataString(answer)}";
                    // A timed-out request may have consumed its captcha. Fetch a new
                    // challenge for the retry instead of sending the same key twice.
                    var (response, requestError) = await GetInvoiceListResponseAsync(requestUrl, maxAttempts: 1);
                    if (response == null)
                    {
                        lastError = requestError;
                        if (++transportFailures >= 2)
                            return (null, $"Nhánh SCO: {lastError} Đã thử lại với captcha mới.");
                        await Task.Delay(1000);
                        continue;
                    }
                    if (response.IsSuccessStatusCode)
                        return (response, "");

                    string body = await response.Content.ReadAsStringAsync();
                    if (!body.Contains("captcha", StringComparison.OrdinalIgnoreCase))
                        return (response, "");

                    response.Dispose();
                    lastError = "Cổng TCT từ chối captcha SCO.";
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or
                    InvalidOperationException or FormatException or ArgumentException or IOException)
                {
                    lastError = $"Không lấy/nhận diện được captcha SCO ({ex.GetType().Name}).";
                }
            }
            return (null, $"{lastError} Đã thử 5 lần; chưa thể xác nhận đủ hóa đơn.");
        }

        private async Task<(HttpResponseMessage? Response, string Error)> GetInvoiceListResponseAsync(
            string url, int maxAttempts = 2)
        {
            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                try
                {
                    return (await GetWithRateLimitAsync(url), "");
                }
                catch (TaskCanceledException) when (attempt < maxAttempts)
                {
                    await Task.Delay(500);
                }
                catch (HttpRequestException) when (attempt < maxAttempts)
                {
                    await Task.Delay(500);
                }
                catch (TaskCanceledException)
                {
                    return (null, $"Hết thời gian chờ 60 giây sau {maxAttempts} lần thử; kết quả các trang trước đã được giữ lại.");
                }
                catch (HttpRequestException ex)
                {
                    return (null, $"Không kết nối được Cổng TCT sau {maxAttempts} lần thử ({ex.GetType().Name}); kết quả các trang trước đã được giữ lại.");
                }
            }
            return (null, "Không nhận được phản hồi từ Cổng TCT.");
        }

        private async Task<HttpResponseMessage> GetWithRateLimitAsync(string url)
        {
            for (int attempt = 0; ; attempt++)
            {
                long waitTicks = Interlocked.Read(ref _retryAfterUtcTicks) - DateTime.UtcNow.Ticks;
                if (waitTicks > 0) await Task.Delay(TimeSpan.FromTicks(waitTicks));

                var response = await _http.GetAsync(url);
                if (response.StatusCode != HttpStatusCode.TooManyRequests || attempt >= 4)
                    return response;

                var retryAfter = response.Headers.RetryAfter;
                var delay = retryAfter?.Delta ??
                    (retryAfter?.Date - DateTimeOffset.UtcNow) ??
                    TimeSpan.FromSeconds(Math.Min(30, 2 << attempt));
                if (delay < TimeSpan.FromSeconds(1)) delay = TimeSpan.FromSeconds(1);
                if (delay > TimeSpan.FromSeconds(60)) delay = TimeSpan.FromSeconds(60);
                long until = DateTime.UtcNow.Add(delay).Ticks;
                long current;
                do
                {
                    current = Interlocked.Read(ref _retryAfterUtcTicks);
                    if (current >= until) break;
                } while (Interlocked.CompareExchange(ref _retryAfterUtcTicks, until, current) != current);
                response.Dispose();
            }
        }

        public static FdiInvoiceEntity? MapRow(JsonElement row, string companyTaxCode, string localType)
        {
            int shdon = InvoiceStateMachine.ParseInvoiceNumber(GetStr(row, "shdon"));
            if (shdon <= 0) return null;

            int khmshdon = (int)GetDouble(row, "khmshdon");
            if (khmshdon <= 0) khmshdon = 1;
            string khhdon = GetStr(row, "khhdon");
            string nbmst = GetStr(row, "nbmst");
            if (string.IsNullOrWhiteSpace(nbmst) && localType == "SOLD")
                nbmst = companyTaxCode.Trim();

            DateTime tdlap = DateTime.TryParse(GetStr(row, "tdlap"), out var d) ? d : DateTime.Today;
            int tthai = GetInt(row, "tthai", 1);
            int ttxly = GetInt(row, "ttxly", 5);
            double tgia = GetDouble(row, "tgia");
            if (tgia <= 0) tgia = 1.0;
            string dvtte = GetStr(row, "dvtte");
            if (string.IsNullOrWhiteSpace(dvtte)) dvtte = "VND";

            string nmten = GetStr(row, "nmten");
            string nmtnmua = GetStr(row, "nmtnmua");
            if (string.IsNullOrWhiteSpace(nmten)) nmten = nmtnmua;

            int shdgocVal = InvoiceStateMachine.ParseInvoiceNumber(GetStr(row, "shdgoc"));

            return new FdiInvoiceEntity
            {
                Id = string.IsNullOrWhiteSpace(GetStr(row, "id")) ? Guid.NewGuid().ToString() : GetStr(row, "id"),
                CompanyTaxCode = companyTaxCode.Trim(),
                InvoiceType = localType,
                Khmshdon = khmshdon,
                Khhdon = khhdon,
                Shdon = shdon,
                Tdlap = tdlap,
                Nky = GetStr(row, "nky"),
                TraCuuUrl = GetStr(row, "traCuuUrl"),
                TraCuuKey = GetStr(row, "traCuuKey"),
                Ngcnhat = GetStr(row, "ngcnhat"),
                Cqtcks = GetStr(row, "cqtcks"),
                Mhdon = GetStr(row, "mhdon"),
                Dvtte = dvtte,
                Tgia = tgia,
                Thttoan = GetStr(row, "thtttoan"),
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
                Tgtcthue = GetDouble(row, "tgtcthue"),
                Tgtthue = GetDouble(row, "tgtthue"),
                Ttcktmai = GetDouble(row, "ttcktmai"),
                Tgtphi = GetDouble(row, "tgtphi"),
                Tgtttbso = GetDouble(row, "tgtttbso"),
                Tgtttbchu = GetStr(row, "tgtttbchu"),
                Tthai = tthai,
                Ttxly = ttxly,
                Tchat = GetNullableInt(row, "tchat"),
                Ladhddt = GetNullableInt(row, "ladhddt"),
                Cqt = GetStr(row, "cqt"),
                Khmshdgoc = GetStr(row, "khmshdgoc"),
                Khhdgoc = GetStr(row, "khhdgoc"),
                Shdgoc = shdgocVal > 0 ? shdgocVal : null,
                IsNotForDeclaration = tthai == 4 || tthai == 6
            };
        }

        private async Task<bool> TryFetchLineDetailsAsync(string detailEp, FdiInvoiceEntity inv)
        {
            try
            {
                string sellerMst = inv.Nbmst ?? inv.CompanyTaxCode;
                string qs = $"nbmst={Uri.EscapeDataString(sellerMst)}&khhdon={Uri.EscapeDataString(inv.Khhdon)}&shdon={inv.Shdon}&khmshdon={inv.Khmshdon}";
                var res = await GetWithRateLimitAsync($"{GdtBaseUrl}/{detailEp}?{qs}");
                if (!res.IsSuccessStatusCode && detailEp.StartsWith("sco-query"))
                {
                    res.Dispose();
                    res = await GetWithRateLimitAsync($"{GdtBaseUrl}/query/invoices/detail?{qs}");
                }
                using var response = res;
                if (!res.IsSuccessStatusCode) return false;

                string body = await res.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("hdhhdvu", out var lines) || lines.ValueKind != JsonValueKind.Array)
                    return false;

                int idx = 1;
                foreach (var l in lines.EnumerateArray())
                {
                    int stt = GetInt(l, "stt", idx);
                    int tchat = GetInt(l, "tchat", 1);
                    var (label, rate) = XmlInvoiceParser.NormalizeTaxRate(GetStr(l, "ltsuat"));
                    double thtien = GetDouble(l, "thtien");
                    double tthue = GetDouble(l, "tthue");
                    if (tthue == 0 && rate > 0 && tchat != 4)
                        tthue = (double)Math.Round((decimal)thtien * (decimal)rate / 100m, 0, MidpointRounding.AwayFromZero);

                    inv.Lines.Add(new HdHhdVuEntity
                    {
                        Stt = stt,
                        Tchat = tchat,
                        Mhhdvu = GetStr(l, "mhhdvu"),
                        Ten = GetStr(l, "ten"),
                        Dvtinh = GetStr(l, "dvtinh"),
                        Sluong = GetDouble(l, "sluong"),
                        Dgia = GetDouble(l, "dgia"),
                        Tlckhau = GetDouble(l, "tlckhau"),
                        Stckhau = GetDouble(l, "stckhau"),
                        Ltsuat = label,
                        Tsuat = rate,
                        Thtien = thtien,
                        Tthue = tthue,
                        Dvtte = inv.Dvtte,
                        Tgia = inv.Tgia,
                        Sxep = idx
                    });
                    idx++;
                }
                return true;
            }
            catch { return false; }
        }

        public async Task<bool> DownloadOriginalXmlAsync(string token, FdiInvoiceDto invoice, string storageDir)
        {
            if (string.IsNullOrWhiteSpace(token)) return false;
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
            return await DownloadOriginalXmlCoreAsync(invoice, storageDir);
        }

        public async Task<int> DownloadOriginalXmlBatchAsync(string token, IReadOnlyCollection<FdiInvoiceDto> invoices,
            string storageDir, IProgress<int>? progress = null)
        {
            if (string.IsNullOrWhiteSpace(token) || invoices.Count == 0) return 0;
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
            int recovered = 0;
            int completed = 0;
            await Parallel.ForEachAsync(invoices,
                new ParallelOptions { MaxDegreeOfParallelism = MaxXmlRecoveryConcurrency },
                async (invoice, _) =>
                {
                    try
                    {
                        if (await DownloadOriginalXmlCoreAsync(invoice, storageDir))
                            Interlocked.Increment(ref recovered);
                    }
                    finally
                    {
                        progress?.Report(Interlocked.Increment(ref completed));
                    }
                });
            return recovered;
        }

        private async Task<bool> DownloadOriginalXmlCoreAsync(FdiInvoiceDto invoice, string storageDir)
        {
            var source = new FdiInvoiceEntity
            {
                CompanyTaxCode = invoice.CompanyTaxCode,
                InvoiceType = invoice.InvoiceType,
                Khmshdon = invoice.Khmshdon,
                Khhdon = invoice.Khhdon,
                Shdon = invoice.Shdon,
                Nbmst = invoice.Nbmst,
                Tdlap = invoice.Tdlap
            };
            if (!(await DownloadXmlWithFallbackAsync("query/invoices/export-xml", source, storageDir)).Success)
                return false;
            invoice.FolderUrl = source.FolderUrl;
            invoice.FileName = source.FileName;
            invoice.SourceXmlPath = Path.Combine(source.FolderUrl!, source.FileName!);
            return true;
        }

        private async Task<(bool Success, string Reason)> DownloadXmlWithFallbackAsync(
            string preferredEp, FdiInvoiceEntity inv, string storageDir)
        {
            string alternateEp = preferredEp.StartsWith("sco-query/", StringComparison.Ordinal)
                ? "query/invoices/export-xml" : "sco-query/invoices/export-xml";
            var first = await TryDownloadXmlAsync(preferredEp, inv, storageDir);
            if (first.Success) return first;
            var second = await TryDownloadXmlAsync(alternateEp, inv, storageDir);
            return second.Success ? second : (false, $"{preferredEp}: {first.Reason}; {alternateEp}: {second.Reason}");
        }

        private async Task<(bool Success, string Reason)> TryDownloadXmlAsync(
            string xmlEp, FdiInvoiceEntity inv, string storageDir)
        {
            try
            {
                string sellerMst = inv.Nbmst ?? inv.CompanyTaxCode;
                string qs = $"nbmst={Uri.EscapeDataString(sellerMst)}&khhdon={Uri.EscapeDataString(inv.Khhdon)}&shdon={inv.Shdon}&khmshdon={inv.Khmshdon}";
                using var res = await GetWithRateLimitAsync($"{GdtBaseUrl}/{xmlEp}?{qs}");
                if (!res.IsSuccessStatusCode) return (false, $"HTTP {(int)res.StatusCode}");

                byte[] zipBytes = await res.Content.ReadAsByteArrayAsync();
                if (zipBytes.Length == 0) return (false, "phản hồi rỗng");

                using var ms = new MemoryStream(zipBytes);
                var parsed = _xmlParser.ParseFromStream(ms, $"{inv.Khmshdon}_{inv.Khhdon}_{inv.Shdon}.zip", inv.CompanyTaxCode, storageDir, inv.InvoiceType);
                var match = parsed.FirstOrDefault(x => x.Khmshdon == inv.Khmshdon &&
                    x.Khhdon == inv.Khhdon && x.Shdon == inv.Shdon &&
                    string.Equals(x.Nbmst, inv.Nbmst, StringComparison.OrdinalIgnoreCase));
                if (match == null) return (false, parsed.Count == 0 ? "ZIP không có XML hóa đơn" : "XML không khớp hóa đơn");
                if (string.IsNullOrWhiteSpace(match.FolderUrl) || string.IsNullOrWhiteSpace(match.FileName) ||
                    !File.Exists(Path.Combine(match.FolderUrl, match.FileName)))
                    return (false, "không lưu được XML");

                inv.FileName = match.FileName;
                inv.FolderUrl = match.FolderUrl;
                if (string.IsNullOrWhiteSpace(inv.Thttoan)) inv.Thttoan = match.Thttoan;
                if (string.IsNullOrWhiteSpace(inv.TraCuuUrl)) inv.TraCuuUrl = match.TraCuuUrl;
                if (string.IsNullOrWhiteSpace(inv.TraCuuKey)) inv.TraCuuKey = match.TraCuuKey;
                if (string.IsNullOrWhiteSpace(inv.Ngcnhat)) inv.Ngcnhat = match.Ngcnhat;
                if (string.IsNullOrWhiteSpace(inv.Cqtcks)) inv.Cqtcks = match.Cqtcks;
                if (string.IsNullOrWhiteSpace(inv.Nky)) inv.Nky = match.Nky;
                if (inv.Lines.Count == 0 && match.Lines.Count > 0)
                    inv.Lines = match.Lines;
                return (true, "");
            }
            catch (Exception ex)
            {
                return (false, $"lỗi đọc hoặc tải XML ({ex.GetType().Name})");
            }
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

        private static double GetDouble(JsonElement el, string prop)
        {
            if (el.TryGetProperty(prop, out var val))
            {
                if (val.ValueKind == JsonValueKind.Number && val.TryGetDouble(out double d)) return d;
                if (val.ValueKind == JsonValueKind.String && double.TryParse(val.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var d2)) return d2;
            }
            return 0;
        }
    }
}
