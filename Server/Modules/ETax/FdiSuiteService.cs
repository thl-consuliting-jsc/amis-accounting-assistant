using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AmisAssistant.Server.Modules.FdiEInvoice.Contracts;
using AmisAssistant.Server.Modules.Identity.Application;
using AmisAssistant.Server.Modules.Identity.Contracts;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;

namespace AmisAssistant.Server.Modules.FdiEInvoice;

public interface IFdiAuthResumeNotifier
{
    void NotifyGdtTokenReady(string taxCode, string token);
    void NotifyTaxPortalSessionReady(string taxCode, string portal, string sessionId);
}

public sealed record CompanyOverviewRowDto(
    string TaxCode,
    string CompanyName,
    bool HasGdtAccount,
    bool HasTdtAccount,
    int SoldCount,
    double SoldTotal,
    int SoldRegularCount,
    int SoldScoCount,
    int PurchaseCount,
    double PurchaseTotal,
    int PurchaseRegularCount,
    int PurchaseScoCount,
    int TotalInvoices,
    int MissingXmlCount,
    int CoveredMonths,
    int ToKhaiCount,
    int GntCount,
    int DvcCount,
    int TdtCount,
    int SupplierCount,
    int VerifiedSupplierCount,
    bool HasGdtToken = false,
    int RiskySuppliers = 0,
    int UncheckedSuppliers = 0);

public sealed record CompanyMonthlyOverviewDto(
    int Month,
    int Year,
    int SoldCount,
    double SoldTotal,
    int PurchaseCount,
    double PurchaseTotal,
    int MissingXmlCount,
    int ToKhaiCount,
    int GntCount);

public sealed class FdiSuiteService
{
    private readonly IEInvoiceRepository _repo;
    private readonly IHttpClientFactory _http;
    private readonly IConfiguration _configuration;
    private readonly IFdiAuthResumeNotifier? _authNotifier;
    private readonly GdtCaptchaOcrService? _captchaOcr;
    private readonly ITaxDocumentRepository? _taxRepo;
    private readonly IETaxClientSyncRelay? _syncRelay;
    private readonly CompanyVaultService? _companyVaults;
    private readonly ETaxClientSyncService? _clientSync;
    private readonly MonthlyInvoiceDrive? _monthlyDrive;

    public FdiSuiteService(
        IEInvoiceRepository repo,
        IHttpClientFactory http,
        IConfiguration configuration,
        IFdiAuthResumeNotifier? authNotifier = null,
        GdtCaptchaOcrService? captchaOcr = null,
        ITaxDocumentRepository? taxRepo = null,
        IETaxClientSyncRelay? syncRelay = null,
        CompanyVaultService? companyVaults = null,
        ETaxClientSyncService? clientSync = null,
        MonthlyInvoiceDrive? monthlyDrive = null)
    {
        _repo = repo;
        _http = http;
        _configuration = configuration;
        _authNotifier = authNotifier;
        _captchaOcr = captchaOcr;
        _taxRepo = taxRepo;
        _syncRelay = syncRelay;
        _companyVaults = companyVaults;
        _clientSync = clientSync;
        _monthlyDrive = monthlyDrive;
    }

    public static string TaxCode(string value)
    {
        value = value.Trim();
        if (!System.Text.RegularExpressions.Regex.IsMatch(value, @"^\d{10}(-?\d{3})?$"))
            throw new ArgumentException("Mã số thuế công ty không hợp lệ.");
        return value;
    }

    public static string Type(string? value, bool allowAll = false)
    {
        return value?.Trim().ToUpperInvariant() switch
        {
            "SOLD" or "OUT" => "SOLD",
            "PURCHASE" or "IN" => "PURCHASE",
            "ALL" when allowAll => "ALL",
            _ => throw new ArgumentException("Loại hóa đơn không hợp lệ.")
        };
    }

    public Task<List<CompanyAccountEntity>> CompaniesAsync() => _repo.GetCompaniesAsync();

    public async Task<NhaCungCapEntity> LookupCompanyByTaxCodeAsync(string taxCode)
    {
        taxCode = TaxCode(taxCode);
        return await new SupplierRiskService(_http.CreateClient()).LookupTaxpayerAsync(taxCode);
    }

    public async Task<CompanyAccountEntity> SaveCompanyAsync(
        string taxCode,
        string companyName,
        string? companyType = null,
        string? gdtUsername = null,
        string? gdtPassword = null,
        string? tdtUsername = null,
        string? tdtPassword = null)
    {
        taxCode = TaxCode(taxCode);
        if (string.IsNullOrWhiteSpace(companyName)) throw new ArgumentException("Thiếu tên công ty.");
        bool hasExtra = !string.IsNullOrWhiteSpace(companyType)
            || !string.IsNullOrWhiteSpace(gdtUsername)
            || !string.IsNullOrEmpty(gdtPassword)
            || !string.IsNullOrWhiteSpace(tdtUsername)
            || !string.IsNullOrEmpty(tdtPassword);

        if (hasExtra)
        {
            return await SaveCompanyCredentialsAsync(
                taxCode, companyName, companyType, gdtUsername, gdtPassword, tdtUsername, tdtPassword);
        }

        return await _repo.UpsertCompanyAsync(new CompanyAccountEntity
        {
            TaxCode = taxCode,
            CompanyName = companyName.Trim(),
            GdtUsername = taxCode
        });
    }

