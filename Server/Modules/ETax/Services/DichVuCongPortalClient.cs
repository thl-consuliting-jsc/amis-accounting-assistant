using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services
{
    public sealed class DichVuCongPortalClient
    {
        public const string DefaultBaseUrl = "https://dichvucong.gdt.gov.vn";
        private const string BrowserUa = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/144.0.0.0 Safari/537.36";

        private readonly string _baseUrl;
        private readonly TimeSpan _retryDelay;

        public DichVuCongPortalClient(string baseUrl = DefaultBaseUrl, TimeSpan? retryDelay = null)
        {
            _baseUrl = baseUrl.TrimEnd('/');
            _retryDelay = retryDelay ?? TimeSpan.FromSeconds(1);
        }

        public async Task<TaxPortalCaptchaResult> InitSessionAsync(TaxPortalSession session, CancellationToken ct = default)
        {
            await session.Gate.WaitAsync(ct);
            try
            {
                string loginUrl = $"{_baseUrl}/tthc/login";
                using var req = new HttpRequestMessage(HttpMethod.Get, loginUrl);
                req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,image/avif,image/webp,*/*;q=0.8");
                req.Headers.TryAddWithoutValidation("Referer", loginUrl);
                req.Headers.TryAddWithoutValidation("User-Agent", BrowserUa);

                using var res = await session.Http.SendAsync(req, ct);
                string html = await res.Content.ReadAsStringAsync(ct);
                session.CsrfToken = TaxPortalHtmlParser.ExtractMetaContent(html, "csrf-token") ?? "";
                SyncXsrfFromCookies(session);

                string captcha = await FetchCaptchaCoreAsync(session, refreshVariant: false, ct);
                return new TaxPortalCaptchaResult
                {
                    Success = !string.IsNullOrWhiteSpace(captcha),
                    SessionId = session.SessionId,
                    Portal = TaxPortalKindConstants.DichVuCong,
                    CaptchaBase64 = captcha,
                    Message = string.IsNullOrWhiteSpace(captcha) ? "Không lấy được captcha từ cổng Dịch vụ công." : ""
                };
            }
            catch (Exception ex)
            {
                return new TaxPortalCaptchaResult
                {
                    Success = false,
                    SessionId = session.SessionId,
                    Portal = TaxPortalKindConstants.DichVuCong,
                    Message = ex.Message
                };
            }
            finally { session.Gate.Release(); }
        }

        public async Task<TaxPortalCaptchaResult> RefreshCaptchaAsync(TaxPortalSession session, CancellationToken ct = default)
        {
            await session.Gate.WaitAsync(ct);
            try
            {
                string captcha = await FetchCaptchaCoreAsync(session, refreshVariant: true, ct);
                return new TaxPortalCaptchaResult
                {
                    Success = !string.IsNullOrWhiteSpace(captcha),
                    SessionId = session.SessionId,
                    Portal = TaxPortalKindConstants.DichVuCong,
                    CaptchaBase64 = captcha,
                    Message = string.IsNullOrWhiteSpace(captcha) ? "Không làm mới được captcha Dịch vụ công." : ""
                };
            }
            finally { session.Gate.Release(); }
        }

        public async Task<TaxPortalLoginResult> LoginAsync(
            TaxPortalSession session,
            string username,
            string password,
            string doiTuong,
            string captcha,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password) || string.IsNullOrWhiteSpace(captcha))
            {
                return new TaxPortalLoginResult
                {
                    Success = false,
                    SessionId = session.SessionId,
                    Portal = TaxPortalKindConstants.DichVuCong,
                    Message = "Thiếu thông tin tài khoản hoặc mã captcha."
                };
            }

            await session.Gate.WaitAsync(ct);
            try
            {
                string targetType = string.Equals(doiTuong?.Trim(), "CN", StringComparison.OrdinalIgnoreCase) ? "CN" : "DN";
                string encodedPwd = Convert.ToBase64String(Encoding.UTF8.GetBytes(password));
                var form = new Dictionary<string, string>
                {
                    ["tenDN"] = username.Trim(),
                    ["matKhau"] = encodedPwd,
                    ["doiTuong"] = targetType,
                    ["captcha"] = captcha.Trim()
                };

                using var req = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/tthc/loginLDAP");
                req.Content = new FormUrlEncodedContent(form);
                req.Headers.TryAddWithoutValidation("User-Agent", BrowserUa);
                req.Headers.TryAddWithoutValidation("Accept", "*/*");
                req.Headers.TryAddWithoutValidation("Origin", _baseUrl);
                req.Headers.TryAddWithoutValidation("Referer", $"{_baseUrl}/tthc/login");
                req.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
                if (!string.IsNullOrWhiteSpace(session.CsrfToken))
                    req.Headers.TryAddWithoutValidation("X-XSRF-TOKEN", session.CsrfToken);

                using var res = await session.Http.SendAsync(req, ct);
                SyncXsrfFromCookies(session);
                string body = await res.Content.ReadAsStringAsync(ct);

                if (TryReadStatusResponse(body, out string status, out string desc) && (status == "401" || status == "999"))
                {
                    bool captchaWrong = desc.Contains("captcha", StringComparison.OrdinalIgnoreCase);
                    return new TaxPortalLoginResult
                    {
                        Success = false,
                        SessionId = session.SessionId,
                        Portal = TaxPortalKindConstants.DichVuCong,
                        CaptchaWrong = captchaWrong,
                        Message = string.IsNullOrWhiteSpace(desc) ? "Đăng nhập Dịch vụ công thất bại." : desc
                    };
                }

                if ((int)res.StatusCode >= 200 && (int)res.StatusCode < 400)
                {
                    session.IsAuthenticated = true;
                    session.Username = username.Trim();
                    session.AccountType = targetType;
                    return new TaxPortalLoginResult
                    {
                        Success = true,
                        SessionId = session.SessionId,
                        Portal = TaxPortalKindConstants.DichVuCong,
                        Message = "Đăng nhập thành công"
                    };
                }

                return new TaxPortalLoginResult
                {
                    Success = false,
                    SessionId = session.SessionId,
                    Portal = TaxPortalKindConstants.DichVuCong,
                    Message = $"Đăng nhập thất bại (HTTP {(int)res.StatusCode})."
                };
            }
            catch (Exception ex)
            {
                return new TaxPortalLoginResult
                {
                    Success = false,
                    SessionId = session.SessionId,
                    Portal = TaxPortalKindConstants.DichVuCong,
                    Message = $"Đăng nhập thất bại: {ex.Message}"
                };
            }
            finally { session.Gate.Release(); }
        }

        public async Task<(List<ToKhaiMainEntity> Items, List<string> Warnings, bool HasError)> FetchDeclarationsAsync(
            TaxPortalSession session,
            string userName,
            string doiTuong,
            DateTime from,
            DateTime to,
            string storageDir,
            Action<TaxSyncProgressInfo>? progress = null,
            Func<ToKhaiMainEntity, Task>? onItemFetched = null,
            CancellationToken ct = default)
        {
            var collected = new List<ToKhaiMainEntity>();
            var warnings = new List<string>();
            bool hasError = false;
            string targetType = string.Equals(doiTuong?.Trim(), "CN", StringComparison.OrdinalIgnoreCase) ? "CN" : "DN";
            string toKhaiDir = Path.Combine(storageDir, "to-khai");
            Directory.CreateDirectory(toKhaiDir);

            var slices = TaxPortalHtmlParser.SplitByMonth(from, to);
            int processedCount = 0;
            int totalKnown = 0;

            foreach (var (sliceFrom, sliceTo) in slices)
            {
                ct.ThrowIfCancellationRequested();
                string tuNgay = sliceFrom.ToString("dd/MM/yyyy");
                string denNgay = sliceTo.ToString("dd/MM/yyyy");

                // 1) TTHC search (/tthc/ho-so/search)
                for (int page = 1; ; page++)
                {
                    var (rows, err) = await FetchSearchPageAsync(session, page, tuNgay, denNgay, ct);
                    if (err)
                    {
                        hasError = true;
                        warnings.Add($"Lỗi đọc /tthc/ho-so/search kỳ {tuNgay} - {denNgay} trang {page}.");
                        break;
                    }
                    if (rows.Count == 0) break;

                    totalKnown += rows.Count;
                    progress?.Invoke(new TaxSyncProgressInfo
                    {
                        TotalItems = totalKnown,
                        ProcessedItems = processedCount,
                        Message = $"Dịch vụ công ({tuNgay}..{denNgay}) trang {page}"
                    });

                    foreach (var row in rows)
                    {
                        var entity = await HydrateRowAsync(session, userName, row, isETax: false, toKhaiDir, warnings, ct);
                        collected.Add(entity);
                        if (onItemFetched != null) await onItemFetched(entity);
                        processedCount++;
                        progress?.Invoke(new TaxSyncProgressInfo
                        {
                            TotalItems = totalKnown,
                            ProcessedItems = processedCount,
                            Message = $"Đã xử lý {processedCount}/{totalKnown} tờ khai DVC"
                        });
                    }

                    if (rows.Count < 100) break;
                }

                // 2) Integrated eTax on DVC (/tthc/tchs/thuedientu)
                for (int page = 1; ; page++)
                {
                    var (rows, err) = await FetchEtaxSubPageAsync(session, page, tuNgay, denNgay, targetType, ct);
                    if (err)
                    {
                        hasError = true;
                        warnings.Add($"Lỗi đọc /tthc/tchs/thuedientu kỳ {tuNgay} - {denNgay} trang {page}.");
                        break;
                    }
                    if (rows.Count == 0) break;

                    totalKnown += rows.Count;
                    progress?.Invoke(new TaxSyncProgressInfo
                    {
                        TotalItems = totalKnown,
                        ProcessedItems = processedCount,
                        Message = $"DVC Thuế điện tử ({tuNgay}..{denNgay}) trang {page}"
                    });

                    foreach (var row in rows)
                    {
                        var entity = await HydrateRowAsync(session, userName, row, isETax: true, toKhaiDir, warnings, ct);
                        collected.Add(entity);
                        if (onItemFetched != null) await onItemFetched(entity);
                        processedCount++;
                        progress?.Invoke(new TaxSyncProgressInfo
                        {
                            TotalItems = totalKnown,
                            ProcessedItems = processedCount,
                            Message = $"Đã xử lý {processedCount}/{totalKnown} tờ khai DVC"
                        });
                    }

                    if (rows.Count < 100) break;
                }
            }

            return (collected, warnings, hasError);
        }

        private async Task<string> FetchCaptchaCoreAsync(TaxPortalSession session, bool refreshVariant, CancellationToken ct)
        {
            long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string url = refreshVariant
                ? $"{_baseUrl}/tthc/login/getCaptcha?d={ts}"
                : $"{_baseUrl}/tthc/login/getCaptcha?{ts}";

            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", BrowserUa);
            req.Headers.TryAddWithoutValidation("Accept", "image/avif,image/webp,image/apng,image/*,*/*;q=0.8");
            req.Headers.TryAddWithoutValidation("Referer", $"{_baseUrl}/tthc/login");

            using var res = await session.Http.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode) return "";
            SyncXsrfFromCookies(session);
            byte[] bytes = await res.Content.ReadAsByteArrayAsync(ct);
            return bytes.Length == 0 ? "" : $"data:image/jpeg;base64,{Convert.ToBase64String(bytes)}";
        }

        private async Task<(List<ParsedToKhaiHtmlRow> Rows, bool Error)> FetchSearchPageAsync(
            TaxPortalSession session, int page, string tuNgay, string denNgay, CancellationToken ct)
        {
            try
            {
                string url = $"{_baseUrl}/tthc/ho-so/search?maNghiepVu=&maTTHC=&maToKhai=&maHoSo=" +
                             $"&tuNgay={Uri.EscapeDataString(tuNgay)}&denNgay={Uri.EscapeDataString(denNgay)}" +
                             $"&page={page}&size=100";

                string html = await ExecuteWithRetryAsync(async () =>
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    req.Headers.TryAddWithoutValidation("User-Agent", BrowserUa);
                    req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
                    req.Headers.TryAddWithoutValidation("Referer", $"{_baseUrl}/tthc/ho-so/search");

                    using var res = await session.Http.SendAsync(req, ct);
                    SyncXsrfFromCookies(session);
                    return await ReadAuthenticatedResponseAsync(res, ct);
                }, ct);

                if (TaxPortalHtmlParser.IsDichVuCongEmptyPlaceholder(html))
                    return (new List<ParsedToKhaiHtmlRow>(), true);

                return (TaxPortalHtmlParser.ParseDichVuCongTable(html, isETax: false), false);
            }
            catch (TaxPortalExpiredException) { throw; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch
            {
                return (new List<ParsedToKhaiHtmlRow>(), true);
            }
        }

        private async Task<(List<ParsedToKhaiHtmlRow> Rows, bool Error)> FetchEtaxSubPageAsync(
            TaxPortalSession session, int page, string tuNgay, string denNgay, string doiTuong, CancellationToken ct)
        {
            try
            {
                string url = $"{_baseUrl}/tthc/tchs/thuedientu";
                string html = await ExecuteWithRetryAsync(async () =>
                {
                    var pairs = new List<KeyValuePair<string, string>>
                    {
                        new("_csrf", session.CsrfToken),
                        new("page", page.ToString()),
                        new("size", "100"),
                        new("maToKhai_tdt", ""),
                        new("maGiaoDichTthc_tdt", ""),
                        new("tuNgay_tdt", tuNgay),
                        new("denNgay_tdt", denNgay)
                    };
                    if (doiTuong == "CN")
                        pairs.Add(new("loaiToKhai_tdt", "TK"));

                    using var req = new HttpRequestMessage(HttpMethod.Post, url);
                    req.Content = new FormUrlEncodedContent(pairs);
                    req.Headers.TryAddWithoutValidation("User-Agent", BrowserUa);
                    req.Headers.TryAddWithoutValidation("Accept", "text/html-partial");
                    req.Headers.TryAddWithoutValidation("Origin", _baseUrl);
                    req.Headers.TryAddWithoutValidation("Referer", $"{_baseUrl}/tthc/tchs");
                    req.Headers.TryAddWithoutValidation("HX-Request", "true");
                    req.Headers.TryAddWithoutValidation("HX-Target", "bangKetQuaTraCuu_tdt");
                    req.Headers.TryAddWithoutValidation("HX-Current-URL", $"{_baseUrl}/tthc/tchs");
                    if (!string.IsNullOrWhiteSpace(session.CsrfToken))
                        req.Headers.TryAddWithoutValidation("X-XSRF-TOKEN", session.CsrfToken);

                    using var res = await session.Http.SendAsync(req, ct);
                    SyncXsrfFromCookies(session);
                    return await ReadAuthenticatedResponseAsync(res, ct);
                }, ct);

                if (TaxPortalHtmlParser.IsDichVuCongEmptyPlaceholder(html))
                    return (new List<ParsedToKhaiHtmlRow>(), true);

                return (TaxPortalHtmlParser.ParseDichVuCongTable(html, isETax: true), false);
            }
            catch (TaxPortalExpiredException) { throw; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch
            {
                return (new List<ParsedToKhaiHtmlRow>(), true);
            }
        }

        private static async Task<string> ReadAuthenticatedResponseAsync(HttpResponseMessage response, CancellationToken ct)
        {
            if ((int)response.StatusCode is (>= 300 and < 400) or 401)
                throw new TaxPortalExpiredException();
            response.EnsureSuccessStatusCode();
            string body = await response.Content.ReadAsStringAsync(ct);
            if (body.Contains("matKhau", StringComparison.OrdinalIgnoreCase) &&
                body.Contains("tenDN", StringComparison.OrdinalIgnoreCase))
                throw new TaxPortalExpiredException();
            return body;
        }

        private async Task<ToKhaiMainEntity> HydrateRowAsync(
            TaxPortalSession session,
            string userName,
            ParsedToKhaiHtmlRow row,
            bool isETax,
            string toKhaiDir,
            List<string> warnings,
            CancellationToken ct)
        {
            var entity = new ToKhaiMainEntity
            {
                ToKhaiId = string.IsNullOrWhiteSpace(row.Id) ? row.MaGiaoDich : row.Id,
                UserName = userName,
                TenTTHC = row.TenTTHC,
                MaGiaoDich = row.MaGiaoDich,
                ToKhai = row.ToKhai,
                KyTinhThue = row.KyTinhThue,
                LoaiToKhai = row.LoaiToKhai,
                LanNop = row.LanNop,
                LanBoSung = row.LanBoSung,
                NgayNop = TaxPortalHtmlParser.ParseDateTimeFlexible(row.NgayNopText),
                NoiNop = row.NoiNop,
                TrangThai = row.TrangThai,
                Source = ToKhaiSourceConstants.DichVuCong
            };

            if (string.IsNullOrWhiteSpace(row.MaGiaoDich)) return entity;

            // Download main declaration zip & attachments
            try
            {
                var (primaryFile, attachments) = await DownloadHoSoAndAttachmentsAsync(
                    session, row.MaGiaoDich, isETax, toKhaiDir, ct);
                if (!string.IsNullOrWhiteSpace(primaryFile)) entity.FileUrl = primaryFile;
                entity.ToKhaiAttachments = attachments;
            }
            catch (Exception ex) when (ex is not TaxPortalExpiredException && !ct.IsCancellationRequested)
            {
                warnings.Add($"Không tải được hồ sơ {row.MaGiaoDich}: {ex.Message}");
            }

            // Download notifications
            try
            {
                string detailUrl = $"{_baseUrl}/tthc/tchs/files/detail/{Uri.EscapeDataString(row.MaGiaoDich)}?loai={(isETax ? "ETAX" : "")}";
                string detailHtml = await ExecuteWithRetryAsync(async () =>
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, detailUrl);
                    req.Headers.TryAddWithoutValidation("User-Agent", BrowserUa);
                    req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,*/*;q=0.8");
                    req.Headers.TryAddWithoutValidation("Referer", $"{_baseUrl}/tthc/tchs");
                    using var res = await session.Http.SendAsync(req, ct);
                    return await ReadAuthenticatedResponseAsync(res, ct);
                }, ct);

                var notifs = TaxPortalHtmlParser.ParseDichVuCongNotifications(detailHtml);
                string tbDir = Path.Combine(toKhaiDir, "thong-bao");
                Directory.CreateDirectory(tbDir);

                foreach (var tb in notifs)
                {
                    try
                    {
                        tb.FileUrl = await DownloadThongBaoFileAsync(session, tb.SoThongBao, tbDir, ct);
                    }
                    catch (Exception ex) when (ex is not TaxPortalExpiredException && !ct.IsCancellationRequested)
                    {
                        warnings.Add($"Không tải được thông báo {tb.SoThongBao}: {ex.Message}");
                    }
                }

                entity.ThongBao = notifs;
            }
            catch (Exception ex) when (ex is not TaxPortalExpiredException && !ct.IsCancellationRequested)
            {
                warnings.Add($"Không lấy được danh sách thông báo hồ sơ {row.MaGiaoDich}: {ex.Message}");
            }

            return entity;
        }

        private async Task<(string? PrimaryFile, List<ToKhaiAttachmentEntity> Attachments)> DownloadHoSoAndAttachmentsAsync(
            TaxPortalSession session, string maHoSo, bool isETax, string toKhaiDir, CancellationToken ct)
        {
            string downloadUrl = isETax
                ? $"{_baseUrl}/tthc/tchs/downloadhoso-tdt?loaiTraCuu=ETAX"
                : $"{_baseUrl}/tthc/tchs/downloadhoso";
            string referer = $"{_baseUrl}/tthc/tchs/files/detail/{Uri.EscapeDataString(maHoSo)}?loai={(isETax ? "ETAX" : "")}";

            string? primaryFile = null;
            string hoSoJson = await PostJsonWithRetryAsync(session, downloadUrl, referer, new { maHoSo }, ct);
            using (var doc = JsonDocument.Parse(hoSoJson))
            {
                string? b64 = doc.RootElement.TryGetProperty("content", out var cProp) ? cProp.GetString() : null;
                if (!string.IsNullOrWhiteSpace(b64))
                {
                    byte[] zipBytes = Convert.FromBase64String(b64);
                    var extracted = ExtractZipSafely(zipBytes, toKhaiDir);
                    primaryFile = extracted.FirstOrDefault();
                }
            }

            var attachments = new List<ToKhaiAttachmentEntity>();
            try
            {
                string listJson = await PostJsonWithRetryAsync(
                    session, $"{_baseUrl}/tthc/tchs/data-tai-lieu-dkem", referer, new { maHso = maHoSo }, ct);
                using var listDoc = JsonDocument.Parse(listJson);
                if (listDoc.RootElement.TryGetProperty("data", out var dataArr) && dataArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in dataArr.EnumerateArray())
                    {
                        string maTep = GetJsonString(item, "maTep");
                        string maGdich = GetJsonString(item, "maGdich");
                        string ecmId = GetJsonString(item, "ecmId");
                        string tenTepMeta = GetJsonString(item, "tenTep");
                        string dinhDangMeta = GetJsonString(item, "dinhDangTep");

                        string dlJson = await PostJsonWithRetryAsync(
                            session,
                            $"{_baseUrl}/tthc/tchs/download-tai-lieu-dkem",
                            referer,
                            new { maHso = maHoSo, idGiaoDichTthcFile = maTep, maGdich },
                            ct);

                        using var dlDoc = JsonDocument.Parse(dlJson);
                        if (!dlDoc.RootElement.TryGetProperty("data", out var fileData) || fileData.ValueKind != JsonValueKind.Object)
                            continue;

                        string tenTep = GetJsonString(fileData, "tenTep");
                        if (string.IsNullOrWhiteSpace(tenTep)) tenTep = tenTepMeta;
                        string dinhDang = GetJsonString(fileData, "dinhDangTep");
                        if (string.IsNullOrWhiteSpace(dinhDang)) dinhDang = dinhDangMeta;
                        string noiDung = GetJsonString(fileData, "noiDungTep");
                        if (string.IsNullOrWhiteSpace(noiDung)) continue;

                        string safeName = SanitizeFileName($"{tenTep}.{dinhDang.TrimStart('.')}");
                        string dest = Path.Combine(toKhaiDir, safeName);
                        await File.WriteAllBytesAsync(dest, Convert.FromBase64String(noiDung), ct);

                        attachments.Add(new ToKhaiAttachmentEntity
                        {
                            Id = Guid.NewGuid().ToString(),
                            FileUrl = dest,
                            MaTep = maTep,
                            MaHso = maHoSo,
                            TenTep = tenTep,
                            DinhDangTep = dinhDang,
                            NoiDungTep = "",
                            EcmId = ecmId
                        });
                    }
                }
            }
            catch (Exception ex) when (ex is not TaxPortalExpiredException && !ct.IsCancellationRequested)
            {
                // Attachments are optional per FDI behavior
            }

            return (primaryFile, attachments);
        }

        private async Task<string> DownloadThongBaoFileAsync(
            TaxPortalSession session, string idTbao, string tbDir, CancellationToken ct)
        {
            string json = await PostJsonWithRetryAsync(
                session,
                $"{_baseUrl}/tthc/tchs/downloadthongbao",
                $"{_baseUrl}/tthc/tchs",
                new { idTbao, loaiTBao = "" },
                ct);

            using var doc = JsonDocument.Parse(json);
            string b64 = GetJsonString(doc.RootElement, "content");
            if (string.IsNullOrWhiteSpace(b64))
                throw new InvalidOperationException("Không có content trong response downloadthongbao.");

            string fileName = GetJsonString(doc.RootElement, "fileName");
            string fileType = GetJsonString(doc.RootElement, "fileType");
            if (string.IsNullOrWhiteSpace(fileName))
                fileName = string.IsNullOrWhiteSpace(fileType) ? idTbao : $"{idTbao}.{fileType.TrimStart('.')}";

            string safePath = Path.Combine(tbDir, SanitizeFileName(fileName));
            await File.WriteAllBytesAsync(safePath, Convert.FromBase64String(b64), ct);
            return safePath;
        }

        private async Task<string> PostJsonWithRetryAsync(
            TaxPortalSession session, string url, string referer, object payload, CancellationToken ct)
        {
            string jsonBody = JsonSerializer.Serialize(payload);
            return await ExecuteWithRetryAsync(async () =>
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, url);
                req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
                req.Headers.TryAddWithoutValidation("User-Agent", BrowserUa);
                req.Headers.TryAddWithoutValidation("Accept", "*/*");
                req.Headers.TryAddWithoutValidation("Origin", _baseUrl);
                req.Headers.TryAddWithoutValidation("Referer", referer);
                req.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
                if (!string.IsNullOrWhiteSpace(session.CsrfToken))
                    req.Headers.TryAddWithoutValidation("X-XSRF-TOKEN", session.CsrfToken);

                using var res = await session.Http.SendAsync(req, ct);
                SyncXsrfFromCookies(session);
                return await ReadAuthenticatedResponseAsync(res, ct);
            }, ct);
        }

        private async Task<T> ExecuteWithRetryAsync<T>(Func<Task<T>> action, CancellationToken ct)
        {
            Exception? last = null;
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                try { return await action(); }
                catch (Exception ex) when (attempt < 3 && ex is not TaxPortalExpiredException && !ct.IsCancellationRequested)
                {
                    last = ex;
                    if (_retryDelay > TimeSpan.Zero)
                        await Task.Delay(TimeSpan.FromMilliseconds(_retryDelay.TotalMilliseconds * attempt), ct);
                }
            }
            return await action();
        }

        internal static List<string> ExtractZipSafely(byte[] zipBytes, string targetDir)
        {
            var extracted = new List<string>();
            string root = Path.GetFullPath(targetDir);
            Directory.CreateDirectory(root);

            using var ms = new MemoryStream(zipBytes);
            using var archive = new ZipArchive(ms, ZipArchiveMode.Read);
            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue; // directory entry
                string relative = entry.FullName.Replace('\\', '/').TrimStart('/');
                string destPath = Path.GetFullPath(Path.Combine(root, relative));
                if (!destPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                    !destPath.Equals(root, StringComparison.OrdinalIgnoreCase))
                    continue; // prevent zip-slip

                Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                entry.ExtractToFile(destPath, overwrite: true);
                extracted.Add(destPath);
            }

            return extracted;
        }

        public static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "file.bin";
            var invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(name.Length);
            foreach (char c in name.Trim())
                sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
            return sb.ToString();
        }

        private void SyncXsrfFromCookies(TaxPortalSession session)
        {
            try
            {
                var uri = new Uri(_baseUrl);
                var xsrf = session.Cookies.GetCookies(uri)
                    .Cast<System.Net.Cookie>()
                    .FirstOrDefault(c => c.Name.Equals("XSRF-TOKEN", StringComparison.OrdinalIgnoreCase));
                if (xsrf != null && !string.IsNullOrWhiteSpace(xsrf.Value))
                    session.CsrfToken = Uri.UnescapeDataString(xsrf.Value);
            }
            catch { }
        }

        private static bool TryReadStatusResponse(string body, out string status, out string desc)
        {
            status = "";
            desc = "";
            if (string.IsNullOrWhiteSpace(body) || !body.TrimStart().StartsWith('{')) return false;
            try
            {
                using var doc = JsonDocument.Parse(body);
                status = GetJsonString(doc.RootElement, "status");
                desc = GetJsonString(doc.RootElement, "desc");
                return !string.IsNullOrEmpty(status);
            }
            catch { return false; }
        }

        private static string GetJsonString(JsonElement el, string prop)
        {
            if (!el.TryGetProperty(prop, out var val)) return "";
            return val.ValueKind switch
            {
                JsonValueKind.String => val.GetString() ?? "",
                JsonValueKind.Number => val.GetRawText(),
                _ => ""
            };
        }
    }
}
