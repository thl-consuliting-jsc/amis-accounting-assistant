using System.IO.Compression;
using System.Text.Json;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;

namespace AmisAssistant.Server.Modules.FdiEInvoice;

public sealed class FdiTaxSuiteService
{
    private readonly IEInvoiceRepository _einvoiceRepo;
    private readonly ITaxDocumentRepository _taxRepo;
    private readonly TaxPortalSessionStore _sessions;
    private readonly DichVuCongPortalClient _dvcClient;
    private readonly ThueDienTuPortalClient _tdtClient;
    private readonly IConfiguration _configuration;
    private readonly IFdiAuthResumeNotifier? _authNotifier;
    private readonly ETaxClientSyncService? _clientSync;
    private readonly MonthlyInvoiceDrive? _monthlyDrive;
    private readonly SemaphoreSlim _schemaGate = new(1, 1);
    private bool _schemaEnsured;

    public FdiTaxSuiteService(
        IEInvoiceRepository einvoiceRepo,
        ITaxDocumentRepository taxRepo,
        TaxPortalSessionStore sessions,
        DichVuCongPortalClient dvcClient,
        ThueDienTuPortalClient tdtClient,
        IConfiguration configuration,
        IFdiAuthResumeNotifier? authNotifier = null,
        ETaxClientSyncService? clientSync = null,
        MonthlyInvoiceDrive? monthlyDrive = null)
    {
        _einvoiceRepo = einvoiceRepo;
        _taxRepo = taxRepo;
        _sessions = sessions;
        _dvcClient = dvcClient;
        _tdtClient = tdtClient;
        _configuration = configuration;
        _authNotifier = authNotifier;
        _clientSync = clientSync;
        _monthlyDrive = monthlyDrive;
    }

    public static string NormalizePortal(string? portal) =>
        portal?.Trim().ToUpperInvariant() switch
        {
            "DICH_VU_CONG" or "DVC" or "TO_KHAI_THUE" => TaxPortalKindConstants.DichVuCong,
            "THUE_DIEN_TU" or "TDT" or "GIAY_NOP_TIEN" or "TO_KHAI_THUE_TDT" => TaxPortalKindConstants.ThueDienTu,
            "CA_NHAN" or "CN" or "CANHAN" => TaxPortalKindConstants.CaNhan,
            _ => throw new ArgumentException("Cổng thuế điện tử không hợp lệ (DICH_VU_CONG, THUE_DIEN_TU, CA_NHAN).")
        };

    public async Task<TaxPortalCaptchaResult> InitOrRefreshCaptchaAsync(
        string portal, string? sessionId = null, CancellationToken ct = default)
    {
        string normPortal = NormalizePortal(portal);
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            var existing = _sessions.Get(sessionId);
            if (existing != null && existing.Portal.Equals(normPortal, StringComparison.OrdinalIgnoreCase))
            {
                return normPortal switch
                {
                    TaxPortalKindConstants.DichVuCong => await _dvcClient.RefreshCaptchaAsync(existing, ct),
                    TaxPortalKindConstants.CaNhan => await _tdtClient.RefreshPersonalCaptchaAsync(existing, ct),
                    _ => await _tdtClient.RefreshEnterpriseCaptchaAsync(existing, ct)
                };
            }
        }