    public async Task<CompanyAccountEntity> SaveCompanyCredentialsAsync(
        string taxCode,
        string? companyName,
        string? companyType,
        string? gdtUsername,
        string? gdtPassword,
        string? tdtUsername,
        string? tdtPassword)
    {
        taxCode = TaxCode(taxCode);
        var existing = (await _repo.GetCompaniesAsync())
            .FirstOrDefault(c => c.TaxCode.Equals(taxCode, StringComparison.OrdinalIgnoreCase));

        string normType = string.IsNullOrWhiteSpace(companyType)
            ? (string.IsNullOrWhiteSpace(existing?.CompanyType) ? "DN" : existing.CompanyType.Trim().ToUpperInvariant())
            : companyType.Trim().ToUpperInvariant();
        if (normType != "CN" && normType != "DN") normType = "DN";

        string resolvedName = !string.IsNullOrWhiteSpace(companyName)
            ? companyName.Trim()
            : (!string.IsNullOrWhiteSpace(existing?.CompanyName) ? existing.CompanyName : $"MST {taxCode}");

        string? resolvedTdtUser = !string.IsNullOrWhiteSpace(tdtUsername)
            ? tdtUsername.Trim()
            : (!string.IsNullOrEmpty(tdtPassword) && string.IsNullOrWhiteSpace(existing?.TdtUsername)
                ? (normType == "CN" ? taxCode : $"{taxCode}-ql")
                : null);

        return await _repo.UpsertCompanyAsync(new CompanyAccountEntity
        {
            TaxCode = taxCode,
            CompanyName = resolvedName,
            CompanyType = normType,
            GdtUsername = string.IsNullOrWhiteSpace(gdtUsername)
                ? (string.IsNullOrWhiteSpace(existing?.GdtUsername) ? taxCode : existing.GdtUsername)
                : gdtUsername.Trim(),
            GdtPassword = string.IsNullOrEmpty(gdtPassword) ? null : gdtPassword,
            TdtUsername = resolvedTdtUser,
            TdtPassword = string.IsNullOrEmpty(tdtPassword) ? null : tdtPassword
        });
    }

    public async Task<(List<FdiInvoiceEntity> Items, int Total, double TotalPreTax, double TotalTax, double TotalAmount)> InvoicesWithSummaryAsync(
        string taxCode, FdiQueryRequest request)
    {
        taxCode = TaxCode(taxCode);
        var type = Type(request.Type, true);
        if (request.From > request.To) throw new ArgumentException("Khoảng ngày không hợp lệ.");
        int limit = Math.Clamp(request.Limit, 1, 500);
        int offset = Math.Max(0, request.Offset);

        List<FdiInvoiceEntity> all;
        if (type != "ALL")
        {
            all = await ReadAllAsync(Filter(taxCode, type, request, 1000, 0), false);
        }
        else
        {
            var sold = await ReadAllAsync(Filter(taxCode, "SOLD", request, 1000, 0), false);
            var purchase = await ReadAllAsync(Filter(taxCode, "PURCHASE", request, 1000, 0), false);
            all = sold.Concat(purchase).OrderByDescending(x => x.Tdlap)
                .ThenByDescending(x => x.Shdon).ThenBy(x => x.Id).ToList();
        }

        all = ApplyInvoiceSort(all, request.SortBy, request.SortDir);

        double totalPreTax = all.Sum(x => x.Tgtcthue ?? 0);
        double totalTax = all.Sum(x => x.Tgtthue ?? 0);
        double totalAmount = all.Sum(x => x.Tgtttbso ?? 0);
        var page = all.Skip(offset).Take(limit).ToList();
        return (page, all.Count, totalPreTax, totalTax, totalAmount);
    }

    private static List<FdiInvoiceEntity> ApplyInvoiceSort(
        List<FdiInvoiceEntity> items,
        string? sortBy,
        string? sortDir)
    {
        if (string.IsNullOrWhiteSpace(sortBy))
            return items;

        bool desc = string.Equals(sortDir, "desc", StringComparison.OrdinalIgnoreCase);
        IEnumerable<FdiInvoiceEntity> ordered = sortBy.Trim().ToLowerInvariant() switch
        {
            "shdon" => desc
                ? items.OrderByDescending(x => x.Shdon).ThenBy(x => x.Id)
                : items.OrderBy(x => x.Shdon).ThenBy(x => x.Id),
            "khhdon" => desc
                ? items.OrderByDescending(x => x.Khhdon ?? "", StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Id)
                : items.OrderBy(x => x.Khhdon ?? "", StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Id),
            "tdlap" => desc
                ? items.OrderByDescending(x => x.Tdlap).ThenByDescending(x => x.Shdon).ThenBy(x => x.Id)
                : items.OrderBy(x => x.Tdlap).ThenBy(x => x.Shdon).ThenBy(x => x.Id),
            "partnertaxcode" => desc
                ? items.OrderByDescending(x => (x.InvoiceType == "PURCHASE" ? x.Nbmst : x.Nmmst) ?? "", StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Id)
                : items.OrderBy(x => (x.InvoiceType == "PURCHASE" ? x.Nbmst : x.Nmmst) ?? "", StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Id),
            "tgtcthue" => desc
                ? items.OrderByDescending(x => x.Tgtcthue ?? 0).ThenBy(x => x.Id)
                : items.OrderBy(x => x.Tgtcthue ?? 0).ThenBy(x => x.Id),
            "tgtthue" => desc
                ? items.OrderByDescending(x => x.Tgtthue ?? 0).ThenBy(x => x.Id)
                : items.OrderBy(x => x.Tgtthue ?? 0).ThenBy(x => x.Id),
            "tgtttbso" => desc
                ? items.OrderByDescending(x => x.Tgtttbso ?? 0).ThenBy(x => x.Id)
                : items.OrderBy(x => x.Tgtttbso ?? 0).ThenBy(x => x.Id),
            "tthai" => desc
                ? items.OrderByDescending(x => x.Tthai).ThenBy(x => x.Id)
                : items.OrderBy(x => x.Tthai).ThenBy(x => x.Id),
            _ => items
        };

        return ordered is List<FdiInvoiceEntity> list ? list : ordered.ToList();
    }

