using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services
{
    public sealed class ThueDienTuPortalClient
    {
        public const string DefaultEnterpriseBaseUrl = "https://thuedientu.gdt.gov.vn";
        public const string DefaultPersonalBaseUrl = "https://canhan.gdt.gov.vn";
        private const string BrowserUa = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/144.0.0.0 Safari/537.36";

        private readonly string _enterpriseBaseUrl;
        private readonly string _personalBaseUrl;
        private readonly TimeSpan _downloadRetryDelay;
        private readonly TimeSpan _throttleDelay;

        public ThueDienTuPortalClient(
            string enterpriseBaseUrl = DefaultEnterpriseBaseUrl,
            string personalBaseUrl = DefaultPersonalBaseUrl,
            TimeSpan? downloadRetryDelay = null,
            TimeSpan? throttleDelay = null)
        {
            _enterpriseBaseUrl = enterpriseBaseUrl.TrimEnd('/');
            _personalBaseUrl = personalBaseUrl.TrimEnd('/');
            _downloadRetryDelay = downloadRetryDelay ?? TimeSpan.FromSeconds(3);
            _throttleDelay = throttleDelay ?? TimeSpan.FromMilliseconds(500);
        }

        // ==================== ENTERPRISE (thuedientu.gdt.gov.vn) ====================

        public async Task<TaxPortalCaptchaResult> InitEnterpriseAsync(TaxPortalSession session, CancellationToken ct = default)
        {
            await session.Gate.WaitAsync(ct);
            try
            {
                string establishUrl = $"{_enterpriseBaseUrl}/etaxnnt/EstablishSession?&fromOpName=corpJumpProc&fromStateName=initial&fromEventName=start&toOpName=corpIndexProc";
                using var req = new HttpRequestMessage(HttpMethod.Get, establishUrl);
                req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
                req.Headers.TryAddWithoutValidation("User-Agent", BrowserUa);

                using var res = await session.Http.SendAsync(req, ct);
                session.RefreshJSessionDseId(new Uri(_enterpriseBaseUrl));
                if (string.IsNullOrWhiteSpace(session.DseSessionId))
                {
                    return new TaxPortalCaptchaResult
                    {
                        Success = false,
                        SessionId = session.SessionId,
                        Portal = TaxPortalKindConstants.ThueDienTu,
                        Message = "Không khởi tạo được phiên JSESSIONID trên Thuế điện tử."
                    };
                }

                string captcha = await FetchEnterpriseCaptchaCoreAsync(session, ct);
                return new TaxPortalCaptchaResult
                {
                    Success = !string.IsNullOrWhiteSpace(captcha),
                    SessionId = session.SessionId,
                    Portal = TaxPortalKindConstants.ThueDienTu,
                    CaptchaBase64 = captcha,
                    Message = string.IsNullOrWhiteSpace(captcha) ? "Không lấy được captcha từ Thuế điện tử." : ""
                };
            }
            catch (Exception ex)
            {
                return new TaxPortalCaptchaResult
                {
                    Success = false,
                    SessionId = session.SessionId,
                    Portal = TaxPortalKindConstants.ThueDienTu,
                    Message = ex.Message
                };
            }
            finally { session.Gate.Release(); }
        }

        public async Task<TaxPortalCaptchaResult> RefreshEnterpriseCaptchaAsync(TaxPortalSession session, CancellationToken ct = default)
        {
            await session.Gate.WaitAsync(ct);
            try
            {
                string captcha = await FetchEnterpriseCaptchaCoreAsync(session, ct);
                return new TaxPortalCaptchaResult
                {
                    Success = !string.IsNullOrWhiteSpace(captcha),
                    SessionId = session.SessionId,
                    Portal = TaxPortalKindConstants.ThueDienTu,
                    CaptchaBase64 = captcha,
                    Message = string.IsNullOrWhiteSpace(captcha) ? "Không làm mới được captcha Thuế điện tử." : ""
                };
            }
            finally { session.Gate.Release(); }
        }

        public async Task<TaxPortalLoginResult> LoginEnterpriseAsync(
            TaxPortalSession session,
            string username,
            string password,
            string verifyCode,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password) || string.IsNullOrWhiteSpace(verifyCode))
            {
                return new TaxPortalLoginResult
                {
                    Success = false,
                    SessionId = session.SessionId,
                    Portal = TaxPortalKindConstants.ThueDienTu,
                    Message = "Thiếu tên đăng nhập, mật khẩu hoặc mã xác thực."
                };
            }

            await session.Gate.WaitAsync(ct);
            try
            {
                session.RefreshJSessionDseId(new Uri(_enterpriseBaseUrl));
                if (string.IsNullOrWhiteSpace(session.DseSessionId))
                {
                    return new TaxPortalLoginResult
                    {
                        Success = false,
                        SessionId = session.SessionId,
                        Portal = TaxPortalKindConstants.ThueDienTu,
                        Message = "Phiên làm việc chưa được khởi tạo (thiếu JSESSIONID)."
                    };
                }

                var form = new Dictionary<string, string>
                {
                    ["dse_sessionId"] = session.DseSessionId,
                    ["dse_applicationId"] = "-1",
                    ["dse_pageId"] = "6",
                    ["dse_operationName"] = "corpUserLoginProc",
                    ["dse_errorPage"] = "error_page.jsp",
                    ["dse_processorState"] = "initial",
                    ["dse_nextEventName"] = "start",
                    ["showVerifyCode"] = "show",
                    ["isEtaxtmdt"] = "",
                    ["_userName"] = username.Trim(),
                    ["_password"] = password,
                    ["login_type"] = "01",
                    ["_verifyCode"] = verifyCode.Trim()
                };

                string requestUrl = $"{_enterpriseBaseUrl}/etaxnnt/Request";
                using var req = new HttpRequestMessage(HttpMethod.Post, requestUrl);
                req.Content = new FormUrlEncodedContent(form);
                req.Headers.TryAddWithoutValidation("User-Agent", BrowserUa);
                req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
                req.Headers.TryAddWithoutValidation("Origin", _enterpriseBaseUrl);
                req.Headers.TryAddWithoutValidation("Referer", requestUrl);

                using var res = await session.Http.SendAsync(req, ct);
                session.RefreshJSessionDseId(new Uri(_enterpriseBaseUrl));
                string body = await res.Content.ReadAsStringAsync(ct);

                if (TaxPortalHtmlParser.IsThueDienTuWafBlocked(body))
                {
                    return new TaxPortalLoginResult
                    {
                        Success = false,
                        SessionId = session.SessionId,
                        Portal = TaxPortalKindConstants.ThueDienTu,
                        IsWafBlocked = true,
                        Message = "Thuế điện tử đã giới hạn lượt truy cập (WAF). Vui lòng đợi 15 đến 30 phút rồi thử lại hoặc đăng nhập trực tiếp trên trình duyệt."
                    };
                }

                if (body.Contains("Mã xác thực không chính xác", StringComparison.OrdinalIgnoreCase))
                {
                    return new TaxPortalLoginResult
                    {
                        Success = false,
                        SessionId = session.SessionId,
                        Portal = TaxPortalKindConstants.ThueDienTu,
                        CaptchaWrong = true,
                        Message = "Mã xác thực không chính xác"
                    };
                }

                if (body.Contains("Tên đăng nhập hoặc mật khẩu của bạn không chính xác", StringComparison.OrdinalIgnoreCase))
                {
                    return new TaxPortalLoginResult
                    {
                        Success = false,
                        SessionId = session.SessionId,
                        Portal = TaxPortalKindConstants.ThueDienTu,
                        Message = "Tên đăng nhập hoặc mật khẩu của bạn không chính xác!"
                    };
                }

                if (body.Contains("dse_processorState\" value=\"corpUserCheckExpiredPwd\"", StringComparison.OrdinalIgnoreCase))
                {
                    return new TaxPortalLoginResult
                    {
                        Success = false,
                        SessionId = session.SessionId,
                        Portal = TaxPortalKindConstants.ThueDienTu,
                        ExpiredPassword = true,
                        Message = "Trang Thuế điện tử yêu cầu đổi mật khẩu mới!"
                    };
                }

                if (body.Contains("Hệ thống đang thực hiện kiểm tra bản cập nhật. Vui lòng chờ trong giây lát.", StringComparison.OrdinalIgnoreCase)
                    || (int)res.StatusCode == 302)
                {
                    session.IsAuthenticated = true;
                    session.Username = username.Trim();
                    session.AccountType = "DN";
                    return new TaxPortalLoginResult
                    {
                        Success = true,
                        SessionId = session.SessionId,
                        Portal = TaxPortalKindConstants.ThueDienTu,
                        Message = "Đăng nhập thành công"
                    };
                }

                return new TaxPortalLoginResult
                {
                    Success = false,
                    SessionId = session.SessionId,
                    Portal = TaxPortalKindConstants.ThueDienTu,
                    Message = "Đăng nhập Thuế điện tử thất bại."
                };
            }
            catch (Exception ex)
            {
                return new TaxPortalLoginResult
                {
                    Success = false,
                    SessionId = session.SessionId,
                    Portal = TaxPortalKindConstants.ThueDienTu,
                    Message = ex.Message
                };
            }
            finally { session.Gate.Release(); }
        }

        public async Task<(List<ToKhaiMainEntity> Items, List<string> Warnings, bool HasError)> FetchEnterpriseDeclarationsAsync(
            TaxPortalSession session,
            string userName,
            DateTime from,
            DateTime to,
            string storageDir,
            Action<TaxSyncProgressInfo>? progress = null,
            Func<ToKhaiMainEntity, Task>? onItemFetched = null,
            CancellationToken ct = default)
        {
            var collected = new List<ToKhaiMainEntity>();
            var warnings = new List<string>();
            string toKhaiDir = Path.Combine(storageDir, "to-khai");
            string thongBaoDir = Path.Combine(toKhaiDir, "thong-bao");
            Directory.CreateDirectory(toKhaiDir);
            Directory.CreateDirectory(thongBaoDir);

            string? processorId = await GetEnterpriseProcessorIdAsync(session, "traCuuToKhaiProc", ct);
            if (string.IsNullOrWhiteSpace(processorId))
            {
                warnings.Add("Không lấy được dse_processorId cho traCuuToKhaiProc (phiên hết hạn hoặc chưa đăng nhập).");
                return (collected, warnings, true);
            }

            string fromStr = from.ToString("dd/MM/yyyy");
            string toStr = to.ToString("dd/MM/yyyy");
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int totalKnown = 0;
            int processed = 0;
            bool hasError = false;

            for (int page = 1; ; page++)
            {
                ct.ThrowIfCancellationRequested();
                var form = new Dictionary<string, string>
                {
                    ["dse_sessionId"] = session.DseSessionId,
                    ["dse_applicationId"] = "-1",
                    ["dse_operationName"] = "traCuuToKhaiProc",
                    ["dse_pageId"] = "14",
                    ["dse_processorState"] = "viewTraCuuTkhai",
                    ["dse_processorId"] = processorId,
                    ["dse_errorPage"] = "error_page.jsp",
                    ["dse_nextEventName"] = "query",
                    ["pn"] = page.ToString(),
                    ["maTKhai"] = "00",
                    ["tenTKhai"] = "",
                    ["kieuKy"] = "",
                    ["ma_gd"] = "",
                    ["qryFromDate"] = fromStr,
                    ["qryToDate"] = toStr
                };

                string html = await PostFormAsync(session, $"{_enterpriseBaseUrl}/etaxnnt/Request", form, ct);
                if (TaxPortalHtmlParser.IsThueDienTuSystemOrSessionError(html))
                {
                    hasError = true;
                    warnings.Add($"Lỗi hệ thống hoặc hết phiên khi tra cứu tờ khai trang {page}.");
                    break;
                }

                var (_, _, rows) = TaxPortalHtmlParser.ParseThueDienTuToKhaiTable(html);
                if (rows.Count == 0) break;

                var fresh = rows.Where(r => seenIds.Add(r.MaGiaoDich)).ToList();
                if (fresh.Count == 0) break;

                totalKnown += fresh.Count;
                progress?.Invoke(new TaxSyncProgressInfo
                {
                    TotalItems = totalKnown,
                    ProcessedItems = processed,
                    Message = $"Thuế điện tử trang {page}: {fresh.Count} tờ khai"
                });

                foreach (var row in fresh)
                {
                    string fileUrl = "";
                    foreach (var act in row.Actions)
                    {
                        string dlUrl = BuildEnterpriseToKhaiUrl(session.DseSessionId, processorId, act.Name, act.Id);
                        if (string.IsNullOrEmpty(dlUrl)) continue;
                        string? saved = await DownloadWithSystemErrorRetryAsync(session, dlUrl, act.Id, act.Extension, toKhaiDir, ct);
                        if (string.IsNullOrEmpty(fileUrl) && !string.IsNullOrEmpty(saved))
                            fileUrl = saved;
                        await ThrottleAsync(ct);
                    }

                    var (tbRows, tbErr) = await FetchEnterpriseNotificationsAsync(
                        session, processorId, row.MaGiaoDich, thongBaoDir, ct);
                    if (tbErr)
                    {
                        hasError = true;
                        warnings.Add($"Lỗi lấy thông báo tờ khai {row.MaGiaoDich}.");
                    }

                    var entity = new ToKhaiMainEntity
                    {
                        ToKhaiId = string.IsNullOrWhiteSpace(row.Id) ? row.MaGiaoDich : row.Id,
                        UserName = userName,
                        TenTTHC = "",
                        MaGiaoDich = row.MaGiaoDich,
                        ToKhai = row.ToKhai,
                        KyTinhThue = row.KyTinhThue,
                        LoaiToKhai = row.LoaiToKhai,
                        LanNop = row.LanNop,
                        LanBoSung = row.LanBoSung,
                        NgayNop = TaxPortalHtmlParser.ParseDateTimeFlexible(row.NgayNopText),
                        NoiNop = row.NoiNop,
                        TrangThai = row.TrangThai,
                        FileUrl = fileUrl,
                        Source = ToKhaiSourceConstants.ThueDienTu,
                        ThongBao = tbRows
                    };

                    collected.Add(entity);
                    processed++;
                    progress?.Invoke(new TaxSyncProgressInfo
                    {
                        TotalItems = totalKnown,
                        ProcessedItems = processed,
                        Message = $"Đã tải {processed}/{totalKnown} tờ khai TĐT"
                    });
                }

                if (rows.Count < 10) break;
            }

            // Special XML regeneration for 05/QTT-TNCN TT80/2021 (FDI cPe flow)
            var qttGroups = collected
                .Where(x => x.ToKhai == "05/QTT-TNCN-TỜ KHAI QUYẾT TOÁN THUẾ THU NHẬP CÁ NHÂN (TT80/2021)")
                .GroupBy(x => x.KyTinhThue)
                .ToList();
            foreach (var grp in qttGroups)
            {
                try
                {
                    string fileName = $"{grp.First().ToKhaiId}.xml";
                    string? generatedPath = await TryGenerate05QttXmlAsync(session, grp.Key, toKhaiDir, fileName, ct);
                    if (!string.IsNullOrWhiteSpace(generatedPath))
                    {
                        foreach (var tk in grp) tk.FileUrl = generatedPath;
                    }
                    await ThrottleAsync(ct);
                }
                catch (Exception ex) when (ex is not TaxPortalExpiredException && !ct.IsCancellationRequested)
                {
                    warnings.Add($"Không tạo lại được XML 05/QTT-TNCN kỳ {grp.Key}: {ex.Message}");
                }
            }

            if (onItemFetched != null)
            {
                foreach (var entity in collected)
                    await onItemFetched(entity);
            }

            return (collected, warnings, hasError);
        }

        public async Task<(List<GiayNopTienEntity> Items, List<string> Warnings, bool HasError)> FetchPaymentVouchersAsync(
            TaxPortalSession session,
            string userName,
            DateTime from,
            DateTime to,
            string storageDir,
            Action<TaxSyncProgressInfo>? progress = null,
            Func<GiayNopTienEntity, Task>? onItemFetched = null,
            CancellationToken ct = default)
        {
            var collected = new Dictionary<string, GiayNopTienEntity>(StringComparer.OrdinalIgnoreCase);
            var warnings = new List<string>();
            string gntDir = Path.Combine(storageDir, "giay-nop-tien");
            Directory.CreateDirectory(gntDir);

            string? processorId = await GetEnterpriseProcessorIdAsync(session, "corpQueryTaxProc", ct);
            if (string.IsNullOrWhiteSpace(processorId))
            {
                warnings.Add("Không lấy được dse_processorId cho corpQueryTaxProc.");
                return (new List<GiayNopTienEntity>(), warnings, true);
            }

            string fromStr = from.ToString("dd/MM/yyyy");
            string toStr = to.ToString("dd/MM/yyyy");
            int totalPages = 1;
            int processed = 0;

            for (int page = 1; page <= totalPages; page++)
            {
                ct.ThrowIfCancellationRequested();
                var baseForm = BuildGntQueryForm(session.DseSessionId, processorId, page, fromStr, toStr);
                string referer = $"{_enterpriseBaseUrl}/etaxnnt/Request?dse_sessionId={Uri.EscapeDataString(session.DseSessionId)}&dse_applicationId=-1&dse_pageId=11&dse_operationName=corpQueryTaxProc&dse_processorState=initial&dse_nextEventName=start";
                string html = await PostFormAsync(session, $"{_enterpriseBaseUrl}/etaxnnt/Request", baseForm, ct, referer);

                if (TaxPortalHtmlParser.IsThueDienTuSystemOrSessionError(html))
                {
                    warnings.Add($"Lỗi tra cứu giấy nộp tiền trang {page}.");
                    return (collected.Values.ToList(), warnings, true);
                }

                var (_, _, parsedPages, rows) = TaxPortalHtmlParser.ParseThueDienTuGiayNopTienTable(html);
                if (page == 1 && parsedPages > 1) totalPages = parsedPages;

                foreach (var row in rows)
                {
                    string key = $"{row.MaGiaoDich}::{row.SoGnt}";
                    if (collected.ContainsKey(key)) continue;

                    string filePath = Path.Combine(gntDir, $"{DichVuCongPortalClient.SanitizeFileName(row.MaGiaoDich)}.xml");
                    if (!string.IsNullOrWhiteSpace(row.CtuId))
                    {
                        try
                        {
                            var dlForm = new Dictionary<string, string>(baseForm)
                            {
                                ["dse_nextEventName"] = "download",
                                ["ctuId"] = row.CtuId
                            };
                            byte[] xmlBytes = await PostFormBytesAsync(session, $"{_enterpriseBaseUrl}/etaxnnt/Request", dlForm, ct);
                            await File.WriteAllBytesAsync(filePath, xmlBytes, ct);
                            await ThrottleAsync(ct);
                        }
                        catch (Exception ex) when (ex is not TaxPortalExpiredException && !ct.IsCancellationRequested)
                        {
                            warnings.Add($"Không tải được XML GNT {row.MaGiaoDich}: {ex.Message}");
                            filePath = "";
                        }
                    }
                    else
                    {
                        filePath = "";
                    }

                    var entity = new GiayNopTienEntity
                    {
                        UserName = userName,
                        MaGiaoDich = row.MaGiaoDich,
                        MaGiaoDichDs = row.MaGiaoDichDs,
                        LanNop = row.LanNop,
                        SoGnt = row.SoGnt,
                        SoTien = row.SoTien,
                        LoaiTien = row.LoaiTien,
                        TrangThai = row.TrangThai,
                        SoChungTu = row.SoChungTu,
                        NgayLapGNT = TaxPortalHtmlParser.ParseDateTimeFlexible(row.NgayLapGntText),
                        NgayGuiGNT = row.NgayGuiGNT,
                        NgayNopThue = row.NgayNopThue,
                        NgayNopDsChiTiet = row.NgayNopDsChiTiet,
                        HinhThucNop = row.HinhThucNop,
                        NganHang = row.NganHang,
                        TaiKhoanNganHang = row.TaiKhoanNganHang,
                        CtuId = row.CtuId,
                        FileUrl = filePath
                    };

                    collected[key] = entity;
                    processed++;
                    if (onItemFetched != null) await onItemFetched(entity);
                    progress?.Invoke(new TaxSyncProgressInfo
                    {
                        TotalItems = Math.Max(processed, rows.Count),
                        ProcessedItems = processed,
                        Message = $"Đã tải {processed} giấy nộp tiền (trang {page}/{totalPages})"
                    });
                }
            }

            return (collected.Values.ToList(), warnings, false);
        }

        // ==================== PERSONAL / HKD (canhan.gdt.gov.vn) ====================

        public async Task<TaxPortalCaptchaResult> InitPersonalAsync(TaxPortalSession session, CancellationToken ct = default)
        {
            await session.Gate.WaitAsync(ct);
            try
            {
                string step1Url = $"{_personalBaseUrl}/ICanhan/Request?&dse_sessionId=&dse_applicationId=-1&dse_pageId=1&dse_operationName=retailUserLoginProc&dse_errorPage=error_page.jsp&dse_processorState=initial&dse_nextEventName=start";
                using var req1 = new HttpRequestMessage(HttpMethod.Get, step1Url);
                req1.Headers.TryAddWithoutValidation("User-Agent", BrowserUa);
                using var res1 = await session.Http.SendAsync(req1, ct);
                string html1 = await res1.Content.ReadAsStringAsync(ct);

                string? redirect = TaxPortalHtmlParser.ExtractWindowLocationRedirect(html1);
                if (string.IsNullOrWhiteSpace(redirect))
                    return new TaxPortalCaptchaResult { Success = false, SessionId = session.SessionId, Portal = TaxPortalKindConstants.CaNhan, Message = "Không tìm thấy link điều hướng trên canhan.gdt.gov.vn." };

                string step2Url = redirect.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? redirect : $"{_personalBaseUrl}{redirect}";
                string html2 = await GetStringAsync(session, step2Url, step1Url, ct);
                string? dseSessionId = TaxPortalHtmlParser.ExtractInputValue(html2, "dse_sessionId");
                if (string.IsNullOrWhiteSpace(dseSessionId))
                    return new TaxPortalCaptchaResult { Success = false, SessionId = session.SessionId, Portal = TaxPortalKindConstants.CaNhan, Message = "Không lấy được dse_sessionId cá nhân." };

                string step3Url = $"{_personalBaseUrl}/ICanhan/Request?&dse_sessionId={Uri.EscapeDataString(dseSessionId)}&dse_applicationId=-1&dse_pageId=1&dse_operationName=retailUserLoginProc&dse_errorPage=error_page.jsp&dse_processorState=initial&dse_nextEventName=start";
                string html3 = await GetStringAsync(session, step3Url, step1Url, ct);
                string? dseProcessorId = TaxPortalHtmlParser.ExtractInputValue(html3, "dse_processorId");

                session.DseSessionId = dseSessionId;
                session.DseProcessorId = dseProcessorId ?? "";

                // Submit loginOptions
                var optForm = new Dictionary<string, string>
                {
                    ["dse_sessionId"] = session.DseSessionId,
                    ["dse_applicationId"] = "-1",
                    ["dse_operationName"] = "retailUserLoginProc",
                    ["dse_pageId"] = "3",
                    ["dse_processorState"] = "loginOptions",
                    ["dse_processorId"] = session.DseProcessorId,
                    ["dse_errorPage"] = "error_page.jsp",
                    ["dse_nextEventName"] = "ok"
                };
                await PostFormAsync(session, $"{_personalBaseUrl}/ICanhan/Request", optForm, ct);

                string captcha = await FetchPersonalCaptchaCoreAsync(session, ct);
                return new TaxPortalCaptchaResult
                {
                    Success = !string.IsNullOrWhiteSpace(captcha),
                    SessionId = session.SessionId,
                    Portal = TaxPortalKindConstants.CaNhan,
                    CaptchaBase64 = captcha,
                    Message = string.IsNullOrWhiteSpace(captcha) ? "Không lấy được captcha cá nhân." : ""
                };
            }
            catch (Exception ex)
            {
                return new TaxPortalCaptchaResult { Success = false, SessionId = session.SessionId, Portal = TaxPortalKindConstants.CaNhan, Message = ex.Message };
            }
            finally { session.Gate.Release(); }
        }

        public async Task<TaxPortalCaptchaResult> RefreshPersonalCaptchaAsync(TaxPortalSession session, CancellationToken ct = default)
        {
            await session.Gate.WaitAsync(ct);
            try
            {
                string captcha = await FetchPersonalCaptchaCoreAsync(session, ct);
                return new TaxPortalCaptchaResult
                {
                    Success = !string.IsNullOrWhiteSpace(captcha),
                    SessionId = session.SessionId,
                    Portal = TaxPortalKindConstants.CaNhan,
                    CaptchaBase64 = captcha
                };
            }
            finally { session.Gate.Release(); }
        }

        public async Task<TaxPortalLoginResult> LoginPersonalAsync(
            TaxPortalSession session, string username, string password, string verifyCode, CancellationToken ct = default)
        {
            await session.Gate.WaitAsync(ct);
            try
            {
                var step1 = new Dictionary<string, string>
                {
                    ["dse_sessionId"] = session.DseSessionId,
                    ["dse_applicationId"] = "-1",
                    ["dse_operationName"] = "retailUserLoginProc",
                    ["dse_pageId"] = "11",
                    ["dse_processorState"] = "checkloginpage",
                    ["dse_processorId"] = session.DseProcessorId,
                    ["dse_errorPage"] = "error_page.jsp",
                    ["dse_nextEventName"] = "ok",
                    ["_userName"] = username.Trim(),
                    ["capcha"] = verifyCode.Trim()
                };
                string res1Html = await PostFormAsync(session, $"{_personalBaseUrl}/ICanhan/Request", step1, ct);
                if (!string.IsNullOrWhiteSpace(TaxPortalHtmlParser.ExtractCaNhanErrorText(res1Html)))
                {
                    return new TaxPortalLoginResult
                    {
                        Success = false,
                        SessionId = session.SessionId,
                        Portal = TaxPortalKindConstants.CaNhan,
                        CaptchaWrong = true,
                        Message = "Mã captcha không đúng. Vui lòng nhập lại"
                    };
                }

                var step2 = new Dictionary<string, string>
                {
                    ["dse_sessionId"] = session.DseSessionId,
                    ["dse_applicationId"] = "-1",
                    ["dse_operationName"] = "retailUserLoginProc",
                    ["dse_pageId"] = "15",
                    ["dse_processorState"] = "viewloginpage",
                    ["dse_processorId"] = session.DseProcessorId,
                    ["dse_errorPage"] = "error_page.jsp",
                    ["dse_nextEventName"] = "ok",
                    ["_password"] = password
                };
                string res2Html = await PostFormAsync(session, $"{_personalBaseUrl}/ICanhan/Request", step2, ct);
                if (res2Html.Contains("Mật khẩu không đúng", StringComparison.OrdinalIgnoreCase)
                    || res2Html.Contains("không đúng", StringComparison.OrdinalIgnoreCase))
                {
                    return new TaxPortalLoginResult
                    {
                        Success = false,
                        SessionId = session.SessionId,
                        Portal = TaxPortalKindConstants.CaNhan,
                        Message = "Mật khẩu không đúng"
                    };
                }

                session.IsAuthenticated = true;
                session.Username = username.Trim();
                session.AccountType = "CN";
                return new TaxPortalLoginResult
                {
                    Success = true,
                    SessionId = session.SessionId,
                    Portal = TaxPortalKindConstants.CaNhan,
                    Message = "Đăng nhập thành công"
                };
            }
            catch (Exception ex)
            {
                return new TaxPortalLoginResult { Success = false, SessionId = session.SessionId, Portal = TaxPortalKindConstants.CaNhan, Message = ex.Message };
            }
            finally { session.Gate.Release(); }
        }

        public async Task<(List<ToKhaiMainEntity> Items, List<string> Warnings, bool HasError)> FetchPersonalDeclarationsAsync(
            TaxPortalSession session,
            string userName,
            DateTime from,
            DateTime to,
            string storageDir,
            Action<TaxSyncProgressInfo>? progress = null,
            Func<ToKhaiMainEntity, Task>? onItemFetched = null,
            CancellationToken ct = default)
        {
            var collected = new List<ToKhaiMainEntity>();
            var warnings = new List<string>();
            string toKhaiDir = Path.Combine(storageDir, "to-khai");
            Directory.CreateDirectory(toKhaiDir);

            string initUrl = $"{_personalBaseUrl}/ICanhan/Request?&dse_sessionId={Uri.EscapeDataString(session.DseSessionId)}&dse_applicationId=-1&dse_pageId=8&dse_operationName=retailSearchVoucherProc&dse_processorState=initial&dse_nextEventName=start";
            string initHtml = await GetStringAsync(session, initUrl, $"{_personalBaseUrl}/ICanhan/Request", ct);
            string? procId = TaxPortalHtmlParser.ExtractInputValue(initHtml, "dse_processorId");
            string? sessId = TaxPortalHtmlParser.ExtractInputValue(initHtml, "dse_sessionId");
            if (!string.IsNullOrWhiteSpace(sessId)) session.DseSessionId = sessId;
            if (string.IsNullOrWhiteSpace(procId))
            {
                warnings.Add("Không khởi tạo được tra cứu tờ khai cá nhân.");
                return (collected, warnings, true);
            }

            string fromStr = from.ToString("dd/MM/yyyy");
            string toStr = to.ToString("dd/MM/yyyy");
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool hasError = false;
            int processed = 0;

            for (int page = 1; ; page++)
            {
                var form = new Dictionary<string, string>
                {
                    ["dse_sessionId"] = session.DseSessionId,
                    ["dse_applicationId"] = "-1",
                    ["dse_operationName"] = "retailSearchVoucherProc",
                    ["dse_pageId"] = "11",
                    ["dse_processorState"] = "searchTaxJsp",
                    ["dse_processorId"] = procId,
                    ["dse_errorPage"] = "error_page.jsp",
                    ["dse_nextEventName"] = "ok",
                    ["maGDichArr"] = ";;;;;;;;;",
                    ["maGDich"] = "",
                    ["cboTenTKhai"] = "",
                    ["maHdong"] = "",
                    ["pn"] = page.ToString(),
                    ["_ngaygui"] = fromStr,
                    ["_denngay"] = toStr
                };

                string html = await PostFormAsync(session, $"{_personalBaseUrl}/ICanhan/Request", form, ct);
                if (TaxPortalHtmlParser.IsThueDienTuSystemOrSessionError(html))
                {
                    hasError = true;
                    warnings.Add($"Lỗi hệ thống / hết phiên cổng Cá nhân trang {page}.");
                    break;
                }

                var (ctxSess, ctxProc, rows) = TaxPortalHtmlParser.ParseCaNhanToKhaiTable(html);
                if (rows.Count == 0) break;

                var fresh = rows.Where(r => seen.Add(r.MaGiaoDich)).ToList();
                if (fresh.Count == 0) break;

                foreach (var row in fresh)
                {
                    string fileUrl = "";
                    foreach (var act in row.Actions)
                    {
                        string dlUrl = $"{_personalBaseUrl}/ICanhan/Request?dse_sessionId={Uri.EscapeDataString(ctxSess)}&dse_applicationId=-1&dse_operationName=retailSearchVoucherProc&dse_pageId=11&dse_processorState=searchTaxJsp&dse_processorId={Uri.EscapeDataString(ctxProc)}&dse_nextEventName=download&idTBao={Uri.EscapeDataString(act.Id)}&fileFormat=xml";
                        string? saved = await DownloadWithSystemErrorRetryAsync(session, dlUrl, act.Id, act.Extension, toKhaiDir, ct);
                        if (string.IsNullOrEmpty(fileUrl) && !string.IsNullOrEmpty(saved)) fileUrl = saved;
                    }

                    var entity = new ToKhaiMainEntity
                    {
                        ToKhaiId = string.IsNullOrWhiteSpace(row.Id) ? row.MaGiaoDich : row.Id,
                        UserName = userName,
                        MaGiaoDich = row.MaGiaoDich,
                        ToKhai = row.ToKhai,
                        KyTinhThue = row.KyTinhThue,
                        LoaiToKhai = row.LoaiToKhai,
                        LanNop = row.LanNop,
                        LanBoSung = row.LanBoSung,
                        NgayNop = TaxPortalHtmlParser.ParseDateTimeFlexible(row.NgayNopText),
                        NoiNop = row.NoiNop,
                        TrangThai = row.TrangThai,
                        FileUrl = fileUrl,
                        Source = ToKhaiSourceConstants.ThueDienTu
                    };
                    collected.Add(entity);
                    if (onItemFetched != null) await onItemFetched(entity);
                    processed++;
                    progress?.Invoke(new TaxSyncProgressInfo { TotalItems = collected.Count, ProcessedItems = processed });
                }

                if (rows.Count < 10) break;
            }

            return (collected, warnings, hasError);
        }

        // ==================== INTERNAL HELPERS ====================

        private async Task<string> FetchEnterpriseCaptchaCoreAsync(TaxPortalSession session, CancellationToken ct)
        {
            long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string url = $"{_enterpriseBaseUrl}/etaxnnt/servlet/ImageServlet?d={ts}";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", BrowserUa);
            req.Headers.TryAddWithoutValidation("Accept", "image/avif,image/webp,image/apng,image/*,*/*;q=0.8");
            req.Headers.TryAddWithoutValidation("Referer", $"{_enterpriseBaseUrl}/etaxnnt/");

            using var res = await session.Http.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode) return "";
            byte[] bytes = await res.Content.ReadAsByteArrayAsync(ct);
            return bytes.Length == 0 ? "" : $"data:image/jpeg;base64,{Convert.ToBase64String(bytes)}";
        }

        private async Task<string> FetchPersonalCaptchaCoreAsync(TaxPortalSession session, CancellationToken ct)
        {
            long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string url = $"{_personalBaseUrl}/ICanhan/servlet/ImageServlet?d={ts}";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", BrowserUa);
            req.Headers.TryAddWithoutValidation("Accept", "image/avif,image/webp,image/apng,image/*,*/*;q=0.8");
            req.Headers.TryAddWithoutValidation("Referer", $"{_personalBaseUrl}/ICanhan/");

            using var res = await session.Http.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode) return "";
            byte[] bytes = await res.Content.ReadAsByteArrayAsync(ct);
            return bytes.Length == 0 ? "" : $"data:image/jpeg;base64,{Convert.ToBase64String(bytes)}";
        }

        private async Task<string?> GetEnterpriseProcessorIdAsync(TaxPortalSession session, string operationName, CancellationToken ct)
        {
            session.RefreshJSessionDseId(new Uri(_enterpriseBaseUrl));
            if (string.IsNullOrWhiteSpace(session.DseSessionId)) throw new TaxPortalExpiredException();

            string url = $"{_enterpriseBaseUrl}/etaxnnt/Request?dse_sessionId={Uri.EscapeDataString(session.DseSessionId)}&dse_applicationId=-1&dse_pageId=9&dse_operationName={Uri.EscapeDataString(operationName)}&dse_processorState=initial&dse_nextEventName=start";
            string html = await GetStringAsync(session, url, $"{_enterpriseBaseUrl}/etaxnnt/Request", ct);
            return TaxPortalHtmlParser.ExtractInputValue(html, "dse_processorId");
        }

        private async Task<(List<ThongBaoEntity> Rows, bool Error)> FetchEnterpriseNotificationsAsync(
            TaxPortalSession session, string processorId, string maGiaoDich, string thongBaoDir, CancellationToken ct)
        {
            var form = new Dictionary<string, string>
            {
                ["dse_sessionId"] = session.DseSessionId,
                ["dse_applicationId"] = "-1",
                ["dse_operationName"] = "traCuuToKhaiProc",
                ["dse_pageId"] = "137",
                ["dse_processorState"] = "dsTBaoViewPage",
                ["dse_processorId"] = processorId,
                ["dse_errorPage"] = "error_page.jsp",
                ["dse_nextEventName"] = "query",
                ["pn"] = "1"
            };
            if (!string.IsNullOrWhiteSpace(maGiaoDich)) form["ctMaGDich"] = maGiaoDich;

            string html = await PostFormAsync(session, $"{_enterpriseBaseUrl}/etaxnnt/Request", form, ct);
            if (TaxPortalHtmlParser.IsThueDienTuSystemOrSessionError(html))
                return (new List<ThongBaoEntity>(), true);

            var parsed = TaxPortalHtmlParser.ParseThueDienTuThongBaoTable(html);
            var entities = new List<ThongBaoEntity>();
            foreach (var r in parsed)
            {
                string fileUrl = "";
                if (!string.IsNullOrWhiteSpace(r.DownloadId))
                {
                    string dlUrl = BuildEnterpriseToKhaiUrl(session.DseSessionId, processorId, "downloadFile", r.DownloadId);
                    fileUrl = await DownloadWithSystemErrorRetryAsync(session, dlUrl, r.DownloadId, ".xml", thongBaoDir, ct) ?? "";
                }

                entities.Add(new ThongBaoEntity
                {
                    Id = Guid.NewGuid().ToString(),
                    Stt = r.Stt,
                    SoThongBao = r.SoThongBao,
                    TieuDe = r.TieuDe,
                    NgayGui = r.NgayGui,
                    NguoiGui = r.NguoiGui,
                    FileUrl = fileUrl
                });
            }

            return (entities, false);
        }

        private async Task<string?> TryGenerate05QttXmlAsync(
            TaxPortalSession session, string kyTinhThue, string toKhaiDir, string fileName, CancellationToken ct)
        {
            string initUrl = $"{_enterpriseBaseUrl}/etaxnnt/Request?&dse_sessionId={Uri.EscapeDataString(session.DseSessionId)}&dse_applicationId=-1&dse_pageId=8&dse_operationName=taxOnlineEnumerationProc&dse_processorState=initial&dse_nextEventName=start";
            string initHtml = await GetStringAsync(session, initUrl, $"{_enterpriseBaseUrl}/etaxnnt/Request", ct);
            string procId = TaxPortalHtmlParser.ExtractInputValue(initHtml, "dse_processorId") ?? "";
            string maCqt = TaxPortalHtmlParser.ExtractFirstValidCqtOption(initHtml) ?? "";
            if (string.IsNullOrWhiteSpace(procId)) return null;

            var preForm = new Dictionary<string, string>
            {
                ["dse_sessionId"] = session.DseSessionId,
                ["dse_applicationId"] = "-1",
                ["dse_operationName"] = "taxOnlineEnumerationProc",
                ["dse_pageId"] = "31",
                ["dse_processorState"] = "preTaxOnlineEnumerationViewPage",
                ["dse_processorId"] = procId,
                ["dse_errorPage"] = "error_page.jsp",
                ["dse_nextEventName"] = "submit",
                ["maTKhai"] = "953",
                ["tenTKhai"] = "05/QTT-TNCN",
                ["kieuKy"] = "Y",
                ["ma_tthc"] = "1.008327",
                ["chonCqtNop"] = "QL",
                ["maTinh"] = "403",
                ["maCQTNoiNop"] = maCqt,
                ["loaiTKhai"] = "B",
                ["nam1"] = kyTinhThue,
                ["tuNgay"] = $"01/01/{kyTinhThue}",
                ["denNgay"] = $"31/12/{kyTinhThue}",
                ["tuNgay2"] = $"01/01/{kyTinhThue}",
                ["denNgay2"] = $"31/12/{kyTinhThue}",
                ["ma_TH_QT"] = "01",
                ["ten_TH_QT"] = "QT định kỳ",
                ["ngayKhaiBSung1"] = DateTime.Today.ToString("dd/MM/yyyy"),
                ["nam"] = kyTinhThue
            };

            string step2Html = await PostFormAsync(session, $"{_enterpriseBaseUrl}/etaxnnt/Request", preForm, ct);
            var hiddenInputs = TaxPortalHtmlParser.ExtractFormInputs(step2Html)
                .Select(kv => kv.Key == "dse_nextEventName"
                    ? new KeyValuePair<string, string>(kv.Key, "lapTKhaiTNCN_05_QTT")
                    : kv)
                .ToList();
            string nextProcId = hiddenInputs.FirstOrDefault(x => x.Key == "dse_processorId").Value ?? "";

            using (var req = new HttpRequestMessage(HttpMethod.Post, $"{_enterpriseBaseUrl}/etaxnnt/Request"))
            {
                req.Content = new FormUrlEncodedContent(hiddenInputs);
                req.Headers.TryAddWithoutValidation("User-Agent", BrowserUa);
                using var _ = await session.Http.SendAsync(req, ct);
            }

            var dlForm = new Dictionary<string, string>
            {
                ["dse_sessionId"] = session.DseSessionId,
                ["dse_applicationId"] = "-1",
                ["dse_operationName"] = "tkhaitncn05qtt80Proc",
                ["dse_pageId"] = "19",
                ["dse_processorState"] = "TKhaiTNCN_BS_ViewPage",
                ["dse_processorId"] = nextProcId,
                ["dse_errorPage"] = "error_page.jsp",
                ["dse_nextEventName"] = "dowloadGeneratedTKhaiOnline",
                ["hashValue"] = "",
                ["certChain"] = "",
                ["cert"] = "",
                ["pincode"] = ""
            };

            for (int attempt = 0; attempt < 5; attempt++)
            {
                byte[] bytes = await PostFormBytesAsync(session, $"{_enterpriseBaseUrl}/etaxnnt/Request", dlForm, ct);
                string head = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 8192));
                if ((head.Contains("<title>Lỗi hệ thống!", StringComparison.OrdinalIgnoreCase)
                    || head.Contains("Lỗi hệ thống", StringComparison.OrdinalIgnoreCase)
                    || head.Contains("Hệ thống gián đoạn", StringComparison.OrdinalIgnoreCase)) && attempt < 4)
                {
                    if (_downloadRetryDelay > TimeSpan.Zero) await Task.Delay(_downloadRetryDelay, ct);
                    continue;
                }

                Directory.CreateDirectory(toKhaiDir);
                string path = Path.Combine(toKhaiDir, DichVuCongPortalClient.SanitizeFileName(fileName));
                await File.WriteAllBytesAsync(path, bytes, ct);
                return path;
            }

            return null;
        }

        private string BuildEnterpriseToKhaiUrl(string dseSessionId, string dseProcessorId, string actionName, string messageId)
        {
            string s = Uri.EscapeDataString(dseSessionId);
            string p = Uri.EscapeDataString(dseProcessorId);
            string m = Uri.EscapeDataString(messageId);
            return actionName switch
            {
                "downloadTkhai" => $"{_enterpriseBaseUrl}/etaxnnt/Request?dse_sessionId={s}&dse_applicationId=-1&dse_operationName=traCuuToKhaiProc&dse_pageId=5&dse_processorState=viewTraCuuTkhai&dse_processorId={p}&dse_nextEventName=downTkhai&messageId={m}",
                "downloadBke" => $"{_enterpriseBaseUrl}/etaxnnt/Request?dse_sessionId={s}&dse_applicationId=-1&dse_operationName=traCuuToKhaiProc&dse_pageId=5&dse_processorState=viewTraCuuTkhai&dse_processorId={p}&dse_nextEventName=downBke&messageId={m}",
                "downloadFile" => $"{_enterpriseBaseUrl}/etaxnnt/Request?dse_sessionId={s}&dse_applicationId=-1&dse_operationName=traCuuToKhaiProc&dse_pageId=137&dse_processorState=dsTBaoViewPage&dse_processorId={p}&dse_nextEventName=download&messageId={m}",
                _ => ""
            };
        }

        private async Task<string?> DownloadWithSystemErrorRetryAsync(
            TaxPortalSession session, string url, string id, string defaultExt, string targetDir, CancellationToken ct)
        {
            for (int attempt = 0; attempt < 8; attempt++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("User-Agent", BrowserUa);
                req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,application/pdf;q=0.8,*/*;q=0.7");

                using var res = await session.Http.SendAsync(req, ct);
                if ((int)res.StatusCode >= 500) continue;

                byte[] bytes = await res.Content.ReadAsByteArrayAsync(ct);
                string head = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 8192));
                EnsurePortalResponse(res, head);
                if ((head.Contains("<title>Lỗi hệ thống!", StringComparison.OrdinalIgnoreCase)
                    || head.Contains("Lỗi hệ thống", StringComparison.OrdinalIgnoreCase)
                    || head.Contains("Hệ thống gián đoạn", StringComparison.OrdinalIgnoreCase)) && attempt < 7)
                {
                    if (_downloadRetryDelay > TimeSpan.Zero) await Task.Delay(_downloadRetryDelay, ct);
                    continue;
                }

                string ext = DetectExtension(res.Content.Headers.ContentDisposition, res.Content.Headers.ContentType, defaultExt);
                Directory.CreateDirectory(targetDir);
                string path = Path.Combine(targetDir, $"{DichVuCongPortalClient.SanitizeFileName(id)}{ext}");
                await File.WriteAllBytesAsync(path, bytes, ct);
                return path;
            }

            return null;
        }

        private static string DetectExtension(ContentDispositionHeaderValue? cd, MediaTypeHeaderValue? ct, string fallback)
        {
            string? fileName = cd?.FileNameStar ?? cd?.FileName;
            if (!string.IsNullOrWhiteSpace(fileName))
            {
                string clean = fileName.Trim('"', ' ');
                string ext = Path.GetExtension(clean);
                if (!string.IsNullOrWhiteSpace(ext)) return ext.ToLowerInvariant();
            }

            string media = ct?.MediaType?.ToLowerInvariant() ?? "";
            if (media.Contains("pdf")) return ".pdf";
            if (media.Contains("excel") || media.Contains("spreadsheet")) return ".xls";
            if (media.Contains("xml")) return ".xml";
            return fallback;
        }

        private static Dictionary<string, string> BuildGntQueryForm(
            string sessionId, string processorId, int page, string fromStr, string toStr) => new()
        {
            ["dse_sessionId"] = sessionId,
            ["dse_applicationId"] = "-1",
            ["dse_operationName"] = "corpQueryTaxProc",
            ["dse_pageId"] = "14",
            ["dse_processorState"] = "viewQueryPage",
            ["dse_processorId"] = processorId,
            ["dse_errorPage"] = "/etax/query_tax_information.jsp",
            ["dse_nextEventName"] = "query",
            ["pn"] = page.ToString(),
            ["sct"] = "",
            ["ctuId"] = "",
            ["soGnt"] = "",
            ["idBke"] = "",
            ["type_tax"] = "01",
            ["ma_giao_dich"] = "",
            ["so_ctu_nh"] = "",
            ["so_gnt"] = "",
            ["ngay_lap_tu_ngay"] = fromStr,
            ["ngay_lap_den_ngay"] = toStr,
            ["ngay_gui_tu_ngay"] = "",
            ["ngay_gui_den_ngay"] = "",
            ["ngay_nop_tu_ngay"] = "",
            ["ngay_nop_den_ngay"] = "",
            ["ma_nhang"] = "",
            ["so_tk"] = "",
            ["nguyen_te"] = "",
            ["hthuc_nop"] = "",
            ["tong_tien_nt_tu"] = "",
            ["tong_tien_nt_den"] = "",
            ["trang_thai"] = "",
            ["isReport"] = "N",
            ["type"] = "excel"
        };

        private static void EnsurePortalResponse(HttpResponseMessage response, string body)
        {
            if ((int)response.StatusCode is (>= 300 and < 400) or 401 ||
                TaxPortalHtmlParser.IsThueDienTuSessionExpired(body))
                throw new TaxPortalExpiredException();
            response.EnsureSuccessStatusCode();
            if (string.IsNullOrWhiteSpace(body) || TaxPortalHtmlParser.IsThueDienTuWafBlocked(body))
                throw new InvalidOperationException("Cổng thuế không trả về dữ liệu tra cứu.");
        }

        private static async Task<string> ReadPortalResponseAsync(TaxPortalSession session,
            HttpResponseMessage response, CancellationToken ct)
        {
            string html = await response.Content.ReadAsStringAsync(ct);
            if (session.IsAuthenticated) EnsurePortalResponse(response, html);
            return html;
        }

        private async Task<string> GetStringAsync(TaxPortalSession session, string url, string referer, CancellationToken ct)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", BrowserUa);
            req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
            req.Headers.TryAddWithoutValidation("Referer", referer);
            using var res = await session.Http.SendAsync(req, ct);
            return await ReadPortalResponseAsync(session, res, ct);
        }

        private async Task<string> PostFormAsync(
            TaxPortalSession session, string url, Dictionary<string, string> form, CancellationToken ct, string? referer = null)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Content = new FormUrlEncodedContent(form);
            req.Headers.TryAddWithoutValidation("User-Agent", BrowserUa);
            req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
            if (!string.IsNullOrWhiteSpace(referer)) req.Headers.TryAddWithoutValidation("Referer", referer);
            using var res = await session.Http.SendAsync(req, ct);
            return await ReadPortalResponseAsync(session, res, ct);
        }

        private async Task<byte[]> PostFormBytesAsync(
            TaxPortalSession session, string url, Dictionary<string, string> form, CancellationToken ct)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Content = new FormUrlEncodedContent(form);
            req.Headers.TryAddWithoutValidation("User-Agent", BrowserUa);
            req.Headers.TryAddWithoutValidation("Accept", "*/*");
            using var res = await session.Http.SendAsync(req, ct);
            byte[] bytes = await res.Content.ReadAsByteArrayAsync(ct);
            EnsurePortalResponse(res, Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 8192)));
            return bytes;
        }

        private async Task ThrottleAsync(CancellationToken ct)
        {
            if (_throttleDelay > TimeSpan.Zero)
                await Task.Delay(_throttleDelay, ct);
        }
    }
}