        var session = _sessions.Create(normPortal);
        return normPortal switch
        {
            TaxPortalKindConstants.DichVuCong => await _dvcClient.InitSessionAsync(session, ct),
            TaxPortalKindConstants.CaNhan => await _tdtClient.InitPersonalAsync(session, ct),
            _ => await _tdtClient.InitEnterpriseAsync(session, ct)
        };
    }

    public Task<TaxPortalLoginResult> LoginPortalAsync(
        FdiTaxPortalLoginRequest request, CancellationToken ct = default)
        => LoginPortalCoreAsync(request, scheduled: false, ct);

    private async Task<TaxPortalLoginResult> LoginPortalCoreAsync(
        FdiTaxPortalLoginRequest request, bool scheduled, CancellationToken ct)
    {
        string normPortal = NormalizePortal(request.Portal);
        var session = _sessions.Get(request.SessionId)
            ?? throw new ArgumentException("Phiên captcha không tồn tại hoặc đã hết hạn. Vui lòng lấy lại mã captcha.");

        if (!session.Portal.Equals(normPortal, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Phiên làm việc không khớp cổng đã chọn.");

        string accType = string.Equals(request.AccountType?.Trim(), "CN", StringComparison.OrdinalIgnoreCase) ? "CN" : "DN";
        TaxPortalLoginResult result = normPortal switch
        {
            TaxPortalKindConstants.DichVuCong => await _dvcClient.LoginAsync(
                session, request.Username, request.Password, accType, request.CaptchaCode, ct),
            TaxPortalKindConstants.CaNhan => await _tdtClient.LoginPersonalAsync(
                session, request.Username, request.Password, request.CaptchaCode, ct),
            _ => await _tdtClient.LoginEnterpriseAsync(
                session, request.Username, request.Password, request.CaptchaCode, ct)
        };

        if (result.Success)
        {
            string? taxCode = !string.IsNullOrWhiteSpace(request.TaxCode)
                ? FdiSuiteService.TaxCode(request.TaxCode)
                : ExtractBaseTaxCode(request.Username);

            if (!string.IsNullOrWhiteSpace(taxCode))
            {
                session.CompanyTaxCode = taxCode;
                // The running schedule already owns the company gate. Do not enqueue AUTH_RESUME
                // or overwrite a change to the saved account made while logging in.
                if (scheduled) return result;
                await EnsurePrimarySchemaAsync();
                var companies = await _einvoiceRepo.GetCompaniesAsync();
                var existing = companies.FirstOrDefault(c => c.TaxCode.Equals(taxCode, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    await _einvoiceRepo.UpsertCompanyAsync(new CompanyAccountEntity
                    {
                        Id = existing.Id,
                        TaxCode = existing.TaxCode,
                        CompanyName = existing.CompanyName,
                        TdtUsername = request.Username.Trim(),
                        CompanyType = accType
                    });
                }

                _authNotifier?.NotifyTaxPortalSessionReady(taxCode, normPortal, result.SessionId);
            }
        }

        return result;
    }

    internal async Task<TaxPortalSession> LoginScheduledAsync(
        CompanyAccountEntity company, string portal, GdtCaptchaOcrService ocr, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(company.TdtPassword))
            throw new TaxPortalLoginException("Chưa lưu mật khẩu tài khoản thuế.");

        string profile = portal switch
        {
            TaxPortalKindConstants.DichVuCong => "dvc",
            TaxPortalKindConstants.ThueDienTu => "thuedientu",
            TaxPortalKindConstants.CaNhan => "canhan",
            _ => throw new ArgumentOutOfRangeException(nameof(portal))
        };
        string type = string.Equals(company.CompanyType, "CN", StringComparison.OrdinalIgnoreCase) ? "CN" : "DN";
        string username = string.IsNullOrWhiteSpace(company.TdtUsername)
            ? (type == "CN" ? company.TaxCode : $"{company.TaxCode}-ql")
            : company.TdtUsername.Trim();

        const int maxCaptchaAttempts = 3;
        for (int attempt = 1; attempt <= maxCaptchaAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var challenge = await InitOrRefreshCaptchaAsync(portal, ct: ct);
            bool authenticated = false;
            try
            {
                ct.ThrowIfCancellationRequested();
                if (!challenge.Success || string.IsNullOrWhiteSpace(challenge.CaptchaBase64))
                    throw new InvalidOperationException("Không tải được mã xác thực.");
                var image = challenge.CaptchaBase64;
                byte[] bytes = Convert.FromBase64String(image[(image.IndexOf(',') + 1)..]);
                string answer = await ocr.RecognizeAsync(bytes, ct, profile);
                if (string.IsNullOrEmpty(answer))
                {
                    if (attempt < maxCaptchaAttempts) continue;
                    throw new TaxPortalLoginException("Cần nhập mã xác thực trên màn hình Đồng bộ thuế điện tử.");
                }

                var login = await LoginPortalCoreAsync(new FdiTaxPortalLoginRequest
                {
                    Portal = portal, SessionId = challenge.SessionId, TaxCode = company.TaxCode,
                    AccountType = type, Username = username, Password = company.TdtPassword, CaptchaCode = answer
                }, scheduled: true, ct);
                ct.ThrowIfCancellationRequested();
                if (!login.Success)
                {
                    if (login.CaptchaWrong && !login.IsWafBlocked && !login.ExpiredPassword && attempt < maxCaptchaAttempts)
                        continue;

                    throw new TaxPortalLoginException(login switch
                    {
                        { IsWafBlocked: true } => "Cổng thuế đang giới hạn truy cập.",
                        { ExpiredPassword: true } => "Cổng thuế yêu cầu đổi mật khẩu.",
                        { CaptchaWrong: true } => $"Cổng thuế từ chối mã xác thực sau {maxCaptchaAttempts} lần tự thử lại. Vui lòng đăng nhập lại.",
                        _ => "Không đăng nhập được. Vui lòng kiểm tra tài khoản thuế đã lưu."
                    });
                }

                var session = _sessions.Get(challenge.SessionId)
                    ?? throw new TaxPortalLoginException("Phiên đăng nhập đã hết hạn.");
                authenticated = true;
                return session;
            }
            finally
            {
                if (!authenticated && !string.IsNullOrWhiteSpace(challenge.SessionId))
                    _sessions.Remove(challenge.SessionId);
            }
        }

        throw new TaxPortalLoginException($"Cổng thuế từ chối mã xác thực sau {maxCaptchaAttempts} lần tự thử lại. Vui lòng đăng nhập lại.");
    }

    public async Task<List<ToKhaiMainEntity>> QueryToKhaiAsync(string taxCode, FdiTaxQueryRequest query)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        if (query.From > query.To) throw new ArgumentException("Khoảng ngày không hợp lệ.");
        await EnsurePrimarySchemaAsync();
        string user = await ResolveTaxUserAsync(taxCode);

        return await _taxRepo.QueryToKhaiAsync(new ToKhaiFilter
        {
            UserName = user,
            Source = string.IsNullOrWhiteSpace(query.Source) ? null : ToKhaiSourceConstants.Normalize(query.Source),
            MaGiaoDich = query.MaGiaoDich,
            ToKhai = query.ToKhai,
            KyTinhThue = query.KyTinhThue,
            LoaiToKhai = query.LoaiToKhai,
            NoiNop = query.NoiNop,
            TrangThai = query.TrangThai,
            NgayNopFrom = query.From,
            NgayNopTo = query.To
        });
    }

    public async Task<List<GiayNopTienEntity>> QueryGiayNopTienAsync(string taxCode, FdiGntQueryRequest query)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        if (query.From > query.To) throw new ArgumentException("Khoảng ngày không hợp lệ.");
        await EnsurePrimarySchemaAsync();
        string user = await ResolveTaxUserAsync(taxCode);

        return await _taxRepo.QueryGiayNopTienAsync(new GiayNopTienFilter
        {
            UserName = user,
            MaGiaoDich = query.MaGiaoDich,
            SoChungTu = query.SoChungTu,
            NgayLapGNTFrom = query.From,
            NgayLapGNTTo = query.To
        });
    }

    public async Task<string?> GetToKhaiFilePathAsync(string taxCode, string id)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        await EnsurePrimarySchemaAsync();
        var item = await _taxRepo.GetToKhaiByIdAsync(id);
        if (item == null || !await IsOwnedByCompanyAsync(taxCode, item.UserName)) return null;
        return item.FileUrl;
    }

    public async Task<string?> GetNotificationFilePathAsync(string taxCode, string toKhaiId, string notifId)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        await EnsurePrimarySchemaAsync();
        var item = await _taxRepo.GetToKhaiByIdAsync(toKhaiId);
        if (item == null || !await IsOwnedByCompanyAsync(taxCode, item.UserName)) return null;
        return item.ThongBao.FirstOrDefault(x => x.Id.Equals(notifId, StringComparison.OrdinalIgnoreCase))?.FileUrl;
    }

    public async Task<string?> GetAttachmentFilePathAsync(string taxCode, string toKhaiId, string attId)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        await EnsurePrimarySchemaAsync();
        var item = await _taxRepo.GetToKhaiByIdAsync(toKhaiId);
        if (item == null || !await IsOwnedByCompanyAsync(taxCode, item.UserName)) return null;
        return item.ToKhaiAttachments.FirstOrDefault(x => x.Id.Equals(attId, StringComparison.OrdinalIgnoreCase))?.FileUrl;
    }

    public async Task<string?> GetGntFilePathAsync(string taxCode, string id)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        await EnsurePrimarySchemaAsync();
        var item = await _taxRepo.GetGiayNopTienByIdAsync(id);
        if (item == null || !await IsOwnedByCompanyAsync(taxCode, item.UserName)) return null;
        return item.FileUrl;
    }

    public async Task<TaxSyncResult> SyncAsync(
        string taxCode,
        FdiTaxSyncRequest request,
        Action<TaxSyncProgressInfo>? progress = null,
        CancellationToken ct = default)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        string docType = TaxSyncDocumentTypeConstants.Normalize(request.DocumentType);
        var today = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, FdiSyncPlanner.VietnamTimeZone).Date;
        if (request.From.Date > request.To.Date || request.To.Date > today)
            throw new ArgumentException("Khoảng ngày đồng bộ không hợp lệ.");

        string accType = string.Equals(request.AccountType?.Trim(), "CN", StringComparison.OrdinalIgnoreCase) ? "CN" : "DN";
        string requiredPortal = ResolveRequiredPortal(docType, accType);

        var session = !string.IsNullOrWhiteSpace(request.SessionId)
            ? _sessions.Get(request.SessionId)
            : _sessions.FindLatestAuthenticated(taxCode, requiredPortal);

        if (session == null || !session.IsAuthenticated ||
            !taxCode.Equals(session.CompanyTaxCode, StringComparison.OrdinalIgnoreCase))
            throw new TaxPortalExpiredException();
        if (!session.Portal.Equals(requiredPortal, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Phiên làm việc hiện tại thuộc cổng {session.Portal}, không khớp loại giấy tờ {docType}.");

        await EnsurePrimarySchemaAsync();
        string user = await ResolveTaxUserAsync(taxCode, !string.IsNullOrWhiteSpace(request.TdtUsername) ? request.TdtUsername : session.Username);
        string storageDir = Path.Combine(AppContext.BaseDirectory, "FdiEInvoiceData", "ThueDienTu",
            DichVuCongPortalClient.SanitizeFileName(user));

        var historyId = Guid.NewGuid().ToString();
        string desc = docType switch
        {
            TaxSyncDocumentTypeConstants.ToKhaiDichVuCong => "Đồng bộ tờ khai (Dịch vụ công)",
            TaxSyncDocumentTypeConstants.ToKhaiThueDienTu => "Đồng bộ tờ khai (Thuế điện tử)",
            _ => "Đồng bộ giấy nộp tiền"
        };

        await _einvoiceRepo.AddSyncHistoryAsync(new SyncHistoryEntity
        {
            Id = historyId,
            CompanyTaxCode = user,
            Type = "TDT",
            DocumentTye = TaxSyncDocumentTypeConstants.ToSyncHistoryDocumentType(docType),
            DateFrom = request.From,
            DateTo = request.To,
            TotalDocument = 0,
            SyncedDocument = 0,
            Status = "IN_PROGRESS",
            Description = desc
        });

        try
        {
            int fetched = 0, inserted = 0, updated = 0;
            List<string> warnings;
            bool hasError;

            if (docType == TaxSyncDocumentTypeConstants.ToKhaiDichVuCong)
            {
                var (items, w, err) = await _dvcClient.FetchDeclarationsAsync(
                    session, user, accType, request.From, request.To, storageDir, progress, null, ct);
                warnings = w;
                hasError = err;
                fetched = items.Count;
                if (items.Count > 0)
                {
                    (inserted, updated) = await _taxRepo.UpsertToKhaiAsync(user, items);
                    if (_clientSync != null)
                        await _clientSync.PublishDeclarationsDeltaAsync(taxCode, items, ct);
                }
            }
            else if (docType == TaxSyncDocumentTypeConstants.ToKhaiThueDienTu)
            {
                var (items, w, err) = accType == "CN"
                    ? await _tdtClient.FetchPersonalDeclarationsAsync(
                        session, user, request.From, request.To, storageDir, progress, null, ct)
                    : await _tdtClient.FetchEnterpriseDeclarationsAsync(
                        session, user, request.From, request.To, storageDir, progress, null, ct);
                warnings = w;
                hasError = err;
                fetched = items.Count;
                if (items.Count > 0)
                {
                    (inserted, updated) = await _taxRepo.UpsertToKhaiAsync(user, items);
                    if (_clientSync != null)
                        await _clientSync.PublishDeclarationsDeltaAsync(taxCode, items, ct);
                }
            }
            else
            {
                var (items, w, err) = await _tdtClient.FetchPaymentVouchersAsync(
                    session, user, request.From, request.To, storageDir, progress, null, ct);
                warnings = w;
                hasError = err;
                fetched = items.Count;
                if (items.Count > 0)
                {
                    (inserted, updated) = await _taxRepo.UpsertGiayNopTienAsync(user, items);
                    if (_clientSync != null)
                        await _clientSync.PublishPaymentVouchersDeltaAsync(taxCode, items, ct);
                }
            }

            string finalStatus = hasError && (inserted + updated == 0) ? "ERROR" : "COMPLETED";
            string finalDesc = warnings.Count > 0 ? $"{desc} | {string.Join(" | ", warnings.Take(5))}" : desc;
            await _taxRepo.UpdateSyncHistoryAsync(historyId, finalStatus, fetched, inserted + updated, finalDesc);
            if (_clientSync != null)
            {
                await _clientSync.PublishSyncHistoriesSnapshotAsync(taxCode, ct);
                if (_monthlyDrive != null && (inserted + updated > 0 || fetched > 0))
                    await _monthlyDrive.PublishPgliteSnapshotAsync(taxCode, _clientSync, CancellationToken.None);
            }

            if (_einvoiceRepo is ISyncScheduleRepository scheduleRepo)
            {
                await scheduleRepo.UpsertCoverageAsync(new SyncCoverageEntry
                {
                    CompanyTaxCode = taxCode,
                    Stream = docType,
                    DateFrom = request.From.Date,
                    DateTo = request.To.Date,
                    SyncDepth = FdiSyncDepthConstants.Full,
                    Status = !hasError ? "COMPLETED" : (fetched > 0 ? "PARTIAL" : "FAILED"),
                    FetchedCount = fetched,
                    ErrorMessage = hasError ? string.Join(" | ", warnings.Take(3)) : null
                });
            }

            return new TaxSyncResult
            {
                Success = !hasError || (inserted + updated > 0),
                Fetched = fetched,
                Inserted = inserted,
                Updated = updated,
                Warnings = warnings,
                ErrorMessage = hasError ? string.Join(" | ", warnings) : null
            };
        }
        catch (Exception ex)
        {
            await _taxRepo.UpdateSyncHistoryAsync(historyId, "ERROR", 0, 0, $"{desc} | Lỗi: {ex.Message}");
            throw;
        }
    }

    public async Task<(int DeletedToKhai, int DeletedGiayNopTien)> DeleteTaxDataAsync(
        string taxCode, FdiTaxDeleteRequest request)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        if (request.From.Date > request.To.Date) throw new ArgumentException("Khoảng ngày không hợp lệ.");
        await EnsurePrimarySchemaAsync();
        string user = await ResolveTaxUserAsync(taxCode);
        var (delTk, delGnt, _) = await _taxRepo.DeleteTaxDataAsync(
            user, request.DataType, request.From, request.To, request.DeleteFiles);
        if (_clientSync != null)
        {
            if (delTk > 0 || !string.Equals(request.DataType, "giayNopTien", StringComparison.OrdinalIgnoreCase))
                await _clientSync.PublishDeclarationsSnapshotAsync(taxCode);
            if (delGnt > 0 || !string.Equals(request.DataType, "tokhai", StringComparison.OrdinalIgnoreCase))
                await _clientSync.PublishPaymentVouchersSnapshotAsync(taxCode);
            if (_monthlyDrive != null && (delTk > 0 || delGnt > 0))
                await _monthlyDrive.PublishPgliteSnapshotAsync(taxCode, _clientSync, CancellationToken.None);
        }
        return (delTk, delGnt);
    }

    public async Task<(string Directory, string ZipPath, FdiTaxExportResult Result)> ExportPackageZipAsync(
        string taxCode, FdiTaxExportRequest request, CancellationToken ct)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        if (request.From.Date > request.To.Date) throw new ArgumentException("Khoảng ngày không hợp lệ.");
        await EnsurePrimarySchemaAsync();
        string user = await ResolveTaxUserAsync(taxCode);
        string rawSource = (request.Source ?? string.Empty).Trim();
        bool exportAll = string.IsNullOrWhiteSpace(rawSource) || rawSource.Equals("ALL", StringComparison.OrdinalIgnoreCase);

        var vouchers = await _taxRepo.QueryGiayNopTienAsync(new GiayNopTienFilter
        {
            UserName = user,
            NgayLapGNTFrom = request.From,
            NgayLapGNTTo = request.To
        });

        string temp = Path.Combine(Path.GetTempPath(), "fdi-tax-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            string output = Path.Combine(temp, "files");
            var exportService = new FdiTaxExportService();
            FdiTaxExportResult exportResult;

            if (exportAll)
            {
                var dvcDeclarations = await _taxRepo.QueryToKhaiAsync(new ToKhaiFilter
                {
                    UserName = user,
                    Source = ToKhaiSourceConstants.DichVuCong,
                    NgayNopFrom = request.From,
                    NgayNopTo = request.To
                });
                var tdtDeclarations = await _taxRepo.QueryToKhaiAsync(new ToKhaiFilter
                {
                    UserName = user,
                    Source = ToKhaiSourceConstants.ThueDienTu,
                    NgayNopFrom = request.From,
                    NgayNopTo = request.To
                });

                if (dvcDeclarations.Count == 0 && tdtDeclarations.Count == 0 && vouchers.Count == 0)
                    throw new InvalidOperationException("Không có tờ khai hoặc giấy nộp tiền trong khoảng ngày đã chọn.");

                exportResult = new FdiTaxExportResult
                {
                    CompanyDir = Path.Combine(output, taxCode)
                };

                var sourcesToExport = new List<(string Source, List<ToKhaiMainEntity> Declarations)>();
                if (dvcDeclarations.Count > 0 || vouchers.Count > 0)
                    sourcesToExport.Add((ToKhaiSourceConstants.DichVuCong, dvcDeclarations));
                if (tdtDeclarations.Count > 0 || vouchers.Count > 0)
                    sourcesToExport.Add((ToKhaiSourceConstants.ThueDienTu, tdtDeclarations));

                foreach (var (src, decls) in sourcesToExport)
                {
                    ct.ThrowIfCancellationRequested();
                    var part = exportService.ExportPackage(taxCode, src, request.From, request.To, decls, vouchers, output);
                    exportResult.CompanyDir = part.CompanyDir;
                    exportResult.ExcelFile = part.ExcelFile;
                    exportResult.ToKhaiCount += part.ToKhaiCount;
                    exportResult.CopiedToKhaiFiles += part.CopiedToKhaiFiles;
                    exportResult.GiayNopTienCount = Math.Max(exportResult.GiayNopTienCount, part.GiayNopTienCount);
                    exportResult.CopiedGntFiles = Math.Max(exportResult.CopiedGntFiles, part.CopiedGntFiles);
                    foreach (var w in part.Warnings)
                    {
                        if (!exportResult.Warnings.Contains(w, StringComparer.Ordinal))
                            exportResult.Warnings.Add(w);
                    }
                }
            }
            else
            {
                string source = ToKhaiSourceConstants.Normalize(rawSource);
                var declarations = await _taxRepo.QueryToKhaiAsync(new ToKhaiFilter
                {
                    UserName = user,
                    Source = source,
                    NgayNopFrom = request.From,
                    NgayNopTo = request.To
                });

                if (declarations.Count == 0 && vouchers.Count == 0)
                    throw new InvalidOperationException("Không có tờ khai hoặc giấy nộp tiền trong khoảng ngày đã chọn.");

                exportResult = exportService.ExportPackage(
                    taxCode, source, request.From, request.To, declarations, vouchers, output);
            }

            string zipName = exportAll
                ? $"{taxCode}_ThongKe_ThueDienTu_{request.From:ddMMyyyy}_{request.To:ddMMyyyy}.zip"
                : $"FDI_TDT_{taxCode}_{ToKhaiSourceConstants.Normalize(rawSource)}_{request.From:yyyyMMdd}_{request.To:yyyyMMdd}.zip";
            string zipPath = Path.Combine(temp, zipName);
            ZipFile.CreateFromDirectory(output, zipPath, CompressionLevel.Fastest, false);
            return (temp, zipPath, exportResult);
        }
        catch
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
            throw;
        }
    }

    public async Task<List<SyncHistoryEntity>> HistoryAsync(string taxCode)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        string user = await ResolveTaxUserAsync(taxCode);
        var list = await _einvoiceRepo.GetSyncHistoriesAsync(user);
        if (!user.Equals(taxCode, StringComparison.OrdinalIgnoreCase))
        {
            var extra = await _einvoiceRepo.GetSyncHistoriesAsync(taxCode);
            list = list.Concat(extra).DistinctBy(x => x.Id).OrderByDescending(x => x.CreatedAt).ToList();
        }
        return list.Where(h => string.Equals(h.Type, "TDT", StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public async Task<TaxParityReport> CompareWithReferenceAsync(string taxCode)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        var connection = _configuration.GetConnectionString("FdiEInvoiceReferencePostgres");
        if (string.IsNullOrWhiteSpace(connection))
            throw new InvalidOperationException("Chưa cấu hình ConnectionStrings:FdiEInvoiceReferencePostgres.");

        await EnsurePrimarySchemaAsync();
        string user = await ResolveTaxUserAsync(taxCode);
        var reference = new PostgresFdiRepository(connection);

        var expectedTk = await reference.QueryToKhaiAsync(new ToKhaiFilter { UserName = user });
        var actualTk = await _taxRepo.QueryToKhaiAsync(new ToKhaiFilter { UserName = user });
        var expectedGnt = await reference.QueryGiayNopTienAsync(new GiayNopTienFilter { UserName = user });
        var actualGnt = await _taxRepo.QueryGiayNopTienAsync(new GiayNopTienFilter { UserName = user });

        return FdiParityBot.CompareTaxDocuments(user, expectedTk, actualTk, expectedGnt, actualGnt);
    }

    internal static string ResolveRequiredPortal(string normalizedDocType, string accountType) =>
        normalizedDocType switch
        {
            TaxSyncDocumentTypeConstants.ToKhaiDichVuCong => TaxPortalKindConstants.DichVuCong,
            TaxSyncDocumentTypeConstants.ToKhaiThueDienTu when accountType == "CN" => TaxPortalKindConstants.CaNhan,
            _ => TaxPortalKindConstants.ThueDienTu
        };

    private async Task<string> ResolveTaxUserAsync(string taxCode, string? overrideUser = null)
    {
        if (!string.IsNullOrWhiteSpace(overrideUser)) return overrideUser.Trim();
        var comp = (await _einvoiceRepo.GetCompaniesAsync())
            .FirstOrDefault(c => c.TaxCode.Equals(taxCode, StringComparison.OrdinalIgnoreCase));
        return !string.IsNullOrWhiteSpace(comp?.TdtUsername) ? comp.TdtUsername.Trim() : taxCode;
    }

    private async Task<bool> IsOwnedByCompanyAsync(string taxCode, string recordUserName)
    {
        if (recordUserName.Equals(taxCode, StringComparison.OrdinalIgnoreCase)) return true;
        var comp = (await _einvoiceRepo.GetCompaniesAsync())
            .FirstOrDefault(c => c.TaxCode.Equals(taxCode, StringComparison.OrdinalIgnoreCase));
        return !string.IsNullOrWhiteSpace(comp?.TdtUsername)
            && recordUserName.Equals(comp.TdtUsername.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private async Task EnsurePrimarySchemaAsync()
    {
        if (_schemaEnsured || _einvoiceRepo is not PostgresFdiRepository pg) return;
        await _schemaGate.WaitAsync();
        try
        {
            if (!_schemaEnsured)
            {
                await pg.EnsureSchemaAsync();
                _schemaEnsured = true;
            }
        }
        finally { _schemaGate.Release(); }
    }

    private static string? ExtractBaseTaxCode(string? username)
    {
        if (string.IsNullOrWhiteSpace(username)) return null;
        string s = username.Trim();
        int qlIdx = s.IndexOf("-QL", StringComparison.OrdinalIgnoreCase);
        if (qlIdx > 0) s = s[..qlIdx];
        return System.Text.RegularExpressions.Regex.IsMatch(s, @"^\d{10}(-?\d{3})?$") ? s : null;
    }
}