    public async Task<(List<FdiInvoiceEntity> Items, int Total)> InvoicesAsync(string taxCode, FdiQueryRequest request)
    {
        taxCode = TaxCode(taxCode);
        var type = Type(request.Type, true);
        if (request.From > request.To) throw new ArgumentException("Khoảng ngày không hợp lệ.");
        int limit = Math.Clamp(request.Limit, 1, 500);
        int offset = Math.Max(0, request.Offset);
        if (type != "ALL")
            return await _repo.QueryInvoicesAsync(Filter(taxCode, type, request, limit, offset));

        // The two source tables are queried independently, then sorted as one result set.
        var sold = await ReadAllAsync(Filter(taxCode, "SOLD", request, 1000, 0), false);
        var purchase = await ReadAllAsync(Filter(taxCode, "PURCHASE", request, 1000, 0), false);
        var combined = sold.Concat(purchase).OrderByDescending(x => x.Tdlap)
            .ThenByDescending(x => x.Shdon).ThenBy(x => x.Id).ToList();
        return (combined.Skip(offset).Take(limit).ToList(), combined.Count);
    }

    public async Task<List<FlatInvoiceLineDto>> LinesAsync(string taxCode, FdiQueryRequest request)
    {
        taxCode = TaxCode(taxCode);
        var type = Type(request.Type, true);
        if (request.From > request.To) throw new ArgumentException("Khoảng ngày không hợp lệ.");
        var result = new List<FlatInvoiceLineDto>();
        foreach (var t in type == "ALL" ? new[] { "SOLD", "PURCHASE" } : new[] { type })
            result.AddRange(await _repo.QueryFlatLinesAsync(Filter(taxCode, t, request, 5000, 0)));
        return result;
    }

    public async Task<FdiInvoiceEntity?> InvoiceAsync(string taxCode, string id)
    {
        taxCode = TaxCode(taxCode);
        var invoice = await _repo.GetInvoiceByIdAsync(id);
        return invoice != null && invoice.CompanyTaxCode.Equals(taxCode, StringComparison.OrdinalIgnoreCase)
            ? invoice : null;
    }

    public async Task<bool> UpdateFlagsAsync(string taxCode, string id, bool? rejected, bool? nonDeductible, bool? notForDeclaration)
    {
        taxCode = TaxCode(taxCode);
        if (await InvoiceAsync(taxCode, id) == null) return false;
        var ok = await _repo.UpdateInvoiceFlagsAsync(id, rejected, nonDeductible, notForDeclaration);
        if (ok && _clientSync != null && await InvoiceAsync(taxCode, id) is { } updatedInv)
        {
            await _clientSync.PublishInvoicesDeltaAsync(taxCode, [updatedInv]);
        }
        return ok;
    }

    public async Task<(int Inserted, int Updated, int Parsed)> ImportAsync(
        string taxCode, IEnumerable<(string Name, Stream Content)> files)
    {
        taxCode = TaxCode(taxCode);
        var storage = Path.Combine(AppContext.BaseDirectory, "FdiEInvoiceData", "XmlStorage", taxCode);
        var parser = new XmlInvoiceParser();
        var invoices = new List<FdiInvoiceEntity>();
        foreach (var (name, content) in files)
        {
            if (Path.GetExtension(name).ToLowerInvariant() is not (".xml" or ".zip"))
                throw new ArgumentException("Chỉ chấp nhận tệp XML hoặc ZIP.");
            invoices.AddRange(parser.ParseFromStream(content, Path.GetFileName(name), taxCode, storage));
        }
        var (inserted, updated) = await _repo.UpsertInvoicesAsync(taxCode, invoices);
        if (invoices.Count > 0 && _clientSync != null)
        {
            await _clientSync.PublishInvoicesDeltaAsync(taxCode, invoices);
        }
        await _repo.AddSyncHistoryAsync(new SyncHistoryEntity
        {
            CompanyTaxCode = taxCode, Type = "HDDT", DocumentTye = "IMPORT_XML",
            DateFrom = DateTime.Today, DateTo = DateTime.Today,
            TotalDocument = invoices.Count, SyncedDocument = inserted + updated,
            Description = $"Nhập XML/ZIP: {inserted} mới, {updated} cập nhật."
        });
        if (invoices.Count > 0 && _clientSync != null)
        {
            await _clientSync.PublishSyncHistoriesSnapshotAsync(taxCode);
        }
        return (inserted, updated, invoices.Count);
    }

    public Task<(bool Success, string Key, string Svg, string Message)> CaptchaAsync() =>
        Gdt().GetCaptchaAsync();

    public async Task<(bool Success, string Token, string Message)> LoginAsync(FdiLoginRequest request, CancellationToken ct = default)
    {
        var (success, token, message) = await Gdt().AuthenticateAsync(
            request.Username, request.Password, request.CaptchaKey, request.CaptchaValue, ct);

        if (success && !string.IsNullOrWhiteSpace(token))
        {
            string? candidateMst = !string.IsNullOrWhiteSpace(request.TaxCode) ? request.TaxCode.Trim() : request.Username.Trim();
            if (System.Text.RegularExpressions.Regex.IsMatch(candidateMst, @"^\d{10}(-?\d{3})?$"))
            {
                await _repo.UpsertCompanyAsync(new CompanyAccountEntity
                {
                    TaxCode = candidateMst,
                    CompanyName = $"MST {candidateMst}",
                    GdtUsername = request.Username.Trim(),
                    GdtPassword = string.IsNullOrEmpty(request.Password) ? null : request.Password,
                    SavedToken = token.Trim(),
                    TokenUpdatedAt = DateTime.UtcNow
                });
                await _repo.SaveCompanyTokenAsync(candidateMst, token.Trim());
                if (!request.SuppressAutoResume)
                    _authNotifier?.NotifyGdtTokenReady(candidateMst, token.Trim());
            }
        }

        return (success, token, message);
    }

