using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AmisAssistant.Server.Modules.FdiEInvoice.Contracts;
using AmisAssistant.Server.Modules.Identity.Application;
using AmisAssistant.Server.Modules.Identity.Contracts;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using FdiEInvoice.Core.Services.OriginalInvoice;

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
    private readonly FdiSyncRetryQueueService? _retryQueue;
    private readonly OriginalInvoiceDownloadService? _originalPdfDownloader;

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
        MonthlyInvoiceDrive? monthlyDrive = null,
        FdiSyncRetryQueueService? retryQueue = null,
        OriginalInvoiceDownloadService? originalPdfDownloader = null)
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
        _retryQueue = retryQueue;
        _originalPdfDownloader = originalPdfDownloader;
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

    public Task<List<OriginalInvoiceSettingEntity>> OriginalInvoiceSettingsAsync(string taxCode) =>
        _repo.GetOriginalInvoiceSettingsAsync(TaxCode(taxCode));

    public Task<OriginalInvoiceSettingEntity?> OriginalInvoiceSettingForSellerAsync(string taxCode, string? sellerTaxCode) =>
        string.IsNullOrWhiteSpace(sellerTaxCode)
            ? Task.FromResult<OriginalInvoiceSettingEntity?>(null)
            : _repo.GetOriginalInvoiceSettingAsync(TaxCode(taxCode), sellerTaxCode.Trim());

    public async Task<OriginalInvoiceSettingEntity> SaveOriginalInvoiceSettingAsync(
        string taxCode, string sellerTaxCode, string? provider, string lookupUrl)
    {
        taxCode = TaxCode(taxCode);
        sellerTaxCode = TaxCode(sellerTaxCode);
        string url = (lookupUrl ?? "").Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new ArgumentException("Đường dẫn tra cứu phải bắt đầu bằng https:// hoặc http://.");

        var entity = new OriginalInvoiceSettingEntity
        {
            CompanyTaxCode = taxCode,
            SellerTaxCode = sellerTaxCode,
            Provider = string.IsNullOrWhiteSpace(provider) ? null : provider.Trim(),
            LookupUrl = uri.ToString(),
            UpdatedAt = DateTime.UtcNow
        };
        await _repo.UpsertOriginalInvoiceSettingAsync(entity);
        return entity;
    }

    public async Task<OriginalPdfBatchSummary> SyncOriginalPdfsForInvoicesAsync(
        string taxCode,
        IReadOnlyList<FdiInvoiceEntity> invoices,
        bool forceRedownload = false,
        CancellationToken ct = default)
    {
        taxCode = TaxCode(taxCode);
        if (_originalPdfDownloader == null || invoices.Count == 0)
            return new OriginalPdfBatchSummary(0, 0, 0, 0, 0);

        var freshList = new List<FdiInvoiceEntity>(invoices.Count);
        foreach (var inv in invoices)
        {
            var fromDb = !string.IsNullOrWhiteSpace(inv.Id) ? await _repo.GetInvoiceByIdAsync(inv.Id) : null;
            freshList.Add(fromDb ?? inv);
        }

        var downloadedPayloads = new System.Collections.Concurrent.ConcurrentBag<(FdiInvoiceEntity Invoice, byte[] PdfBytes, string FileName, string Provider)>();
        var touchedInvoices = new System.Collections.Concurrent.ConcurrentBag<FdiInvoiceEntity>();

        var summary = await _originalPdfDownloader.DownloadBatchAsync(
            freshList,
            async (inv, result) =>
            {
                if (result.Success && result.PdfBytes != null)
                {
                    string fileName = result.FileName ?? OriginalInvoiceMetadataExtractor.BuildCanonicalPdfFileName(inv);
                    string provider = result.ProviderKey ?? inv.OriginalPdfProvider ?? "";
                    SaveOriginalPdfLocalCache(taxCode, fileName, result.PdfBytes);
                    downloadedPayloads.Add((inv, result.PdfBytes, fileName, provider));
                }
                else
                {
                    string status = result.Unsupported ? OriginalPdfStatuses.Unsupported : OriginalPdfStatuses.Failed;
                    await _repo.UpdateOriginalPdfMetadataAsync(
                        inv.Id, status, result.ProviderKey ?? inv.OriginalPdfProvider,
                        null, null, null, result.Error);
                    inv.OriginalPdfStatus = status;
                    inv.OriginalPdfProvider = result.ProviderKey ?? inv.OriginalPdfProvider;
                    inv.OriginalPdfError = result.Error;
                    inv.OriginalPdfUpdatedAt = DateTime.UtcNow;
                    touchedInvoices.Add(inv);
                }
            },
            forceRedownload,
            maxParallelism: 4,
            ct: ct);

        var payloadList = downloadedPayloads.ToList();
        if (payloadList.Count > 0)
        {
            Dictionary<string, string> driveIds = _monthlyDrive != null
                ? await _monthlyDrive.PublishOriginalInvoicePdfsBatchAsync(
                    taxCode,
                    payloadList.Select(p => (p.Invoice, p.PdfBytes, p.FileName)).ToList(),
                    ct)
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var p in payloadList)
            {
                driveIds.TryGetValue(p.Invoice.Id, out var driveId);
                await _repo.UpdateOriginalPdfMetadataAsync(
                    p.Invoice.Id,
                    OriginalPdfStatuses.Downloaded,
                    p.Provider,
                    driveId,
                    p.FileName,
                    p.PdfBytes.LongLength,
                    null);
                p.Invoice.OriginalPdfStatus = OriginalPdfStatuses.Downloaded;
                p.Invoice.OriginalPdfProvider = p.Provider;
                p.Invoice.OriginalPdfDriveFileId = driveId ?? p.Invoice.OriginalPdfDriveFileId;
                p.Invoice.OriginalPdfFileName = p.FileName;
                p.Invoice.OriginalPdfSize = p.PdfBytes.LongLength;
                p.Invoice.OriginalPdfError = null;
                p.Invoice.OriginalPdfUpdatedAt = DateTime.UtcNow;
                touchedInvoices.Add(p.Invoice);
            }
        }

        var updatedList = touchedInvoices.ToList();
        if (updatedList.Count > 0 && _clientSync != null)
        {
            try { await _clientSync.PublishInvoicesDeltaAsync(taxCode, updatedList, ct); }
            catch { }
        }

        return summary;
    }

    public async Task<(byte[] Bytes, string FileName, string? Provider, bool FromCache)> GetOrDownloadOriginalPdfAsync(
        string taxCode,
        string invoiceId,
        bool forceRedownload = false,
        CancellationToken ct = default)
    {
        taxCode = TaxCode(taxCode);
        var invoice = await InvoiceAsync(taxCode, invoiceId)
            ?? throw new KeyNotFoundException("Không tìm thấy hóa đơn.");

        string canonicalName = !string.IsNullOrWhiteSpace(invoice.OriginalPdfFileName)
            ? invoice.OriginalPdfFileName
            : OriginalInvoiceMetadataExtractor.BuildCanonicalPdfFileName(invoice);

        if (!forceRedownload)
        {
            var localBytes = TryReadOriginalPdfLocalCache(taxCode, canonicalName);
            if (localBytes != null && OriginalPdfValidation.IsPdf(localBytes))
                return (localBytes, canonicalName, invoice.OriginalPdfProvider, true);

            if (!string.IsNullOrWhiteSpace(invoice.OriginalPdfDriveFileId) && _monthlyDrive != null)
            {
                var (driveBytes, driveName) = await _monthlyDrive.DownloadOriginalInvoicePdfAsync(
                    taxCode, invoice.OriginalPdfDriveFileId, ct);
                if (driveBytes != null && OriginalPdfValidation.IsPdf(driveBytes))
                {
                    string name = string.IsNullOrWhiteSpace(driveName) ? canonicalName : driveName;
                    SaveOriginalPdfLocalCache(taxCode, name, driveBytes);
                    return (driveBytes, name, invoice.OriginalPdfProvider, true);
                }
            }
        }

        if (_originalPdfDownloader == null)
            throw new InvalidOperationException("Dịch vụ tải hóa đơn gốc NCC chưa được kích hoạt.");

        var result = await _originalPdfDownloader.DownloadSingleAsync(invoice, ct);
        if (!result.Success || result.PdfBytes == null)
        {
            string status = result.Unsupported ? OriginalPdfStatuses.Unsupported : OriginalPdfStatuses.Failed;
            await _repo.UpdateOriginalPdfMetadataAsync(
                invoice.Id, status, result.ProviderKey ?? invoice.OriginalPdfProvider,
                null, null, null, result.Error);
            throw new InvalidOperationException(result.Error ?? "Không tải được hóa đơn gốc từ cổng nhà cung cấp.");
        }

        return await SaveDownloadedOriginalAsync(taxCode, invoice, result, ct);
    }

    public async Task<(byte[] Bytes, string FileName, string? Provider, bool FromCache)> SaveDownloadedOriginalAsync(
        string taxCode, FdiInvoiceEntity invoice, OriginalPdfDownloadResult result, CancellationToken ct)
    {
        taxCode = TaxCode(taxCode);
        if (invoice.CompanyTaxCode != taxCode || !result.Success || result.PdfBytes == null ||
            !OriginalPdfValidation.IsPdf(result.PdfBytes))
            throw new InvalidOperationException("Không thể lưu PDF cho hóa đơn này.");
        string? fileName = result.FileName ?? invoice.OriginalPdfFileName;
        if (string.IsNullOrWhiteSpace(fileName)) fileName = OriginalInvoiceMetadataExtractor.BuildCanonicalPdfFileName(invoice);
        bool cached = SaveOriginalPdfLocalCache(taxCode, fileName, result.PdfBytes);
        string? driveFileId = null;
        if (_monthlyDrive != null)
        {
            var (uploadedId, _) = await _monthlyDrive.PublishOriginalInvoicePdfAsync(
                taxCode, invoice, result.PdfBytes, fileName, ct);
            driveFileId = uploadedId;
        }

        if (!cached && string.IsNullOrWhiteSpace(driveFileId))
            throw new InvalidOperationException("Đã nhận PDF nhưng chưa lưu được vào kho hóa đơn. Vui lòng thử lại.");
        bool updated = await _repo.UpdateOriginalPdfMetadataAsync(
            invoice.Id,
            OriginalPdfStatuses.Downloaded,
            result.ProviderKey ?? invoice.OriginalPdfProvider,
            driveFileId,
            fileName,
            result.PdfBytes.LongLength,
            null);
        if (!updated) throw new InvalidOperationException("Hóa đơn không còn trong danh sách. Vui lòng tải lại trang.");

        invoice.OriginalPdfStatus = OriginalPdfStatuses.Downloaded;
        invoice.OriginalPdfProvider = result.ProviderKey ?? invoice.OriginalPdfProvider;
        invoice.OriginalPdfDriveFileId = driveFileId ?? invoice.OriginalPdfDriveFileId;
        invoice.OriginalPdfFileName = fileName;
        invoice.OriginalPdfSize = result.PdfBytes.LongLength;
        invoice.OriginalPdfError = null;
        invoice.OriginalPdfUpdatedAt = DateTime.UtcNow;
        if (_clientSync != null)
        {
            try { await _clientSync.PublishInvoicesDeltaAsync(taxCode, [invoice], ct); }
            catch { }
        }

        return (result.PdfBytes, fileName, invoice.OriginalPdfProvider, false);
    }

    public async Task<FdiInvoiceEntity> UploadManualOriginalPdfAsync(
        string taxCode,
        string invoiceId,
        byte[] pdfBytes,
        CancellationToken ct = default)
    {
        taxCode = TaxCode(taxCode);
        var invoice = await InvoiceAsync(taxCode, invoiceId)
            ?? throw new KeyNotFoundException("Không tìm thấy hóa đơn.");

        if (!OriginalPdfValidation.IsPdf(pdfBytes))
            throw new ArgumentException("Tệp tải lên không phải định dạng PDF hợp lệ.");

        string fileName = OriginalInvoiceMetadataExtractor.BuildCanonicalPdfFileName(invoice);
        SaveOriginalPdfLocalCache(taxCode, fileName, pdfBytes);

        string? driveFileId = null;
        if (_monthlyDrive != null)
        {
            var (uploadedId, _) = await _monthlyDrive.PublishOriginalInvoicePdfAsync(
                taxCode, invoice, pdfBytes, fileName, ct);
            driveFileId = uploadedId;
        }

        await _repo.UpdateOriginalPdfMetadataAsync(
            invoice.Id,
            OriginalPdfStatuses.ManualUploaded,
            invoice.OriginalPdfProvider,
            driveFileId,
            fileName,
            pdfBytes.LongLength,
            null);

        invoice.OriginalPdfStatus = OriginalPdfStatuses.ManualUploaded;
        invoice.OriginalPdfDriveFileId = driveFileId ?? invoice.OriginalPdfDriveFileId;
        invoice.OriginalPdfFileName = fileName;
        invoice.OriginalPdfSize = pdfBytes.LongLength;
        invoice.OriginalPdfError = null;
        invoice.OriginalPdfUpdatedAt = DateTime.UtcNow;

        if (_clientSync != null)
        {
            try { await _clientSync.PublishInvoicesDeltaAsync(taxCode, [invoice], ct); }
            catch { }
        }

        return invoice;
    }

    public async Task<OriginalPdfBatchSummary> DownloadOriginalPdfsBatchAsync(
        string taxCode,
        IReadOnlyList<string> invoiceIds,
        bool forceRedownload = false,
        CancellationToken ct = default)
    {
        taxCode = TaxCode(taxCode);
        var list = new List<FdiInvoiceEntity>();
        foreach (var id in invoiceIds.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var inv = await InvoiceAsync(taxCode, id);
            if (inv != null) list.Add(inv);
        }
        return await SyncOriginalPdfsForInvoicesAsync(taxCode, list, forceRedownload, ct);
    }

    private static string OriginalPdfCachePath(string taxCode, string fileName)
    {
        string safeName = Path.GetFileName(fileName);
        return Path.Combine(AppContext.BaseDirectory, "FdiEInvoiceData", "OriginalPdfs", taxCode, safeName);
    }

    private static bool SaveOriginalPdfLocalCache(string taxCode, string fileName, byte[] bytes)
    {
        try
        {
            string path = OriginalPdfCachePath(taxCode, fileName);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
            return true;
        }
        catch { return false; }
    }

    private static byte[]? TryReadOriginalPdfLocalCache(string taxCode, string fileName)
    {
        try
        {
            string path = OriginalPdfCachePath(taxCode, fileName);
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
        catch { return null; }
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
            if (_monthlyDrive != null)
            {
                await _monthlyDrive.PublishPgliteSnapshotAsync(taxCode, _clientSync);
            }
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
                // Only the owner-only credentials endpoint persists passwords. Login must preserve existing metadata.
                if (!(await _repo.GetCompaniesAsync()).Any(c => c.TaxCode == candidateMst))
                    await _repo.UpsertCompanyAsync(new CompanyAccountEntity
                    {
                        TaxCode = candidateMst,
                        CompanyName = $"MST {candidateMst}",
                        GdtUsername = request.Username.Trim()
                    });
                await _repo.SaveCompanyTokenAsync(candidateMst, token.Trim());
                _retryQueue?.NotifyTokenRefreshed(candidateMst);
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
        _retryQueue?.RecordSyncResult(taxCode, request.From, request.To, wantXml, wantLines, detailed);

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

        if (_monthlyDrive != null && detailed.StreamOutcomes.Any(o => o.Succeeded || o.FetchedCount > 0))
        {
            var driveWarning = await _monthlyDrive.PublishAsync(taxCode, request.From, request.To,
                filter => ReadAllAsync(filter, true), CancellationToken.None,
                (direction, rows) => PrepareExportRowsAsync(taxCode, direction, rows));
            detailed.Warnings.Insert(0, driveWarning ?? $"OK Drive đã cập nhật bảng kê tháng {request.From:MM/yyyy}–{request.To:MM/yyyy} và file tổng hợp năm.");
        }

        if (request.DownloadOriginalPdf && _originalPdfDownloader != null && detailed.Invoices.Count > 0)
        {
            var pdfSummary = await SyncOriginalPdfsForInvoicesAsync(taxCode, detailed.Invoices, forceRedownload: false, ct);
            if (pdfSummary.Downloaded > 0 || pdfSummary.Unsupported > 0 || pdfSummary.Failed > 0)
            {
                detailed.Warnings.Add(
                    $"OK PDF gốc NCC: tải thành công {pdfSummary.Downloaded}/{pdfSummary.TotalCandidates} HĐ" +
                    (pdfSummary.SkippedExisting > 0 ? $", giữ nguyên {pdfSummary.SkippedExisting} HĐ đã có" : "") +
                    (pdfSummary.Unsupported > 0 ? $", {pdfSummary.Unsupported} HĐ cần tải tay" : "") +
                    (pdfSummary.Failed > 0 ? $", {pdfSummary.Failed} HĐ lỗi cổng NCC" : "") + ".");
            }
        }
        // The job supports PARTIAL, but PostgreSQL SyncHistoryStatus only supports ERROR for failures.
        bool hasError = detailed.Warnings.Any(x => !x.StartsWith("OK ", StringComparison.OrdinalIgnoreCase));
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
            if (_monthlyDrive != null && detailed.StreamOutcomes.Any(o => o.Succeeded || o.FetchedCount > 0))
            {
                await _monthlyDrive.PublishPgliteSnapshotAsync(taxCode, _clientSync, CancellationToken.None);
            }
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

        // Kết xuất trực tiếp từ dữ liệu đã đồng bộ sẵn trong CSDL & kho XML cục bộ (tức thì, không gọi lại API cổng Thuế khi tải file).
        var soldDtos = await PrepareExportRowsAsync(taxCode, "SOLD", sold);
        var purchaseDtos = await PrepareExportRowsAsync(taxCode, "PURCHASE", purchase);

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

    private async Task<List<FdiInvoiceDto>> PrepareExportRowsAsync(string taxCode, string direction, List<FdiInvoiceEntity> rows)
    {
        var period = rows.Select(row => row.ToDto()).ToList();
        if (period.Count == 0) return period;
        var related = await _repo.QueryRelatedInvoicesAsync(taxCode, direction, rows.Select(x => x.Id).ToArray());
        FdiExportPreparation.AttachRelatedRefs(period, related.Select(x => x.ToDto()));
        return period;
    }

    public async Task<List<CompanyOverviewRowDto>> GetOverviewRowsAsync(int year, IReadOnlySet<string> allowedCompanies)
    {
        var companies = await _repo.GetCompaniesAsync();
        var from = new DateTime(year, 1, 1);
        var to = new DateTime(year, 12, 31);
        var result = new List<CompanyOverviewRowDto>();

        foreach (var company in companies)
        {
            if (!allowedCompanies.Contains(company.TaxCode)) continue;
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

}
