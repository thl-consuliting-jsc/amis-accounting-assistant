using System.IO.Compression;
using System.Text.Json;
using AmisAssistant.Server.Modules.FdiEInvoice.Contracts;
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
    private readonly MonthlyInvoiceDrive? _monthlyDrive;
    private readonly IETaxClientSyncRelay? _syncRelay;
    private readonly ETaxClientSyncService? _clientSync;
    private readonly IEInvoiceRepository _repo;
    private readonly IHttpClientFactory _http;
    private readonly IConfiguration _configuration;
    private readonly IFdiAuthResumeNotifier? _authNotifier;
    private readonly GdtCaptchaOcrService? _captchaOcr;
    private readonly ITaxDocumentRepository? _taxRepo;

    public FdiSuiteService(
        IEInvoiceRepository repo,
        IHttpClientFactory http,
        IConfiguration configuration,
        IFdiAuthResumeNotifier? authNotifier = null,
        GdtCaptchaOcrService? captchaOcr = null,
        ITaxDocumentRepository? taxRepo = null,
        MonthlyInvoiceDrive? monthlyDrive = null,
        IETaxClientSyncRelay? syncRelay = null,
        ETaxClientSyncService? clientSync = null)
    {
        _monthlyDrive = monthlyDrive;
        _syncRelay = syncRelay;
        _clientSync = clientSync;
        _repo = repo;
        _http = http;
        _configuration = configuration;
        _authNotifier = authNotifier;
        _captchaOcr = captchaOcr;
        _taxRepo = taxRepo;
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

    public async Task<CompanyAccountEntity> SaveCompanyAsync(string taxCode, string companyName)
    {
        taxCode = TaxCode(taxCode);
        if (string.IsNullOrWhiteSpace(companyName)) throw new ArgumentException("Thiếu tên công ty.");
        return await _repo.UpsertCompanyAsync(new CompanyAccountEntity
        {
            TaxCode = taxCode,
            CompanyName = companyName.Trim()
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
        return await _repo.UpsertCompanyAsync(new CompanyAccountEntity
        {
            TaxCode = taxCode,
            CompanyName = companyName?.Trim() ?? "",
            CompanyType = string.IsNullOrWhiteSpace(companyType) ? "DN" : companyType.Trim().ToUpperInvariant(),
            GdtUsername = string.IsNullOrWhiteSpace(gdtUsername) ? taxCode : gdtUsername.Trim(),
            GdtPassword = string.IsNullOrEmpty(gdtPassword) ? null : gdtPassword,
            TdtUsername = string.IsNullOrWhiteSpace(tdtUsername) ? null : tdtUsername.Trim(),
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

        double totalPreTax = all.Sum(x => x.Tgtcthue ?? 0);
        double totalTax = all.Sum(x => x.Tgtthue ?? 0);
        double totalAmount = all.Sum(x => x.Tgtttbso ?? 0);
        var page = all.Skip(offset).Take(limit).ToList();
        return (page, all.Count, totalPreTax, totalTax, totalAmount);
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
        var updated = await _repo.UpdateInvoiceFlagsAsync(id, rejected, nonDeductible, notForDeclaration);
        if (updated && _clientSync != null)
        {
            var fresh = await _repo.GetInvoiceByIdAsync(id);
            if (fresh != null)
            {
                await _clientSync.PublishInvoicesDeltaAsync(taxCode, [fresh]);
            }
        }
        return updated;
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
        await _repo.AddSyncHistoryAsync(new SyncHistoryEntity
        {
            CompanyTaxCode = taxCode, Type = "HDDT", DocumentTye = "IMPORT_XML",
            DateFrom = DateTime.Today, DateTo = DateTime.Today,
            TotalDocument = invoices.Count, SyncedDocument = inserted + updated,
            Description = $"Nhập XML/ZIP: {inserted} mới, {updated} cập nhật."
        });
        if (_clientSync != null && invoices.Count > 0)
        {
            await _clientSync.PublishInvoicesDeltaAsync(taxCode, invoices);
            await _clientSync.PublishSyncHistoriesSnapshotAsync(taxCode);
        }
        return (inserted, updated, invoices.Count);
    }

    public Task<(bool Success, string Key, string Svg, string Message)> CaptchaAsync() =>
        Gdt().GetCaptchaAsync();

    public async Task<(bool Success, string Token, string Message)> LoginAsync(FdiLoginRequest request)
    {
        var (success, token, message) = await Gdt().AuthenticateAsync(
            request.Username, request.Password, request.CaptchaKey, request.CaptchaValue);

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
                    SavedToken = token.Trim(),
                    TokenUpdatedAt = DateTime.UtcNow
                });
                await _repo.SaveCompanyTokenAsync(candidateMst, token.Trim());
                _authNotifier?.NotifyGdtTokenReady(candidateMst, token.Trim());
            }
        }

        return (success, token, message);
    }

    public async Task<(int Fetched, int Inserted, int Updated, List<string> Warnings)> SyncAsync(
        string taxCode, FdiSyncRequest request)
    {
        var detailed = await SyncDetailedAsync(taxCode, request);
        return (detailed.Invoices.Count, detailed.Inserted, detailed.Updated, detailed.Warnings);
    }

    public async Task<(List<FdiInvoiceEntity> Invoices, int Inserted, int Updated, List<string> Warnings, GdtDetailedFetchResult FetchResult)> SyncDetailedAsync(
        string taxCode, FdiSyncRequest request)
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
            wantLines, wantXml, storage, alreadyComplete);

        var (inserted, updated) = await _repo.UpsertInvoicesAsync(taxCode, detailed.Invoices);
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
            if (detailed.Invoices.Count > 0)
            {
                await _clientSync.PublishInvoicesDeltaAsync(taxCode, detailed.Invoices);
            }
            if (request.AutoVerifySuppliers && (selection.PurchaseRegular || selection.PurchaseSco) && detailed.Invoices.Count > 0)
            {
                await _clientSync.PublishSuppliersSnapshotAsync(taxCode);
            }
            await _clientSync.PublishSyncHistoriesSnapshotAsync(taxCode);
        }
        return (detailed.Invoices, inserted, updated, detailed.Warnings, detailed);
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
        var norm = TaxCode(taxCode);
        int count = await _repo.ExtractSuppliersFromInvoicesAsync(norm);
        if (_clientSync != null && count > 0)
            await _clientSync.PublishSuppliersSnapshotAsync(norm);
        return count;
    }

    public async Task<(int Checked, int Risky)> VerifySuppliersAsync(string taxCode, bool onlyMissing = false)
    {
        taxCode = TaxCode(taxCode);
        (int Checked, int Risky) res;
        if (!onlyMissing)
        {
            res = await new SupplierRiskService(_http.CreateClient()).BatchVerifyAsync(_repo, taxCode);
        }
        else
        {
            var all = await _repo.GetSuppliersAsync(taxCode);
            var missing = all.Where(x => string.IsNullOrWhiteSpace(x.Status)).ToList();
            res = missing.Count == 0 ? (0, 0) : await new SupplierRiskService(_http.CreateClient()).BatchVerifyAsync(_repo, taxCode);
        }
        if (_clientSync != null && res.Checked > 0)
            await _clientSync.PublishSuppliersSnapshotAsync(taxCode);
        return res;
    }

    public async Task<(int Extracted, int Checked, int Risky)> SyncSuppliersByDateAsync(
        string taxCode, DateTime from, DateTime to, bool onlyMissing = false)
    {
        taxCode = TaxCode(taxCode);
        if (from.Date > to.Date) throw new ArgumentException("Khoảng ngày không hợp lệ.");
        int extracted = await _repo.ExtractSuppliersFromInvoicesAsync(taxCode, from.Date, to.Date);
        var (checkedCount, riskyCount) = await VerifySuppliersAsync(taxCode, onlyMissing);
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
        var soldDtos = sold.Select(x => x.ToDto()).ToList();
        var purchaseDtos = purchase.Select(x => x.ToDto()).ToList();
        var relatedSoldDtos = relatedSold.Select(x => x.ToDto()).ToList();
        var relatedPurchaseDtos = relatedPurchase.Select(x => x.ToDto()).ToList();
        AttachRelatedRefs(soldDtos, relatedSoldDtos);
        AttachRelatedRefs(purchaseDtos, relatedPurchaseDtos);
        if (request.IncludeHtml || request.IncludeXml || request.IncludePdf)
        {
            var savedToken = (await _repo.GetCompaniesAsync())
                .FirstOrDefault(x => x.TaxCode.Equals(taxCode, StringComparison.OrdinalIgnoreCase))?.SavedToken;
            if (!string.IsNullOrWhiteSpace(savedToken))
            {
                var storage = Path.Combine(AppContext.BaseDirectory, "FdiEInvoiceData", "XmlStorage", taxCode);
                var gdt = Gdt();
                foreach (var invoice in soldDtos.Concat(purchaseDtos).Where(x =>
                    string.IsNullOrWhiteSpace(x.FolderUrl) || string.IsNullOrWhiteSpace(x.FileName) ||
                    !File.Exists(Path.Combine(x.FolderUrl!, x.FileName!))))
                    await gdt.DownloadOriginalXmlAsync(savedToken, invoice, storage);
            }
        }
        await EnrichOriginalRefsAsync(taxCode, soldDtos.Concat(purchaseDtos));

        var temp = Path.Combine(Path.GetTempPath(), "fdi-web-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var output = Path.Combine(temp, "files");
            var result = await new FdiExportPipelineService().ExecuteFullExportAsync(
                taxCode, type, request.From, request.To, output,
                request.IncludeHtml, request.IncludeXml, request.IncludePdf,
                purchaseDtos, soldDtos, ct: ct,
                relatedPurchaseInvoices: relatedPurchaseDtos, relatedSoldInvoices: relatedSoldDtos);
            await File.WriteAllTextAsync(Path.Combine(result.CompanyDir, "ket-qua.json"),
                JsonSerializer.Serialize(new
                {
                    ExcelFiles = result.ExcelFiles.Select(Path.GetFileName),
                    result.CopiedAssetCount, result.PdfCount,
                    MergedPdfs = result.MergedPdfs.Select(Path.GetFileName),
                    result.Warnings
                }), ct);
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