    public async Task<(string? Token, string Error)> TryAutoAcquireGdtTokenAsync(
        string taxCode,
        CompanyAccountEntity? company = null,
        Action<string>? progress = null,
        CancellationToken ct = default)
    {
        taxCode = TaxCode(taxCode);
        company ??= (await _repo.GetCompaniesAsync())
            .FirstOrDefault(c => c.TaxCode.Equals(taxCode, StringComparison.OrdinalIgnoreCase));

        string password = company?.GdtPassword ?? "";
        if (string.IsNullOrWhiteSpace(password))
            return (null, "Chưa lưu mật khẩu GDT cho công ty; vui lòng vào Cài đặt tài khoản hoặc đăng nhập GDT một lần.");

        if (_captchaOcr == null)
            return (null, "Chưa cấu hình dịch vụ nhận diện CAPTCHA trên Server.");

        string username = string.IsNullOrWhiteSpace(company?.GdtUsername)
            ? taxCode : company!.GdtUsername!.Trim();
        var gdt = Gdt();
        const int maxCaptchaAttempts = 3;

        for (int attempt = 1; attempt <= maxCaptchaAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Invoke($"Đang lấy CAPTCHA và tự đăng nhập GDT ({attempt}/{maxCaptchaAttempts})...");
            try
            {
                var (ok, key, svg, msg) = await gdt.GetCaptchaAsync(ct);
                if (!ok || string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(svg))
                    continue;

                string answer = (await _captchaOcr.RecognizeSvgAsync(svg, ct)).Trim();
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(answer))
                    continue;

                var (success, freshToken, authMsg) = await gdt.AuthenticateAsync(username, password, key, answer, ct);
                ct.ThrowIfCancellationRequested();
                if (success && !string.IsNullOrWhiteSpace(freshToken))
                {
                    string clean = freshToken.Trim();
                    await _repo.SaveCompanyTokenAsync(taxCode, clean);
                    if (company != null)
                    {
                        company.SavedToken = clean;
                        company.TokenUpdatedAt = DateTime.UtcNow;
                    }
                    progress?.Invoke("Đã tự động đăng nhập GDT thành công; bắt đầu tải hóa đơn...");
                    return (clean, "");
                }

                bool wrongCaptcha = authMsg.Contains("captcha", StringComparison.OrdinalIgnoreCase) ||
                                    authMsg.Contains("mã xác thực", StringComparison.OrdinalIgnoreCase);
                if (!wrongCaptcha)
                    return (null, $"Cổng GDT từ chối đăng nhập ({authMsg}); vui lòng kiểm tra lại mật khẩu GDT đã lưu.");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return (null, $"Không tự đăng nhập được GDT: {ex.Message}");
            }
        }

