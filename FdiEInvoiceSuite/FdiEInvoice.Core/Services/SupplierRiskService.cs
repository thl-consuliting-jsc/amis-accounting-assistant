using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services
{
    public enum SupplierSyncMode
    {
        Missing,
        All
    }

    public sealed class TracuuNntRow
    {
        public int Stt { get; set; }
        public string TaxCode { get; set; } = "";
        public string TaxpayerName { get; set; } = "";
        public string Address { get; set; } = "";
        public string TaxAuthority { get; set; } = "";
        public string Status { get; set; } = "";
    }

    public sealed class TracuuNntResult
    {
        public bool Success { get; set; }
        public string? Message { get; set; }
        public List<TracuuNntRow> Data { get; set; } = new();
    }

    public sealed class SupplierBatchProgress
    {
        public string CurrentTaxCode { get; set; } = "";
        public int Current { get; set; }
        public int Total { get; set; }
        public int Success { get; set; }
        public int Failed { get; set; }
    }

    public sealed class SupplierBatchResult
    {
        public int Total { get; set; }
        public int Processed { get; set; }
        public int Success { get; set; }
        public int Failed { get; set; }
        public List<string> FailedTaxCodes { get; set; } = new();
        public bool SiteDown { get; set; }
        public bool Cancelled { get; set; }
    }

    public class SupplierRiskService
    {
        private const string BaseUrl = "https://tracuunnt.gdt.gov.vn/tcnnt";
        private const string DefaultUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64)";

        private readonly HttpClient _http;
        private readonly Func<byte[], CancellationToken, Task<string>> _captchaSolver;

        public SupplierRiskService(
            HttpClient? http = null,
            Func<byte[], CancellationToken, Task<string>>? captchaSolver = null)
        {
            _http = http ?? CreateDefaultHttpClient();
            if (_http.DefaultRequestHeaders.UserAgent.Count == 0)
            {
                _http.DefaultRequestHeaders.UserAgent.ParseAdd(DefaultUserAgent);
            }
            _captchaSolver = captchaSolver ?? SolveCaptchaOnlineAsync;
        }

        public static HttpClient CreateDefaultHttpClient()
        {
            var handler = new HttpClientHandler
            {
                UseCookies = false,
                ServerCertificateCustomValidationCallback = (_, _, _, _) => true
            };
            return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        }

        public async Task<bool> IsSiteDownAsync(string type = "doanhNghiep", CancellationToken ct = default)
        {
            string page = type == "caNhan" ? "mstcn.jsp" : "mstdn.jsp";
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(5));
                    using var req = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/{page}");
                    req.Headers.TryAddWithoutValidation("User-Agent", DefaultUserAgent);
                    using var res = await _http.SendAsync(req, cts.Token);
                    if ((int)res.StatusCode < 500)
                        return false;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    // Retry once after 500ms
                }

                if (attempt == 0)
                    await Task.Delay(500, ct);
            }
            return true;
        }

        public async Task<NhaCungCapEntity> LookupTaxpayerAsync(
            string taxCode,
            NhaCungCapEntity? seed = null,
            int maxAttempts = 30,
            CancellationToken ct = default)
        {
            string mst = taxCode.Trim();
            var sup = new NhaCungCapEntity
            {
                Id = seed?.Id ?? Guid.NewGuid().ToString(),
                Mst = mst,
                NewMst = seed?.NewMst,
                Name = seed?.Name,
                Address = seed?.Address,
                Status = seed?.Status ?? "Chưa kiểm tra",
                StatusChecked = false,
                UpdatedAt = DateTime.UtcNow
            };

            try
            {
                var lookup = await LookupWithRetryAsync(mst, "doanhNghiep", maxAttempts, ct);
                if (lookup.Success && lookup.Data.Count > 0)
                {
                    string firstTaxCode = lookup.Data[0].TaxCode.Trim();
                    bool hasExact = lookup.Data.Any(r => r.TaxCode.Trim() == mst);
                    string target = hasExact ? mst : firstTaxCode;
                    var selected = SelectBestRow(lookup.Data, target);

                    if (hasExact)
                    {
                        sup.Name = NullIfEmpty(selected.TaxpayerName) ?? sup.Name;
                        sup.Address = NullIfEmpty(selected.Address) ?? sup.Address;
                        sup.Status = NullIfEmpty(selected.Status) ?? "Chưa kiểm tra";
                        sup.NewMst = null;
                        sup.StatusChecked = true;
                        return sup;
                    }

                    if (!string.IsNullOrEmpty(firstTaxCode) && firstTaxCode != mst)
                    {
                        await Task.Delay(500, ct);
                        var second = await LookupWithRetryAsync(firstTaxCode, "doanhNghiep", maxAttempts, ct);
                        if (second.Success && second.Data.Count > 0)
                        {
                            var selected2 = SelectBestRow(second.Data, firstTaxCode);
                            sup.Name = NullIfEmpty(selected2.TaxpayerName) ?? sup.Name;
                            sup.Address = NullIfEmpty(selected2.Address) ?? sup.Address;
                            sup.Status = NullIfEmpty(selected2.Status) ?? "Chưa kiểm tra";
                            sup.NewMst = firstTaxCode;
                            sup.StatusChecked = true;
                            return sup;
                        }

                        sup.Name = NullIfEmpty(selected.TaxpayerName) ?? sup.Name;
                        sup.Address = NullIfEmpty(selected.Address) ?? sup.Address;
                        sup.Status = NullIfEmpty(selected.Status) ?? "Không tìm thấy";
                        sup.NewMst = firstTaxCode;
                        sup.StatusChecked = false;
                        return sup;
                    }

                    sup.Name = NullIfEmpty(selected.TaxpayerName) ?? sup.Name;
                    sup.Address = NullIfEmpty(selected.Address) ?? sup.Address;
                    sup.Status = NullIfEmpty(selected.Status) ?? "Chưa kiểm tra";
                    sup.NewMst = null;
                    sup.StatusChecked = true;
                    return sup;
                }

                sup.Status = string.IsNullOrWhiteSpace(lookup.Message) ? "Không tìm thấy" : lookup.Message;
                sup.StatusChecked = false;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                sup.Status = "Lỗi kết nối";
                sup.StatusChecked = false;
            }

            return sup;
        }

        public async Task<SupplierBatchResult> BatchLookupTaxCodesAsync(
            IEInvoiceRepository repo,
            string companyTaxCode,
            SupplierSyncMode mode = SupplierSyncMode.Missing,
            DateTime? tdlapFrom = null,
            DateTime? tdlapTo = null,
            IProgress<SupplierBatchProgress>? progress = null,
            CancellationToken ct = default)
        {
            var taxCodes = await repo.GetPurchaseSellerTaxCodesAsync(companyTaxCode, tdlapFrom, tdlapTo);
            taxCodes.Sort(StringComparer.OrdinalIgnoreCase);

            if (taxCodes.Count == 0)
                return new SupplierBatchResult();

            if (mode == SupplierSyncMode.Missing)
            {
                var existing = await repo.GetSuppliersByTaxCodesAsync(taxCodes);
                var checkedSet = existing.Values
                    .Where(s => s.StatusChecked)
                    .Select(s => s.Mst.Trim())
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                taxCodes = taxCodes.Where(m => !checkedSet.Contains(m)).ToList();
            }

            if (taxCodes.Count == 0)
                return new SupplierBatchResult();

            if (await IsSiteDownAsync("doanhNghiep", ct))
            {
                return new SupplierBatchResult
                {
                    Total = taxCodes.Count,
                    Processed = 0,
                    Success = 0,
                    Failed = taxCodes.Count,
                    FailedTaxCodes = taxCodes,
                    SiteDown = true
                };
            }

            var existingMap = await repo.GetSuppliersByTaxCodesAsync(taxCodes);
            int success = 0, failed = 0;
            var failedList = new List<string>();

            progress?.Report(new SupplierBatchProgress
            {
                CurrentTaxCode = "",
                Current = 0,
                Total = taxCodes.Count,
                Success = 0,
                Failed = 0
            });

            for (int i = 0; i < taxCodes.Count; i++)
            {
                if (ct.IsCancellationRequested)
                {
                    return new SupplierBatchResult
                    {
                        Total = taxCodes.Count,
                        Processed = success + failed,
                        Success = success,
                        Failed = failed,
                        FailedTaxCodes = failedList,
                        Cancelled = true
                    };
                }

                string mst = taxCodes[i];
                existingMap.TryGetValue(mst, out var seed);

                var res = await LookupTaxpayerAsync(mst, seed, maxAttempts: 30, ct);
                await repo.UpsertSupplierOnlyAsync(res);

                if (res.StatusChecked) success++;
                else
                {
                    failed++;
                    failedList.Add(mst);
                }

                progress?.Report(new SupplierBatchProgress
                {
                    CurrentTaxCode = mst,
                    Current = i + 1,
                    Total = taxCodes.Count,
                    Success = success,
                    Failed = failed
                });

                if (i + 1 < taxCodes.Count)
                    await Task.Delay(1500, ct);
            }

            return new SupplierBatchResult
            {
                Total = taxCodes.Count,
                Processed = success + failed,
                Success = success,
                Failed = failed,
                FailedTaxCodes = failedList,
                SiteDown = false
            };
        }

        public async Task<TracuuNntResult> LookupWithRetryAsync(
            string mst,
            string type = "doanhNghiep",
            int maxAttempts = 30,
            CancellationToken ct = default)
        {
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var res = await LookupOnceAsync(mst, type, ct);
                    if (string.Equals(res.Message, "Mã số thuế không hợp lệ!", StringComparison.Ordinal))
                        return res;
                    if (res.Data.Count > 0 && string.IsNullOrWhiteSpace(res.Data[0].TaxCode))
                    {
                        return new TracuuNntResult
                        {
                            Success = false,
                            Message = "Mã số thuế chưa được đăng ký!"
                        };
                    }
                    if (res.Success)
                        return res;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    // Retry up to maxAttempts
                }

                if (attempt + 1 < maxAttempts)
                    await Task.Delay(500, ct);
            }

            return new TracuuNntResult
            {
                Success = false,
                Message = "Quá thời gian chờ - không thể tra cứu"
            };
        }

        private async Task<TracuuNntResult> LookupOnceAsync(string mst, string type, CancellationToken ct)
        {
            string page = type == "caNhan" ? "mstcn" : "mstdn";
            string pageUrl = $"{BaseUrl}/{page}.jsp";
            long uid = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string captchaUrl = $"{BaseUrl}/captcha.png?uid={uid}";

            var cookies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            using (var getPage = new HttpRequestMessage(HttpMethod.Get, pageUrl))
            {
                getPage.Headers.TryAddWithoutValidation("User-Agent", DefaultUserAgent);
                using var pageRes = await _http.SendAsync(getPage, ct);
                MergeSetCookies(cookies, pageRes);
            }

            byte[] captchaBytes;
            using (var getCap = new HttpRequestMessage(HttpMethod.Get, captchaUrl))
            {
                if (cookies.Count > 0)
                    getCap.Headers.TryAddWithoutValidation("Cookie", BuildCookieHeader(cookies));
                getCap.Headers.TryAddWithoutValidation("User-Agent", DefaultUserAgent);
                getCap.Headers.TryAddWithoutValidation("Accept", "image/avif,image/webp,image/apng,image/svg+xml,image/*,*/*;q=0.8");
                getCap.Headers.TryAddWithoutValidation("Referer", pageUrl);
                using var capRes = await _http.SendAsync(getCap, ct);
                MergeSetCookies(cookies, capRes);
                captchaBytes = await capRes.Content.ReadAsByteArrayAsync(ct);
            }

            string captchaText = (await _captchaSolver(captchaBytes, ct)).Trim();
            if (string.IsNullOrWhiteSpace(captchaText))
            {
                return new TracuuNntResult { Success = false, Message = "Không giải được captcha" };
            }

            var form = new Dictionary<string, string>
            {
                ["cm"] = "cm",
                ["mst"] = mst,
                ["fullname"] = "",
                ["address"] = "",
                ["cmt"] = "",
                ["captcha"] = captchaText
            };

            using var postReq = new HttpRequestMessage(HttpMethod.Post, pageUrl)
            {
                Content = new FormUrlEncodedContent(form)
            };
            if (cookies.Count > 0)
                postReq.Headers.TryAddWithoutValidation("Cookie", BuildCookieHeader(cookies));
            postReq.Headers.TryAddWithoutValidation("User-Agent", DefaultUserAgent);
            postReq.Headers.TryAddWithoutValidation("Referer", pageUrl);

            using var postRes = await _http.SendAsync(postReq, ct);
            string html = await postRes.Content.ReadAsStringAsync(ct);
            return ParseTracuuNntHtml(html);
        }

        public static TracuuNntResult ParseTracuuNntHtml(string html)
        {
            if (string.IsNullOrWhiteSpace(html))
                return new TracuuNntResult { Success = false, Message = "Không tìm thấy dữ liệu" };

            var errMatch = Regex.Match(
                html,
                @"<p\b[^>]*style\s*=\s*[""'][^""']*color\s*:\s*red[^""']*[""'][^>]*>(.*?)</p>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (errMatch.Success)
            {
                string err = CleanHtmlText(errMatch.Groups[1].Value);
                if (!string.IsNullOrWhiteSpace(err))
                    return new TracuuNntResult { Success = false, Message = err };
            }

            var containerMatch = Regex.Match(
                html,
                @"<div\b[^>]*id\s*=\s*[""']resultContainer[""'][^>]*>(.*)",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            string scope = containerMatch.Success ? containerMatch.Groups[1].Value : html;

            var tableMatch = Regex.Match(
                scope,
                @"<table\b[^>]*class\s*=\s*[""'][^""']*\bta_border\b[^""']*[""'][^>]*>(.*?)</table>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (!tableMatch.Success)
                return new TracuuNntResult { Success = false, Message = "Không tìm thấy dữ liệu" };

            var rowMatches = Regex.Matches(tableMatch.Groups[1].Value, @"<tr\b[^>]*>(.*?)</tr>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (rowMatches.Count <= 1)
                return new TracuuNntResult { Success = false, Message = "Không tìm thấy dữ liệu" };

            var rows = new List<TracuuNntRow>();
            for (int i = 1; i < rowMatches.Count; i++)
            {
                var tdMatches = Regex.Matches(rowMatches[i].Groups[1].Value, @"<td\b[^>]*>(.*?)</td>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
                if (tdMatches.Count == 0) continue;

                string Cell(int idx) => idx < tdMatches.Count ? CleanHtmlText(tdMatches[idx].Groups[1].Value) : "";
                int.TryParse(Cell(0), out int stt);

                rows.Add(new TracuuNntRow
                {
                    Stt = stt,
                    TaxCode = Cell(1),
                    TaxpayerName = Cell(2),
                    Address = Cell(3),
                    TaxAuthority = Cell(4),
                    Status = Cell(5)
                });
            }

            if (rows.Count == 0)
                return new TracuuNntResult { Success = false, Message = "Không tìm thấy dữ liệu" };

            return new TracuuNntResult { Success = true, Data = rows };
        }

        public static TracuuNntRow SelectBestRow(List<TracuuNntRow> rows, string targetTaxCode)
        {
            string target = targetTaxCode.Trim();
            var matching = rows.Where(r => r.TaxCode.Trim() == target).ToList();
            var pool = matching.Count > 0 ? matching : rows;
            return pool.FirstOrDefault(r => string.Equals(r.Status.Trim(), "NNT đang hoạt động", StringComparison.Ordinal))
                   ?? pool[^1];
        }

        private static async Task<string> SolveCaptchaOnlineAsync(byte[] png, CancellationToken ct)
        {
            if (png.Length == 0) return "";
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            string payload = JsonSerializer.Serialize(new
            {
                image_base64 = "data:image/png;base64," + Convert.ToBase64String(png)
            });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var res = await client.PostAsync("https://captcha.thay-duc-ke-toan.com/api/v1/predict", content, ct);
            if (!res.IsSuccessStatusCode) return "";

            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            if (doc.RootElement.TryGetProperty("data", out var data) &&
                data.TryGetProperty("captcha", out var cap) &&
                cap.ValueKind == JsonValueKind.String)
            {
                return cap.GetString()?.Trim() ?? "";
            }
            return "";
        }

        private static void MergeSetCookies(Dictionary<string, string> cookies, HttpResponseMessage res)
        {
            if (!res.Headers.TryGetValues("Set-Cookie", out var values)) return;
            foreach (var raw in values)
            {
                string firstPart = raw.Split(';')[0];
                int eq = firstPart.IndexOf('=');
                if (eq <= 0) continue;
                string name = firstPart[..eq].Trim();
                string val = firstPart[(eq + 1)..].Trim();
                if (!string.IsNullOrEmpty(name))
                    cookies[name] = val;
            }
        }

        private static string BuildCookieHeader(Dictionary<string, string> cookies) =>
            string.Join("; ", cookies.Select(kv => $"{kv.Key}={kv.Value}"));

        private static string CleanHtmlText(string raw)
        {
            string noTags = Regex.Replace(raw, "<[^>]+>", " ");
            string decoded = WebUtility.HtmlDecode(noTags);
            return Regex.Replace(decoded, @"\s+", " ").Trim();
        }

        private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }
}
