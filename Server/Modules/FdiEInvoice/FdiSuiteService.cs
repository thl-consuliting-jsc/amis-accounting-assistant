using System.IO.Compression;
using System.Text.Json;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;

namespace AmisAssistant.Server.Modules.FdiEInvoice;

public sealed class FdiSuiteService
{
    private readonly IEInvoiceRepository _repo;
    private readonly IHttpClientFactory _http;
    private readonly IConfiguration _configuration;

    public FdiSuiteService(IEInvoiceRepository repo, IHttpClientFactory http, IConfiguration configuration)
    {
        _repo = repo;
        _http = http;
        _configuration = configuration;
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
        if (await InvoiceAsync(taxCode, id) == null) return false;
        return await _repo.UpdateInvoiceFlagsAsync(id, rejected, nonDeductible, notForDeclaration);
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
        return (inserted, updated, invoices.Count);
    }

    public Task<(bool Success, string Key, string Svg, string Message)> CaptchaAsync() =>
        Gdt().GetCaptchaAsync();

    public Task<(bool Success, string Token, string Message)> LoginAsync(FdiLoginRequest request) =>
        Gdt().AuthenticateAsync(request.Username, request.Password, request.CaptchaKey, request.CaptchaValue);

    public async Task<(int Fetched, int Inserted, int Updated, List<string> Warnings)> SyncAsync(
        string taxCode, FdiSyncRequest request)
    {
        taxCode = TaxCode(taxCode);
        var type = Type(request.Type, true);
        if (string.IsNullOrWhiteSpace(request.Token)) throw new ArgumentException("Thiếu token GDT.");
        if (request.From.Date > request.To.Date || request.To.Date > DateTime.Today)
            throw new ArgumentException("Khoảng đồng bộ không hợp lệ.");

        var storage = Path.Combine(AppContext.BaseDirectory, "FdiEInvoiceData", "XmlStorage", taxCode);
        var (invoices, warnings) = await Gdt().FetchInvoicesAsync(
            request.Token, taxCode, request.From, request.To, type,
            request.IncludeLines, request.DownloadXml, storage);
        var (inserted, updated) = await _repo.UpsertInvoicesAsync(taxCode, invoices);
        await _repo.SaveCompanyTokenAsync(taxCode, request.Token.Trim());
        bool hasError = warnings.Any(x => !x.StartsWith("OK ", StringComparison.OrdinalIgnoreCase));
        await _repo.AddSyncHistoryAsync(new SyncHistoryEntity
        {
            CompanyTaxCode = taxCode, Type = "HDDT", DocumentTye = type,
            DateFrom = request.From, DateTo = request.To,
            TotalDocument = invoices.Count, SyncedDocument = inserted + updated,
            Status = hasError ? "ERROR" : "COMPLETED",
            Description = string.Join(" | ", warnings)
        });
        return (invoices.Count, inserted, updated, warnings);
    }

    public Task RecordSyncFailureAsync(string taxCode, FdiSyncRequest request, string error) =>
        _repo.AddSyncHistoryAsync(new SyncHistoryEntity
        {
            CompanyTaxCode = TaxCode(taxCode), Type = "HDDT", DocumentTye = Type(request.Type, true),
            DateFrom = request.From, DateTo = request.To, TotalDocument = 0, SyncedDocument = 0,
            Status = "ERROR", Description = error
        });

    public Task<List<NhaCungCapEntity>> SuppliersAsync(string taxCode, string? search = null) =>
        _repo.GetSuppliersAsync(TaxCode(taxCode), search);

    public Task<int> ExtractSuppliersAsync(string taxCode) =>
        _repo.ExtractSuppliersFromInvoicesAsync(TaxCode(taxCode));

    public Task<(int Checked, int Risky)> VerifySuppliersAsync(string taxCode) =>
        new SupplierRiskService(_http.CreateClient()).BatchVerifyAsync(_repo, TaxCode(taxCode));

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

    private GdtPortalClient Gdt() => new(_http.CreateClient(), new XmlInvoiceParser());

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