        return (null, "Không giải/xác thực được CAPTCHA GDT tự động sau 3 lần thử.");
    }

    public async Task<(int Fetched, int Inserted, int Updated, List<string> Warnings)> SyncAsync(
        string taxCode,
        FdiSyncRequest request,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var detailed = await SyncDetailedAsync(taxCode, request, progress, ct);
        return (detailed.Invoices.Count, detailed.Inserted, detailed.Updated, detailed.Warnings);
    }

    public async Task<(List<FdiInvoiceEntity> Invoices, int Inserted, int Updated, List<string> Warnings, GdtDetailedFetchResult FetchResult)> SyncDetailedAsync(
        string taxCode,
        FdiSyncRequest request,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        taxCode = TaxCode(taxCode);
        var selection = request.ResolveSelection();
        if (string.IsNullOrWhiteSpace(request.Token)) throw new ArgumentException("Thiếu token GDT.");
        if (request.From.Date > request.To.Date || request.To.Date > DateTime.Today)
            throw new ArgumentException("Khoảng đồng bộ không hợp lệ.");

        string historyType = selection.SoldRegular || selection.SoldSco
            ? (selection.PurchaseRegular || selection.PurchaseSco ? "ALL" : "SOLD")
            : "PURCHASE";

        var storage = Path.Combine(AppContext.BaseDirectory, "FdiEInvoiceData", "XmlStorage", taxCode);

        HashSet<string>? alreadyComplete = null;
        if (!request.ForceRefresh)
        {
            alreadyComplete = await BuildAlreadyCompleteInvoiceKeysAsync(taxCode, selection, request.From, request.To);
        }

        bool wantLines = selection.SyncDepth == FdiSyncDepthConstants.Full && request.IncludeLines;
        bool wantXml = selection.SyncDepth == FdiSyncDepthConstants.Full && request.DownloadXml;

        var detailed = await Gdt().FetchInvoicesByStreamsAsync(
            request.Token, taxCode, request.From, request.To, selection,
            wantLines, wantXml, storage, alreadyComplete, progress, ct);

        ct.ThrowIfCancellationRequested();
        var (inserted, updated) = await _repo.UpsertInvoicesAsync(taxCode, detailed.Invoices);
        if (detailed.Invoices.Count > 0)
        {
            await PublishAndArchiveSyncedInvoicesAsync(taxCode, detailed.Invoices, detailed.Warnings, ct);
        }
        await _repo.SaveCompanyTokenAsync(taxCode, request.Token.Trim());

        if (_repo is ISyncScheduleRepository scheduleRepo && detailed.StreamOutcomes.Count > 0)
        {
            string recordedDepth = selection.SyncDepth == FdiSyncDepthConstants.StatusOnly
                ? FdiSyncDepthConstants.StatusOnly
                : (wantLines && wantXml ? FdiSyncDepthConstants.Full : FdiSyncDepthConstants.HeaderOnly);

            var coverageBatch = detailed.StreamOutcomes
                .Where(o => !(selection.SyncDepth == FdiSyncDepthConstants.StatusOnly && o.Succeeded))
                .Select(o => new SyncCoverageEntry
                {
                    CompanyTaxCode = taxCode,
                    Stream = o.Stream,
                    DateFrom = request.From.Date,
                    DateTo = request.To.Date,
                    SyncDepth = recordedDepth,
                    Status = o.Succeeded ? "COMPLETED" : (o.FetchedCount > 0 ? "PARTIAL" : "FAILED"),
                    FetchedCount = o.FetchedCount,
                    ErrorMessage = o.ErrorMessage
                })
                .ToList();

            if (coverageBatch.Count > 0)
                await scheduleRepo.UpsertCoverageBatchAsync(coverageBatch);
        }

        if (request.AutoVerifySuppliers && (selection.PurchaseRegular || selection.PurchaseSco) && detailed.Invoices.Count > 0)
        {
            await _repo.ExtractSuppliersFromInvoicesAsync(taxCode, request.From.Date, request.To.Date);
            if (_clientSync != null)
            {
                await _clientSync.PublishSuppliersSnapshotAsync(taxCode, ct);
            }
        }

        bool hasError = detailed.Warnings.Any(x => !x.StartsWith("OK ", StringComparison.OrdinalIgnoreCase));
        if (_monthlyDrive != null && detailed.StreamOutcomes.Any(o => o.Succeeded || o.FetchedCount > 0))
        {
            var warning = await _monthlyDrive.PublishAsync(taxCode, request.From, request.To,
                filter => ReadAllAsync(filter, true), CancellationToken.None);
            if (warning != null) detailed.Warnings.Add(warning);
        }
        string streamDesc = string.Join(", ", selection.EnabledStreams().Select(FdiSyncStreamConstants.DisplayName));
        string summary = detailed.Warnings.Count > 0
            ? $"[{streamDesc}] {string.Join(" | ", detailed.Warnings)}"
            : $"[{streamDesc}] Hoàn tất ({selection.SyncDepth}).";

        await _repo.AddSyncHistoryAsync(new SyncHistoryEntity
        {
            CompanyTaxCode = taxCode, Type = "HDDT", DocumentTye = historyType,
            DateFrom = request.From, DateTo = request.To,
            TotalDocument = detailed.Invoices.Count, SyncedDocument = inserted + updated,
            Status = hasError ? "ERROR" : "COMPLETED",
            Description = summary
        });
        if (_clientSync != null)
        {
            await _clientSync.PublishSyncHistoriesSnapshotAsync(taxCode, ct);
        }
        return (detailed.Invoices, inserted, updated, detailed.Warnings, detailed);
    }

    private async Task PublishAndArchiveSyncedInvoicesAsync(
        string taxCode,
        List<FdiInvoiceEntity> invoices,
        List<string> warnings,
        CancellationToken ct)
    {
        byte[] gzBytes;
        if (_clientSync is not null)
        {
            var published = await _clientSync.PublishInvoicesDeltaAsync(taxCode, invoices, ct);
            gzBytes = published.CompressedBytes;
        }
        else
        {
            var payloadObj = new
            {
                envelopeVersion = 2,
                minSchemaVersion = ETaxClientSyncService.CurrentSchemaVersion,
                moduleId = "etax",
                companyTaxCode = taxCode,
                streamKey = ETaxClientStreamKeys.Invoices,
                operation = ETaxSyncOperations.Upsert,
                createdAtUtc = DateTime.UtcNow,
                rowCount = invoices.Count,
                rows = invoices.Select(ETaxClientSyncService.MapInvoiceToClientRow).ToList()
            };

            var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(payloadObj);
            using (var ms = new MemoryStream())
            {
                using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                {
                    gz.Write(jsonBytes, 0, jsonBytes.Length);
                }
                gzBytes = ms.ToArray();
            }

            var sha256 = Convert.ToHexString(SHA256.HashData(gzBytes)).ToLowerInvariant();
            if (_syncRelay is not null)
            {
                var envelope = new ETaxSyncEnvelope(
                    EnvelopeVersion: 2,
                    MinSchemaVersion: ETaxClientSyncService.CurrentSchemaVersion,
                    ModuleId: "etax",
                    CompanyTaxCode: taxCode,
                    StreamKey: ETaxClientStreamKeys.Invoices,
                    SequenceNumber: 0,
                    CreatedAtUtc: DateTime.UtcNow,
                    PayloadSha256: sha256,
                    RowCount: invoices.Count,
                    CompressedPayloadBase64: Convert.ToBase64String(gzBytes),
                    Operation: ETaxSyncOperations.Upsert);
                await _syncRelay.PublishPackageAsync(envelope, ct);
            }
        }

        if (_companyVaults?.GetVaultStatus(taxCode) is { IsConnected: true })
        {
            try
            {
                var fileName = $"ETax_Sync_{taxCode}_{DateTime.UtcNow:yyyyMMdd_HHmmss}.json.gz";
                await using var stream = new MemoryStream(gzBytes, writable: false);
                await _companyVaults.UploadDriveFileAsync(
                    taxCode,
                    DriveVaultCategories.PgliteSnapshots,
                    fileName,
                    "application/gzip",
                    stream,
                    "etax-sync",
                    null,
                    ct);
            }
            catch (Exception ex)
            {
                warnings.Add($"Đã đẩy vào PGlite nhưng chưa sao lưu được lên Google Drive: {ex.Message}");
            }
        }
    }

    private async Task<HashSet<string>> BuildAlreadyCompleteInvoiceKeysAsync(
        string taxCode, GdtStreamSelection selection, DateTime from, DateTime to)
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var types = new List<string>(2);
        if (selection.SoldRegular || selection.SoldSco) types.Add("SOLD");
        if (selection.PurchaseRegular || selection.PurchaseSco) types.Add("PURCHASE");

        foreach (string invType in types)
        {
            var existing = await ReadAllAsync(new InvoiceFilter
            {
                CompanyTaxCode = taxCode,
                InvoiceType = invType,
                DateFrom = from.Date,
                DateTo = to.Date,
                Limit = 1000
            }, false);

            foreach (var inv in existing)
            {
                if (!string.IsNullOrWhiteSpace(inv.FolderUrl) &&
                    !string.IsNullOrWhiteSpace(inv.FileName) &&
                    File.Exists(Path.Combine(inv.FolderUrl, inv.FileName)))
                {
                    keys.Add(GdtPortalClient.InvoiceKey(inv));
                }
            }
        }
        return keys;
    }

    public Task RecordSyncFailureAsync(string taxCode, FdiSyncRequest request, string error)
    {
        var sel = request.ResolveSelection();
        string docType = sel.SoldRegular || sel.SoldSco
            ? (sel.PurchaseRegular || sel.PurchaseSco ? "ALL" : "SOLD")
            : "PURCHASE";
        return _repo.AddSyncHistoryAsync(new SyncHistoryEntity
        {
            CompanyTaxCode = TaxCode(taxCode), Type = "HDDT", DocumentTye = docType,
            DateFrom = request.From, DateTo = request.To, TotalDocument = 0, SyncedDocument = 0,
            Status = "ERROR", Description = error
        });
    }

    public Task<List<NhaCungCapEntity>> SuppliersAsync(string taxCode, string? search = null) =>
        _repo.GetSuppliersAsync(TaxCode(taxCode), search);

    public async Task<int> ExtractSuppliersAsync(string taxCode)
    {
        taxCode = TaxCode(taxCode);
        int count = await _repo.ExtractSuppliersFromInvoicesAsync(taxCode);
        if (_clientSync != null)
        {
            await _clientSync.PublishSuppliersSnapshotAsync(taxCode);
        }
        return count;
    }

    public async Task<(int Checked, int Risky)> VerifySuppliersAsync(string taxCode, bool onlyMissing = false)
    {
        taxCode = TaxCode(taxCode);
        (int Checked, int Risky) result;
        if (!onlyMissing)
        {
            result = await new SupplierRiskService(_http.CreateClient()).BatchVerifyAsync(_repo, taxCode);
        }
        else
        {
            var all = await _repo.GetSuppliersAsync(taxCode);
            var missing = all.Where(x => string.IsNullOrWhiteSpace(x.Status)).ToList();
            if (missing.Count == 0) return (0, 0);
            result = await new SupplierRiskService(_http.CreateClient()).BatchVerifyAsync(_repo, taxCode);
        }

        if (_clientSync != null)
        {
            await _clientSync.PublishSuppliersSnapshotAsync(taxCode);
        }
        return result;
    }

    public async Task<(int Extracted, int Checked, int Risky)> SyncSuppliersByDateAsync(
        string taxCode, DateTime from, DateTime to, bool onlyMissing = false)
    {
        taxCode = TaxCode(taxCode);
        if (from.Date > to.Date) throw new ArgumentException("Khoảng ngày không hợp lệ.");
        int extracted = await _repo.ExtractSuppliersFromInvoicesAsync(taxCode, from.Date, to.Date);
        var (checkedCount, riskyCount) = await VerifySuppliersAsync(taxCode, onlyMissing);
        if (checkedCount == 0 && extracted > 0 && _clientSync != null)
        {
            await _clientSync.PublishSuppliersSnapshotAsync(taxCode);
        }
        return (extracted, checkedCount, riskyCount);
    }

    public Task<List<SyncHistoryEntity>> HistoryAsync(string taxCode) =>
        _repo.GetSyncHistoriesAsync(TaxCode(taxCode));

    public async Task<(string Directory, string ZipPath, ExportPipelineResult Result)> ExportAsync(
        string taxCode, FdiExportRequest request, CancellationToken ct)
    {
        taxCode = TaxCode(taxCode);
        var type = Type(request.Type, true);
        if (request.From.Date > request.To.Date) throw new ArgumentException("Khoảng ngày không hợp lệ.");
        var sold = type is "ALL" or "SOLD"
            ? await ReadAllAsync(new InvoiceFilter { CompanyTaxCode = taxCode, InvoiceType = "SOLD",
                DateFrom = request.From, DateTo = request.To, Limit = 1000 }, true) : [];
        var purchase = type is "ALL" or "PURCHASE"
            ? await ReadAllAsync(new InvoiceFilter { CompanyTaxCode = taxCode, InvoiceType = "PURCHASE",
                DateFrom = request.From, DateTo = request.To, Limit = 1000 }, true) : [];
        if (sold.Count + purchase.Count == 0)
            throw new InvalidOperationException("Không có hóa đơn trong khoảng ngày đã chọn.");

        var relatedSold = sold.Count > 0
            ? await _repo.QueryRelatedInvoicesAsync(taxCode, "SOLD", sold.Select(x => x.Id).ToArray()) : [];
        var relatedPurchase = purchase.Count > 0
            ? await _repo.QueryRelatedInvoicesAsync(taxCode, "PURCHASE", purchase.Select(x => x.Id).ToArray()) : [];

        // Kết xuất trực tiếp từ dữ liệu đã đồng bộ sẵn trong CSDL & kho XML cục bộ (tức thì, không gọi lại API cổng Thuế khi tải file).
        var soldDtos = sold.Select(x => x.ToDto()).ToList();
        var purchaseDtos = purchase.Select(x => x.ToDto()).ToList();
        var relatedSoldDtos = relatedSold.Select(x => x.ToDto()).ToList();
        var relatedPurchaseDtos = relatedPurchase.Select(x => x.ToDto()).ToList();
        AttachRelatedRefs(soldDtos, relatedSoldDtos);
        AttachRelatedRefs(purchaseDtos, relatedPurchaseDtos);
        await EnrichOriginalRefsAsync(taxCode, soldDtos.Concat(purchaseDtos));

        var temp = Path.Combine(Path.GetTempPath(), "fdi-web-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var output = Path.Combine(temp, "files");
            var result = await new FdiExportPipelineService().ExecuteFullExportAsync(
                taxCode, type, request.From, request.To, output,
                request.IncludeHtml, request.IncludeXml, request.IncludePdf,
                purchaseDtos, soldDtos, ct: ct);
            var zip = Path.Combine(temp, $"FDI_{taxCode}_{request.From:yyyyMMdd}_{request.To:yyyyMMdd}.zip");
            ZipFile.CreateFromDirectory(result.CompanyDir, zip, CompressionLevel.Fastest, false);
            return (temp, zip, result);
        }
        catch
        {
            Directory.Delete(temp, true);
            throw;
        }
    }

    private GdtPortalClient Gdt() => new(_http.CreateClient(), new XmlInvoiceParser(),
        _captchaOcr == null ? null : svg => _captchaOcr.RecognizeSvgAsync(svg), _http.CreateClient());

    public async Task<ParityReport> CompareWithReferenceAsync(string taxCode)
    {
        taxCode = TaxCode(taxCode);
        var connection = _configuration.GetConnectionString("FdiEInvoiceReferencePostgres");
        if (string.IsNullOrWhiteSpace(connection))
            throw new InvalidOperationException("Chưa cấu hình ConnectionStrings:FdiEInvoiceReferencePostgres.");
        var reference = new PostgresFdiRepository(connection);
        var expected = new List<FdiInvoiceEntity>();
        var actual = new List<FdiInvoiceEntity>();
        foreach (var type in new[] { "SOLD", "PURCHASE" })
        {
            var query = new InvoiceFilter { CompanyTaxCode = taxCode, InvoiceType = type, Limit = 1000 };
            expected.AddRange(await ReadAllAsync(reference, query, true));
            actual.AddRange(await ReadAllAsync(_repo, query, true));
        }
        return FdiParityBot.CompareInvoices(taxCode, expected, actual);
    }

    private static InvoiceFilter Filter(string taxCode, string type, FdiQueryRequest q, int limit, int offset) => new()
    {
        CompanyTaxCode = taxCode, InvoiceType = type,
        DateFrom = q.From, DateTo = q.To,
        PartnerMst = q.PartnerTaxCode, BuyerCccd = q.BuyerCccd,
        Tthai = q.InvoiceState, Ttxly = q.ProcessingStatus,
        Khmshdon = q.TemplateCode, Khhdon = q.Symbol, Shdon = q.InvoiceNumber,
        OnlyUyNhiem = q.OnlyAuthorized, Limit = limit, Offset = offset
    };

    private async Task<List<FdiInvoiceEntity>> ReadAllAsync(InvoiceFilter filter, bool lines)
        => await ReadAllAsync(_repo, filter, lines);

    private static async Task<List<FdiInvoiceEntity>> ReadAllAsync(
        IEInvoiceRepository repo, InvoiceFilter filter, bool lines)
    {
        var result = new List<FdiInvoiceEntity>();
        while (true)
        {
            filter.Offset = result.Count;
            var (page, total) = await repo.QueryInvoicesAsync(filter, lines);
            result.AddRange(page);
            if (result.Count >= total) return result;
            if (page.Count == 0) throw new InvalidOperationException("Truy vấn dừng trước khi đọc đủ hóa đơn.");
        }
    }

    private static void AttachRelatedRefs(List<FdiInvoiceDto> period, List<FdiInvoiceDto> related)
    {
        var all = period.Concat(related).GroupBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.First()).ToList();
        foreach (var invoice in all.Where(x => !string.IsNullOrWhiteSpace(x.RelativeInvoiceGroupId)))
            invoice.RelativeInvoices = all.Where(x => x.Id != invoice.Id &&
                x.RelativeInvoiceGroupId == invoice.RelativeInvoiceGroupId)
                .Select(x => new FdiRelativeInvoiceRefDto
                { Id = x.Id, Shdon = x.Shdon, Shdgoc = x.Shdgoc, Tdlap = x.Tdlap, Tthai = x.Tthai }).ToList();
    }

    public async Task<List<CompanyOverviewRowDto>> GetOverviewRowsAsync(int year)
    {
        var companies = await _repo.GetCompaniesAsync();
        var from = new DateTime(year, 1, 1);
        var to = new DateTime(year, 12, 31);
        var result = new List<CompanyOverviewRowDto>();

        foreach (var company in companies)
        {
            var sold = await ReadAllAsync(new InvoiceFilter
            {
                CompanyTaxCode = company.TaxCode, InvoiceType = "SOLD",
                DateFrom = from, DateTo = to, Limit = 1000
            }, false);
            var purchase = await ReadAllAsync(new InvoiceFilter
            {
                CompanyTaxCode = company.TaxCode, InvoiceType = "PURCHASE",
                DateFrom = from, DateTo = to, Limit = 1000
            }, false);

            var all = sold.Concat(purchase).ToList();
            int missingXml = all.Count(x => string.IsNullOrWhiteSpace(x.FolderUrl));
            int coveredMonths = all.Where(x => x.Tdlap.HasValue).Select(x => x.Tdlap!.Value.Month).Distinct().Count();
            int soldSco = sold.Count(x => x.Ttxly == 8);
            int purchaseSco = purchase.Count(x => x.Ttxly == 8);

            var toKhaiList = _taxRepo != null
                ? await _taxRepo.QueryToKhaiAsync(new ToKhaiFilter { UserName = company.TaxCode, NgayNopFrom = from, NgayNopTo = to })
                : new List<ToKhaiMainEntity>();
            var gntList = _taxRepo != null
                ? await _taxRepo.QueryGiayNopTienAsync(new GiayNopTienFilter { UserName = company.TaxCode, NgayLapGNTFrom = from, NgayLapGNTTo = to })
                : new List<GiayNopTienEntity>();
            var suppliers = await _repo.GetSuppliersAsync(company.TaxCode, null);

            result.Add(new CompanyOverviewRowDto(
                TaxCode: company.TaxCode,
                CompanyName: company.CompanyName,
                HasGdtAccount: !string.IsNullOrWhiteSpace(company.GdtUsername),
                HasTdtAccount: !string.IsNullOrWhiteSpace(company.TdtUsername),
                SoldCount: sold.Count,
                SoldTotal: sold.Sum(x => x.Tgtttbso ?? 0),
                SoldRegularCount: sold.Count - soldSco,
                SoldScoCount: soldSco,
                PurchaseCount: purchase.Count,
                PurchaseTotal: purchase.Sum(x => x.Tgtttbso ?? 0),
                PurchaseRegularCount: purchase.Count - purchaseSco,
                PurchaseScoCount: purchaseSco,
                TotalInvoices: all.Count,
                MissingXmlCount: missingXml,
                CoveredMonths: coveredMonths,
                ToKhaiCount: toKhaiList.Count,
                GntCount: gntList.Count,
                DvcCount: toKhaiList.Count(x => x.Source == ToKhaiSourceConstants.DichVuCong),
                TdtCount: toKhaiList.Count(x => x.Source == ToKhaiSourceConstants.ThueDienTu),
                SupplierCount: suppliers.Count,
                VerifiedSupplierCount: suppliers.Count(x => !string.IsNullOrWhiteSpace(x.Status)),
                HasGdtToken: !string.IsNullOrWhiteSpace(company.SavedToken),
                RiskySuppliers: suppliers.Count(x => !string.IsNullOrWhiteSpace(x.Status) && !x.Status.Contains("đang hoạt động", StringComparison.OrdinalIgnoreCase)),
                UncheckedSuppliers: suppliers.Count(x => string.IsNullOrWhiteSpace(x.Status))));
        }

        return result;
    }

    public async Task<List<CompanyMonthlyOverviewDto>> GetCompanyMonthlyOverviewAsync(string taxCode, int year)
    {
        taxCode = TaxCode(taxCode);
        var from = new DateTime(year, 1, 1);
        var to = new DateTime(year, 12, 31);
        var sold = await ReadAllAsync(new InvoiceFilter
        {
            CompanyTaxCode = taxCode, InvoiceType = "SOLD",
            DateFrom = from, DateTo = to, Limit = 1000
        }, false);
        var purchase = await ReadAllAsync(new InvoiceFilter
        {
            CompanyTaxCode = taxCode, InvoiceType = "PURCHASE",
            DateFrom = from, DateTo = to, Limit = 1000
        }, false);
        var toKhaiList = _taxRepo != null
            ? await _taxRepo.QueryToKhaiAsync(new ToKhaiFilter { UserName = taxCode, NgayNopFrom = from, NgayNopTo = to })
            : new List<ToKhaiMainEntity>();
        var gntList = _taxRepo != null
            ? await _taxRepo.QueryGiayNopTienAsync(new GiayNopTienFilter { UserName = taxCode, NgayLapGNTFrom = from, NgayLapGNTTo = to })
            : new List<GiayNopTienEntity>();

        var rows = new List<CompanyMonthlyOverviewDto>(12);
        for (int month = 1; month <= 12; month++)
        {
            var mSold = sold.Where(x => x.Tdlap?.Month == month).ToList();
            var mPurchase = purchase.Where(x => x.Tdlap?.Month == month).ToList();
            var mAll = mSold.Concat(mPurchase).ToList();
            rows.Add(new CompanyMonthlyOverviewDto(
                Month: month,
                Year: year,
                SoldCount: mSold.Count,
                SoldTotal: mSold.Sum(x => x.Tgtttbso ?? 0),
                PurchaseCount: mPurchase.Count,
                PurchaseTotal: mPurchase.Sum(x => x.Tgtttbso ?? 0),
                MissingXmlCount: mAll.Count(x => string.IsNullOrWhiteSpace(x.FolderUrl)),
                ToKhaiCount: toKhaiList.Count(x => x.NgayNop.Month == month),
                GntCount: gntList.Count(x => x.NgayLapGNT.Month == month)));
        }
        return rows;
    }

    private async Task EnrichOriginalRefsAsync(string taxCode, IEnumerable<FdiInvoiceDto> invoices)
    {
        foreach (var invoice in invoices.Where(x => x.Tthai is 2 or 3 &&
            x.Shdgoc.HasValue && x.RelativeInvoices.Count == 0))
        {
            var (candidates, _) = await _repo.QueryInvoicesAsync(new InvoiceFilter
            {
                CompanyTaxCode = taxCode, InvoiceType = invoice.InvoiceType,
                Shdon = invoice.Shdgoc, Khhdon = invoice.Khhdgoc, Limit = 1000
            });
            var original = candidates.FirstOrDefault(x =>
                string.Equals(x.Nbmst, invoice.Nbmst, StringComparison.OrdinalIgnoreCase));
            if (original != null)
                invoice.RelativeInvoices.Add(new FdiRelativeInvoiceRefDto
                { Id = original.Id, Shdon = original.Shdon, Tdlap = original.Tdlap, Tthai = original.Tthai });
        }
    }
}
