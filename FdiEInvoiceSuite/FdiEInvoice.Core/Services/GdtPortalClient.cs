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
        private const int MaxRelatedConcurrency = 4;
        private const int MaxRegularListConcurrency = 4;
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
            IProgress<string>? progress = null,
            ConcurrentBag<GdtInvoiceSyncIssue>? issues = null)
        {
            var selection = GdtStreamSelection.FromLegacyType(invoiceType, FdiSyncDepthConstants.Full);
            var detailed = await FetchInvoicesByStreamsAsync(
                token, companyTaxCode, dateFrom, dateTo, selection,
                includeLineDetails, downloadXml, storageDir, null, progress, issues);
            return (detailed.Invoices, detailed.Warnings);
        }

        public async Task<GdtDetailedFetchResult> FetchInvoicesByStreamsAsync(
            string token,
            string companyTaxCode,
            DateTime dateFrom,
            DateTime dateTo,
            GdtStreamSelection selection,
            bool includeLineDetails,
            bool downloadXml,
            string? storageDir,
            ISet<string>? alreadyCompleteInvoiceKeys = null,
            IProgress<string>? progress = null,
            ConcurrentBag<GdtInvoiceSyncIssue>? issues = null)
        {
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());

            var queries = new List<(string Stream, string ListEp, string DetailEp, string XmlEp, string LocalType)>();
            if (selection.SoldRegular)
                queries.Add((FdiSyncStreamConstants.SoldRegular, "query/invoices/sold", "query/invoices/detail", "query/invoices/export-xml", "SOLD"));
            if (selection.SoldSco)
                queries.Add((FdiSyncStreamConstants.SoldSco, "sco-query/invoices/sold", "sco-query/invoices/detail", "sco-query/invoices/export-xml", "SOLD"));
            if (selection.PurchaseRegular)
                queries.Add((FdiSyncStreamConstants.PurchaseRegular, "query/invoices/purchase", "query/invoices/detail", "query/invoices/export-xml", "PURCHASE"));
            if (selection.PurchaseSco)
                queries.Add((FdiSyncStreamConstants.PurchaseSco, "sco-query/invoices/purchase", "sco-query/invoices/detail", "sco-query/invoices/export-xml", "PURCHASE"));

            if (queries.Count == 0)
                return new GdtDetailedFetchResult();

            string normDepth = FdiSyncDepthConstants.Normalize(selection.SyncDepth);
            bool wantFullEnrich = normDepth == FdiSyncDepthConstants.Full;

            // Cổng TCT giới hạn tối đa 30 ngày mỗi lượt query.
            var work = new List<(string Stream, string ListEp, string DetailEp, string XmlEp, string LocalType,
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
                    work.Add((q.Stream, q.ListEp, q.DetailEp, q.XmlEp, q.LocalType, fromStr, toStr, searchParam));

                cursor = chunkEnd.AddDays(1);
            }

            int finishedQueries = 0;
            int scheduledCount = 0;
            int xmlCompleted = 0;
            int detailCompleted = 0;
            int xmlFailures = 0;
            int detailFailures = 0;
            bool fetchXml = wantFullEnrich && downloadXml && !string.IsNullOrWhiteSpace(storageDir);
            bool fetchLines = wantFullEnrich && includeLineDetails;
            var skippedComplete = new ConcurrentDictionary<(string Type, int Model, string Symbol, int Number, string Seller), byte>();
            var xmlFailureDetails = new ConcurrentBag<(string Invoice, string Reason)>();
            var detailFailureDetails = new ConcurrentDictionary<(string Type, int Model, string Symbol, int Number, string Seller), string>();
            var enrichmentTasks = new ConcurrentBag<Task>();
            var enrichment = new ConcurrentDictionary<(string Type, int Model, string Symbol, int Number, string Seller),
                (FdiInvoiceEntity Invoice, string DetailEp, string XmlEp)>();
            var detailLines = new ConcurrentDictionary<(string Type, int Model, string Symbol, int Number, string Seller),
                List<HdHhdVuEntity>>();
            using var xmlGate = new SemaphoreSlim(MaxXmlSyncConcurrency);
            using var detailGate = new SemaphoreSlim(MaxDetailSyncConcurrency);

            static (string Type, int Model, string Symbol, int Number, string Seller) EnrichmentKey(FdiInvoiceEntity invoice) =>
                (invoice.InvoiceType.ToUpperInvariant(), invoice.Khmshdon,
                    (invoice.Khhdon ?? "").ToUpperInvariant(), invoice.Shdon,
                    (invoice.Nbmst ?? "").ToUpperInvariant());

            void ReportSyncProgress() => progress?.Report(
                $"Danh sách: {Volatile.Read(ref finishedQueries)}/{work.Count} lượt; " +
                $"XML: {Volatile.Read(ref xmlCompleted)}/{(fetchXml ? Volatile.Read(ref scheduledCount) : 0)} HĐ; " +
                $"chi tiết: {Volatile.Read(ref detailCompleted)}/{(fetchLines ? Volatile.Read(ref scheduledCount) : 0)} HĐ...");

            async Task LoadXmlAsync((FdiInvoiceEntity Invoice, string DetailEp, string XmlEp) item)
            {
                await xmlGate.WaitAsync();
                try
                {
                    var result = await DownloadXmlWithFallbackAsync(item.XmlEp, item.Invoice, storageDir!);
                    if (!result.Success)
                    {
                        Interlocked.Increment(ref xmlFailures);
                        xmlFailureDetails.Add(($"{item.Invoice.Khhdon}/{item.Invoice.Shdon}", result.Reason));
                        issues?.Add(GdtInvoiceSyncIssue.FromInvoice(item.Invoice, "XML gốc", result.Reason,
                            item.XmlEp.StartsWith("sco-query/", StringComparison.Ordinal)
                                ? "sco-query/invoices/export-xml, query/invoices/export-xml"
                                : "query/invoices/export-xml, sco-query/invoices/export-xml"));
                    }
                }
                finally
                {
                    xmlGate.Release();
                    int done = Interlocked.Increment(ref xmlCompleted);
                    if (done % 10 == 0 || done == Volatile.Read(ref scheduledCount)) ReportSyncProgress();
                }
            }

            async Task LoadDetailsAsync((string Type, int Model, string Symbol, int Number, string Seller) key,
                (FdiInvoiceEntity Invoice, string DetailEp, string XmlEp) item)
            {
                await detailGate.WaitAsync();
                try
                {
                    // Keep detail parsing separate from XML's invoice object until both finish.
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
                    var detailResult = await TryFetchLineDetailsAsync(item.DetailEp, detailInvoice);
                    if (detailResult.Success)
                        detailLines.TryAdd(key, detailInvoice.Lines);
                    else
                        detailFailureDetails.TryAdd(key, detailResult.Reason);
                }
                finally
                {
                    detailGate.Release();
                    int done = Interlocked.Increment(ref detailCompleted);
                    if (done % 10 == 0 || done == Volatile.Read(ref scheduledCount)) ReportSyncProgress();
                }
            }

            void ScheduleEnrichment(IEnumerable<(FdiInvoiceEntity Invoice, string DetailEp, string XmlEp)> items)
            {
                if (!fetchXml && !fetchLines) return;
                foreach (var group in items.GroupBy(item => EnrichmentKey(item.Invoice)))
                {
                    var item = group.Last();
                    if (alreadyCompleteInvoiceKeys != null && alreadyCompleteInvoiceKeys.Contains(InvoiceKey(item.Invoice)))
                    {
                        skippedComplete.TryAdd(group.Key, 1);
                        continue;
                    }
                    if (!enrichment.TryAdd(group.Key, item)) continue;
                    Interlocked.Increment(ref scheduledCount);
                    if (fetchXml) enrichmentTasks.Add(LoadXmlAsync(item));
                    if (fetchLines) enrichmentTasks.Add(LoadDetailsAsync(group.Key, item));
                }
                ReportSyncProgress();
            }

            ReportSyncProgress();
            // Independent date ranges can use separate regular requests. SCO list
            // requests stay serialized because each one consumes a captcha challenge.
            using var regularGate = new SemaphoreSlim(MaxRegularListConcurrency);
            using var scoGate = new SemaphoreSlim(1);
            var tasks = work.Select(async q =>
            {
                var gate = q.ListEp.StartsWith("sco-query/", StringComparison.Ordinal)
                    ? scoGate : regularGate;
                await gate.WaitAsync();
                try
                {
                    var result = await FetchQueryAsync(q.ListEp, q.LocalType,
                        q.FromStr, q.ToStr, q.SearchParam, companyTaxCode,
                        page => ScheduleEnrichment(page.Select(invoice =>
                            (invoice, q.DetailEp, q.XmlEp))));
                    Interlocked.Increment(ref finishedQueries);
                    ReportSyncProgress();
                    return result;
                }
                finally { gate.Release(); }
            }).ToArray();
            var results = await Task.WhenAll(tasks);

            var legacyWork = work.Select(w => (w.ListEp, w.DetailEp, w.XmlEp, w.LocalType, w.FromStr, w.ToStr, w.SearchParam)).ToList();
            var related = normDepth == FdiSyncDepthConstants.HeaderOnly
                ? (Invoices: new List<(FdiInvoiceEntity Invoice, string DetailEp, string XmlEp)>(), Warnings: new List<string>())
                : await FetchRelatedInvoicesAsync(results, legacyWork, companyTaxCode, issues);
            ScheduleEnrichment(related.Invoices);
            await Task.WhenAll(enrichmentTasks.ToArray());
            if (fetchXml || fetchLines)
            {
                // Propagate enriched data to every copy returned by the two list endpoints.
                var duplicateGroups = results.SelectMany((result, index) => result.Invoices.Select(invoice =>
                        (Invoice: invoice, work[index].DetailEp, work[index].XmlEp)))
                    .Concat(related.Invoices)
                    .GroupBy(item => EnrichmentKey(item.Invoice));
                foreach (var group in duplicateGroups)
                {
                    if (skippedComplete.ContainsKey(group.Key)) continue;
                    var enrichedInvoice = enrichment.TryGetValue(group.Key, out var scheduled)
                        ? scheduled.Invoice : group.Last().Invoice;
                    if (enrichedInvoice.Lines.Count == 0 && detailLines.TryGetValue(group.Key, out var lines))
                        enrichedInvoice.Lines = lines;
                    if (fetchLines && enrichedInvoice.Lines.Count == 0 && !detailLines.ContainsKey(group.Key))
                    {
                        detailFailures++;
                        if (detailFailureDetails.TryGetValue(group.Key, out var reason))
                            issues?.Add(GdtInvoiceSyncIssue.FromInvoice(enrichedInvoice, "Chi tiết dòng hàng", reason,
                                "query/invoices/detail, sco-query/invoices/detail"));
                    }
                    foreach (var item in group)
                    {
                        var invoice = item.Invoice;
                        if (ReferenceEquals(invoice, enrichedInvoice)) continue;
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
                    related.Warnings.Add($"Không tải được XML gốc của {xmlFailures}/{enrichment.Count} hóa đơn; dữ liệu chưa đầy đủ.");
                    foreach (var group in xmlFailureDetails.GroupBy(x => x.Reason).OrderByDescending(x => x.Count()).Take(5))
                        related.Warnings.Add($"XML gốc: {group.Count()} HĐ gặp {group.Key}. Ví dụ: {string.Join(", ", group.Take(3).Select(x => x.Invoice))}.");
                }
                if (detailFailures > 0)
                    related.Warnings.Add($"Không tải được chi tiết dòng hàng của {detailFailures}/{enrichment.Count} hóa đơn; dữ liệu chưa đầy đủ.");
            }

            var outcomes = queries.Select(q =>
            {
                var streamIndexes = Enumerable.Range(0, work.Count).Where(i => work[i].Stream == q.Stream).ToArray();
                var streamWarnings = streamIndexes.SelectMany(i => results[i].Warnings).ToList();
                var errorWarnings = streamWarnings
                    .Where(w => !w.StartsWith("OK ", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                bool isAuth = errorWarnings.Any(w => w.Contains("HTTP 401", StringComparison.OrdinalIgnoreCase));
                int count = streamIndexes.Sum(i => results[i].Invoices.Count);
                return new GdtStreamFetchOutcome
                {
                    Stream = q.Stream,
                    FetchedCount = count,
                    Warnings = streamWarnings,
                    IsAuthFailure = isAuth,
                    Succeeded = errorWarnings.Count == 0 && xmlFailures == 0 && detailFailures == 0,
                    ErrorMessage = errorWarnings.Count > 0 ? string.Join(" | ", errorWarnings) : null
                };
            }).ToList();

            return new GdtDetailedFetchResult
            {
                Invoices = results.SelectMany(r => r.Invoices).Concat(related.Invoices.Select(x => x.Invoice)).ToList(),
                Warnings = results.SelectMany(r => r.Warnings).Concat(related.Warnings).ToList(),
                StreamOutcomes = outcomes,
                XmlFailures = xmlFailures,
                DetailFailures = detailFailures
            };
        }

        private async Task<(List<(FdiInvoiceEntity Invoice, string DetailEp, string XmlEp)> Invoices,
            List<string> Warnings)> FetchRelatedInvoicesAsync(
            (List<FdiInvoiceEntity> Invoices, List<string> Warnings)[] results,
            List<(string ListEp, string DetailEp, string XmlEp, string LocalType,
                string FromStr, string ToStr, string SearchParam)> work,
            string companyTaxCode,
            ConcurrentBag<GdtInvoiceSyncIssue>? issues)
        {
            var discovered = new List<(FdiInvoiceEntity Invoice, string DetailEp, string XmlEp)>();
            var warnings = new List<string>();
            var known = results.SelectMany(r => r.Invoices)
                .GroupBy(InvoiceKey, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(x => x.Key, x => x.Last(), StringComparer.OrdinalIgnoreCase);
            var checkedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var candidates = new List<(FdiInvoiceEntity Invoice, string DetailEp, string XmlEp, string Mode)>();
            for (int i = 0; i < results.Length; i++)
            {
                foreach (var invoice in results[i].Invoices.Where(x => x.Tthai is 2 or 3 or 4 or 5))
                {
                    if (!checkedKeys.Add(InvoiceKey(invoice))) continue;
                    string mode = work[i].ListEp.StartsWith("sco-query/", StringComparison.Ordinal)
                        ? "sco-query" : "query";
                    candidates.Add((invoice, work[i].DetailEp, work[i].XmlEp, mode));
                }
            }

            // Fetch independent related groups concurrently, then apply them in the
            // original order so shared invoice links and warnings remain deterministic.
            var relatedRows = new List<FdiInvoiceEntity>?[candidates.Count];
            var errors = new string?[candidates.Count];
            await Parallel.ForEachAsync(Enumerable.Range(0, candidates.Count),
                new ParallelOptions { MaxDegreeOfParallelism = MaxRelatedConcurrency },
                async (index, _) =>
                {
                    var candidate = candidates[index];
                    var invoice = candidate.Invoice;
                    string qs = $"nbmst={Uri.EscapeDataString(invoice.Nbmst ?? "")}" +
                        $"&khhdon={Uri.EscapeDataString(invoice.Khhdon)}" +
                        $"&shdon={invoice.Shdon}&khmshdon={invoice.Khmshdon}";
                    try
                    {
                        using var response = await GetWithRateLimitAsync(
                            $"{GdtBaseUrl}/{candidate.Mode}/invoices/relative?{qs}");
                        if (!response.IsSuccessStatusCode)
                        {
                            errors[index] = $"Không tra cứu được hóa đơn liên quan {invoice.Khhdon}/{invoice.Shdon}: HTTP {(int)response.StatusCode}.";
                            return;
                        }

                        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                        var rows = doc.RootElement.ValueKind == JsonValueKind.Array
                            ? doc.RootElement
                            : doc.RootElement.TryGetProperty("datas", out var data) ? data : default;
                        if (rows.ValueKind != JsonValueKind.Array)
                        {
                            errors[index] = $"Dữ liệu hóa đơn liên quan {invoice.Khhdon}/{invoice.Shdon} không hợp lệ.";
                            return;
                        }

                        var members = new List<FdiInvoiceEntity>();
                        foreach (var row in rows.EnumerateArray())
                        {
                            if (row.ValueKind != JsonValueKind.Object || string.IsNullOrWhiteSpace(GetStr(row, "tdlap")))
                                continue;
                            var member = MapRow(row, companyTaxCode, invoice.InvoiceType);
                            if (member == null || !string.Equals(member.Nbmst, invoice.Nbmst, StringComparison.OrdinalIgnoreCase) ||
                                (invoice.InvoiceType == "PURCHASE" &&
                                 !string.Equals(member.Nmmst, companyTaxCode, StringComparison.OrdinalIgnoreCase)))
                                continue;
                            members.Add(member);
                        }
                        relatedRows[index] = members;
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
                    {
                        errors[index] = $"Không tra cứu được hóa đơn liên quan {invoice.Khhdon}/{invoice.Shdon}: {ex.GetType().Name}.";
                    }
                });

            for (int i = 0; i < candidates.Count; i++)
            {
                if (errors[i] != null)
                {
                    warnings.Add(errors[i]!);
                    issues?.Add(GdtInvoiceSyncIssue.FromInvoice(candidates[i].Invoice,
                        "Hóa đơn liên quan", errors[i]!,
                        $"{candidates[i].Mode}/invoices/relative"));
                }
                if (relatedRows[i] == null) continue;
                var invoice = candidates[i].Invoice;
                var group = new List<FdiInvoiceEntity> { invoice };
                foreach (var row in relatedRows[i]!)
                {
                    string memberKey = InvoiceKey(row);
                    FdiInvoiceEntity member;
                    if (known.TryGetValue(memberKey, out var existing)) member = existing;
                    else
                    {
                        member = row;
                        known.Add(memberKey, member);
                        discovered.Add((member, candidates[i].DetailEp, candidates[i].XmlEp));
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
            return (discovered, warnings);
        }

        public static string InvoiceKey(FdiInvoiceEntity invoice) =>
            $"{invoice.InvoiceType}|{invoice.Khmshdon}|{invoice.Khhdon}|{invoice.Shdon}|{invoice.Nbmst}".ToUpperInvariant();

        private async Task<(List<FdiInvoiceEntity> Invoices, List<string> Warnings)> FetchQueryAsync(
            string listEp, string localType, string fromStr, string toStr,
            string searchParam, string companyTaxCode,
            Action<IReadOnlyList<FdiInvoiceEntity>>? onPage = null)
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
                onPage?.Invoke(page);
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

        private async Task<(bool Success, string Reason)> TryFetchLineDetailsAsync(string detailEp, FdiInvoiceEntity inv)
        {
            var first = await TryFetchLineDetailsFromEndpointAsync(detailEp, inv);
            if (first.Success) return first;
            string alternateEp = detailEp.StartsWith("sco-query/", StringComparison.Ordinal)
                ? "query/invoices/detail" : "sco-query/invoices/detail";
            var second = await TryFetchLineDetailsFromEndpointAsync(alternateEp, inv);
            return second.Success ? second : (false,
                $"{detailEp}: {first.Reason}; {alternateEp}: {second.Reason}");
        }

        private async Task<(bool Success, string Reason)> TryFetchLineDetailsFromEndpointAsync(
            string detailEp, FdiInvoiceEntity inv)
        {
            try
            {
                string sellerMst = inv.Nbmst ?? inv.CompanyTaxCode;
                string qs = $"nbmst={Uri.EscapeDataString(sellerMst)}&khhdon={Uri.EscapeDataString(inv.Khhdon)}&shdon={inv.Shdon}&khmshdon={inv.Khmshdon}";
                using var res = await GetWithRateLimitAsync($"{GdtBaseUrl}/{detailEp}?{qs}");
                if (!res.IsSuccessStatusCode) return (false, $"HTTP {(int)res.StatusCode}");

                string body = await res.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("hdhhdvu", out var lines) || lines.ValueKind != JsonValueKind.Array)
                    return (false, "phản hồi không có danh sách dòng hàng");

                var parsedLines = new List<HdHhdVuEntity>();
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

                    parsedLines.Add(new HdHhdVuEntity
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
                inv.Lines = parsedLines;
                return (true, "");
            }
            catch (Exception ex) { return (false, ex.GetType().Name); }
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
