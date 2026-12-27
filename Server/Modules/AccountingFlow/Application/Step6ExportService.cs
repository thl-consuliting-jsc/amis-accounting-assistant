using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using AmisAssistant.Server.Modules.AccountingFlow.Contracts;
using AmisAssistant.Server.Modules.AccountingFlow.Infrastructure;
using AmisAssistant.Server.Modules.Bank.Infrastructure;
using AmisAssistant.Server.Modules.CFlow.Contracts;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using AmisAssistant.Server.Modules.MasterDataV2.Application;
using AmisAssistant.Server.Modules.MasterDataV2.Contracts;
using AmisAssistant.Server.Modules.MasterDataV2.Infrastructure;
using ClosedXML.Excel;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Microsoft.AspNetCore.DataProtection;

namespace AmisAssistant.Server.Modules.AccountingFlow.Application;

public sealed record VatCompanyProfile(
    string TaxCode,
    string CompanyName = "",
    string Address = "");

public sealed record VatDeclarationRowData(
    int Year,
    int Quarter,
    string RowKind, // "CT" | "BS1" | "BS2"...
    string FilingDateText,
    decimal? Ct22,
    decimal? Ct23,
    decimal? Ct24,
    decimal? Ct23a,
    decimal? Ct24a,
    decimal? Ct25,
    decimal? Ct26,
    decimal? Ct29,
    decimal? Ct30,
    decimal? Ct31,
    decimal? Ct32,
    decimal? Ct33,
    decimal? Ct34,
    decimal? Ct37,
    decimal? Ct38);

public sealed record SoftwareQuarterTotals(
    decimal Opening1331 = 0m,
    decimal Debit1331 = 0m,
    decimal Revenue511 = 0m,
    decimal Credit3331 = 0m);

public sealed partial class Step6ExportService(
    IStep5Repository step5Repo,
    IMasterDataRepository masterRepo,
    SqlIdentityRepository? identityRepo = null,
    IGoogleDriveStorageClient? driveStorage = null,
    IDataProtectionProvider? dataProtection = null,
    IEInvoiceRepository? invoiceRepo = null,
    ITaxDocumentRepository? taxRepo = null,
    IBankStatementRepository? bankRepo = null,
    Step5ClassificationService? classifier = null,
    IConfiguration? configuration = null)
{
    private const int Step6FolderIndex = 5; // "Bước 6 - File nhập AMIS" in AccountingDrive.Steps

    public async Task<(byte[] Bytes, string FileName)> BuildVatWorkbookAsync(
        string taxCode, int month, int year, CancellationToken ct = default,
        IReadOnlyCollection<int>? selectedMonths = null)
    {
        var mst = taxCode.Trim();
        var sortedMonths = NormalizeSelectedMonths(selectedMonths);
        HashSet<int>? monthFilter = sortedMonths is { Count: > 0 and < 12 } ? [.. sortedMonths] : null;
        var (annualEntries, hasAnySnapshot) = await AssembleAnnualEntriesAsync(mst, year, ct, monthFilter);
        if (!hasAnySnapshot && annualEntries.Count == 0)
            throw new InvalidOperationException(monthFilter != null
                ? "Chưa có dữ liệu phân loại cho các tháng đã chọn."
                : "Chưa có dữ liệu phân loại cho năm này.");

        var company = await ResolveCompanyProfileAsync(mst, year, ct);
        var declarations = await Load01GtgtDeclarationsForYearAsync(mst, year);
        var softwareTotals = BuildSoftwareQuarterTotals(annualEntries, year);

        var bytes = RenderAnnualThlVatWorkbook(year, company, annualEntries, declarations, softwareTotals);
        return (bytes, FormatVatWorkbookFileName(mst, year, sortedMonths));
    }

    private static List<int>? NormalizeSelectedMonths(IReadOnlyCollection<int>? selectedMonths)
    {
        if (selectedMonths == null || selectedMonths.Count == 0) return null;
        var list = selectedMonths.Where(m => m is >= 1 and <= 12).Distinct().OrderBy(m => m).ToList();
        return list.Count == 0 ? null : list;
    }

    private static string FormatPeriodFileTag(int year, IReadOnlyList<int>? sortedMonths)
    {
        if (sortedMonths == null || sortedMonths.Count == 0 || sortedMonths.Count == 12)
            return $"{year:D4}";

        if (sortedMonths.Count == 1)
            return $"T{sortedMonths[0]:D2}.{year:D4}";

        if (sortedMonths.Count == 3 &&
            sortedMonths[1] == sortedMonths[0] + 1 &&
            sortedMonths[2] == sortedMonths[0] + 2 &&
            (sortedMonths[0] - 1) % 3 == 0)
        {
            int q = (sortedMonths[0] - 1) / 3 + 1;
            return $"Q{q}.{year:D4}";
        }

        bool contiguous = true;
        for (int i = 1; i < sortedMonths.Count; i++)
        {
            if (sortedMonths[i] != sortedMonths[i - 1] + 1) { contiguous = false; break; }
        }
        var tag = contiguous
            ? $"T{sortedMonths[0]:D2}-T{sortedMonths[^1]:D2}"
            : string.Join("_", sortedMonths.Select(m => $"T{m:D2}"));
        return $"{tag}.{year:D4}";
    }

    private static string FormatVatWorkbookFileName(string mst, int year, IReadOnlyList<int>? sortedMonths)
        => $"THL-Bang_ke_thue_{mst}_{FormatPeriodFileTag(year, sortedMonths)}.xlsx";

    public async Task<(byte[] ZipBytes, string ZipFileName, List<string> EntryNames)> BuildAmisPackageZipAsync(
        string taxCode, int month, int year, CancellationToken ct = default,
        IReadOnlyCollection<int>? selectedMonths = null)
    {
        var mst = taxCode.Trim();
        var sortedMonths = NormalizeSelectedMonths(selectedMonths);

        List<(string Name, byte[] Content)> files;
        string zipName;

        if (sortedMonths == null || sortedMonths.Count == 1)
        {
            var targetMonth = sortedMonths is { Count: 1 } ? sortedMonths[0] : month;
            files = await BuildPackageFilesAsync(mst, targetMonth, year, ct);
            zipName = $"Bo_File_AMIS_{mst}_T{targetMonth:D2}.{year:D4}.zip";
        }
        else
        {
            files = new List<(string Name, byte[] Content)>();
            int monthsWithData = 0;
            foreach (var m in sortedMonths)
            {
                var snap = await step5Repo.GetSnapshotAsync(mst, m, year, ct);
                if (snap == null || snap.Entries.Count == 0)
                    continue;
                monthsWithData++;
                var monthFiles = await BuildPackageFilesAsync(mst, m, year, ct, includeVatWorkbook: false);
                var folder = $"T{m:D2}";
                foreach (var (name, content) in monthFiles)
                    files.Add(($"{folder}/{name}", content));
            }
            if (monthsWithData == 0)
                throw new InvalidOperationException("Chưa có dữ liệu phân loại cho các tháng đã chọn.");

            var (vatBytes, vatFileName) = await BuildVatWorkbookAsync(mst, month, year, ct, sortedMonths);
            files.Add((vatFileName, vatBytes));
            zipName = $"Bo_File_AMIS_{mst}_{FormatPeriodFileTag(year, sortedMonths)}.zip";
        }

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                await using var stream = entry.Open();
                await stream.WriteAsync(content, ct);
            }
        }
        return (ms.ToArray(), zipName, files.Select(f => f.Name).ToList());
    }

    public async Task<Step6PublishResultDto> PublishToDriveAsync(
        Guid orgId, string taxCode, int month, int year, CancellationToken ct = default)
    {
        var mst = taxCode.Trim();
        var periodKey = $"T{month:D2}.{year:D4}";
        var files = await BuildPackageFilesAsync(mst, month, year, ct);
        var names = files.Select(f => f.Name).ToList();

        if (orgId == Guid.Empty || identityRepo == null || driveStorage == null || dataProtection == null)
        {
            return new Step6PublishResultDto(periodKey, 0, names, false,
                "Chưa cấu hình kết nối Google Drive trên máy chủ. Bạn vẫn có thể tải trọn bộ ZIP về máy.");
        }

        try
        {
            var resolved = await identityRepo.ResolveDrive(orgId, mst, null, ct);
            if (resolved == null)
            {
                return new Step6PublishResultDto(periodKey, 0, names, false,
                    $"MST {mst} chưa được gắn kho Google Drive. Hãy gắn kho hoặc tải trọn bộ ZIP.");
            }

            var refresh = dataProtection.CreateProtector("THL.Drive.v1", orgId.ToString()).Unprotect(resolved.Value.Key.Cipher);
            var token = await driveStorage.RefreshAccessTokenAsync(refresh, ct);
            var baseFolder = await driveStorage.EnsureStepBaseFolderAsync(token, resolved.Value.Key.Root, mst, Step6FolderIndex, ct);
            var yearFolder = await driveStorage.EnsureChildFolderAsync(token, baseFolder, $"Năm {year}", ct);
            var monthFolder = await driveStorage.EnsureChildFolderAsync(token, yearFolder, $"Tháng {month:D2}", ct);

            int uploaded = 0;
            foreach (var (name, content) in files)
            {
                using var ms = new MemoryStream(content, writable: false);
                await driveStorage.UpsertManagedFileAsync(
                    token,
                    monthFolder,
                    category: "Step6_AMIS",
                    appPropertyKey: "thlStep6File",
                    appPropertyValue: $"{mst}_{periodKey}_{name}",
                    fileName: name,
                    contentType: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    data: ms,
                    ct: ct);
                uploaded++;
            }

            return new Step6PublishResultDto(periodKey, uploaded, names, true,
                $"Đã lưu {uploaded} tệp vào Google Drive: Năm {year}/Tháng {month:D2}.");
        }
        catch (Exception ex)
        {
            return new Step6PublishResultDto(periodKey, 0, names, false,
                $"Không thể đẩy lên Google Drive: {ex.Message}");
        }
    }

    private async Task<List<(string Name, byte[] Content)>> BuildPackageFilesAsync(
        string mst, int month, int year, CancellationToken ct, bool includeVatWorkbook = true)
    {
        var snap = await step5Repo.GetSnapshotAsync(mst, month, year, ct)
            ?? throw new InvalidOperationException("Chưa có dữ liệu phân loại cho kỳ này.");

        var periodTag = $"T{month:D2}";
        var normalizedPeriodEntries = snap.Entries.Select(e => NormalizeLegacyEntry(e, year, month)).ToList();
        var active = normalizedPeriodEntries.Where(e => !e.ExcludeFromAmis).ToList();

        var detail = await BuildAmisDetailsAsync(mst, year, month, active, ct);

        var files = new List<(string Name, byte[] Content)>
        {
            ($"0. Ghi_chu_doi_chieu_{periodTag}.xlsx", RenderControlNotesWorkbook(snap)),
            ($"1. Phieu_thu_tien_gui_{periodTag}.xlsx", detail.Receipts),
            ($"2. Phieu_chi_tien_gui_{periodTag}.xlsx", detail.Payments),
            ($"3. Mua_dich_vu_{periodTag}.xlsx", detail.Purchases),
            ($"4. Ban_dich_vu_{periodTag}.xlsx", RenderInvoiceVoucherWorkbook("Ban dich vu", active.Where(e => e.SourceType == Step5SourceType.InvoiceSold).ToList())),
            ($"5. Chung_tu_NVK_{periodTag}.xlsx", RenderNvkWorkbook(snap)),
            ($"6. Chuyen_tien_noi_bo_{periodTag}.xlsx", detail.Transfers),
            ($"8. Ghi_tang_CCDC_{periodTag}.xlsx", detail.Tools)
        };
        if (includeVatWorkbook)
        {
            var (vatBytes, vatFileName) = await BuildVatWorkbookAsync(mst, month, year, ct, selectedMonths: [month]);
            files.Add((vatFileName, vatBytes));
        }

        var (pendingPartners, pendingProjects) = await masterRepo.GetPendingDeltasAsync(mst, ct: ct);
        if (pendingPartners.Count > 0 || pendingProjects.Count > 0)
        {
            var deltaBytes = AmisDeltaExcelWriter.BuildPendingDeltaWorkbook(mst, snap.PeriodKey, pendingPartners, pendingProjects);
            files.Add(($"7. Danh_muc_doi_tuong_can_them_{periodTag}.xlsx", deltaBytes));
        }

        return files;
    }

    private async Task<(List<Step5EntryDto> Entries, bool HasAnySnapshot)> AssembleAnnualEntriesAsync(
        string mst, int year, CancellationToken ct, HashSet<int>? monthFilter = null)
    {
        var all = new List<Step5EntryDto>();
        bool hasAnySnapshot = false;

        MasterSnapshotDto? lazyMaster = null;
        List<FdiInvoiceEntity>? allPurchasePool = null;
        List<FdiInvoiceEntity>? allSoldPool = null;
        Dictionary<string, string>? projectLookup = null;

        for (int m = 1; m <= 12; m++)
        {
            if (monthFilter != null && !monthFilter.Contains(m))
                continue;
            var snap = await step5Repo.GetSnapshotAsync(mst, m, year, ct);
            if (snap != null && (snap.GeneratedAtUtc.HasValue || snap.Entries.Count > 0))
            {
                hasAnySnapshot = true;
                all.AddRange(snap.Entries.Select(e => NormalizeLegacyEntry(e, year, m)));
                continue;
            }

            if (invoiceRepo == null || classifier == null)
                continue;

            var start = new DateTime(year, m, 1);
            var end = start.AddMonths(1).AddDays(-1);
            var (pInvs, _) = await invoiceRepo.QueryInvoicesAsync(new InvoiceFilter
            {
                CompanyTaxCode = mst, InvoiceType = "PURCHASE", DateFrom = start, DateTo = end, Limit = 2000
            }, includeLines: true);
            var (sInvs, _) = await invoiceRepo.QueryInvoicesAsync(new InvoiceFilter
            {
                CompanyTaxCode = mst, InvoiceType = "SOLD", DateFrom = start, DateTo = end, Limit = 2000
            }, includeLines: true);
            var bankTxs = bankRepo != null
                ? await bankRepo.GetTransactionsAsync(mst, year: year, month: m, limit: 2000, ct: ct)
                : [];

            if (pInvs.Count == 0 && sInvs.Count == 0 && bankTxs.Count == 0)
                continue;

            lazyMaster ??= await masterRepo.GetSnapshotAsync(mst, ct);
            projectLookup ??= lazyMaster.Projects.ToDictionary(p => p.ProjectCode, p => p.ProjectName, StringComparer.OrdinalIgnoreCase);
            if (allPurchasePool == null || allSoldPool == null)
            {
                var yStart = new DateTime(year - 1, 1, 1);
                var yEnd = new DateTime(year, 12, 31);
                (allPurchasePool, _) = await invoiceRepo.QueryInvoicesAsync(new InvoiceFilter
                {
                    CompanyTaxCode = mst, InvoiceType = "PURCHASE", DateFrom = yStart, DateTo = yEnd, Limit = 5000
                }, includeLines: false);
                (allSoldPool, _) = await invoiceRepo.QueryInvoicesAsync(new InvoiceFilter
                {
                    CompanyTaxCode = mst, InvoiceType = "SOLD", DateFrom = yStart, DateTo = yEnd, Limit = 5000
                }, includeLines: false);
            }

            var now = DateTime.UtcNow;
            IReadOnlyList<DocumentProjectLinkRowDto> emptyLinks = [];
            IReadOnlyList<ContractRowDto> emptyContracts = [];

            foreach (var inv in pInvs)
            {
                all.Add(await classifier.BuildInvoiceEntryAsync(
                    mst, $"INV_P:{inv.Id}", Step5SourceType.InvoicePurchase, inv, allPurchasePool,
                    lazyMaster, emptyLinks, emptyContracts, projectLookup, now, ct));
            }
            foreach (var inv in sInvs)
            {
                all.Add(await classifier.BuildInvoiceEntryAsync(
                    mst, $"INV_S:{inv.Id}", Step5SourceType.InvoiceSold, inv, allSoldPool,
                    lazyMaster, emptyLinks, emptyContracts, projectLookup, now, ct));
            }
            foreach (var tx in bankTxs)
            {
                if (tx.DebitAmount > 0m && tx.CreditAmount <= 0m &&
                    Step5ClassificationService.DetectForeignContractorCardPayment(tx.Description, tx.CounterpartyName))
                {
                    all.Add(new Step5EntryDto(
                        EntryId: $"BANK:{tx.Id}",
                        SourceType: Step5SourceType.BankOut,
                        SourceId: tx.Id,
                        DocDate: tx.TxDate.ToString("yyyy-MM-dd"),
                        DocNumber: tx.RefNo ?? "",
                        Description: tx.Description,
                        PartnerTaxCode: tx.CounterpartyTaxCode ?? "",
                        PartnerName: tx.CounterpartyName ?? "",
                        PartnerCode: "",
                        PartnerPendingAmis: false,
                        ProjectCode: "",
                        ProjectName: "",
                        DebitAccount: "KHT",
                        CreditAccount: "1121",
                        VatAccount: "",
                        PreTaxAmount: tx.DebitAmount,
                        VatAmount: 0m,
                        TotalAmount: tx.DebitAmount,
                        AmisVoucherType: "Chi tiền gửi (UNC)",
                        MatchedRuleCode: "FCT",
                        MatchOrigin: "BUILTIN",
                        Status: Step5EntryStatus.AutoMatched,
                        ReviewReason: "",
                        UpdatedAtUtc: now,
                        IsContractorTax: true));
                }
            }
        }

        var ordered = all
            .OrderBy(e => e.DocDate, StringComparer.Ordinal)
            .ThenBy(e => e.InvoiceNo.Length)
            .ThenBy(e => e.InvoiceNo, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.DocNumber, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return (ordered, hasAnySnapshot);
    }

    private static Step5EntryDto NormalizeLegacyEntry(Step5EntryDto e, int fallbackYear, int fallbackMonth)
    {
        int docYear = fallbackYear;
        int docQuarter = ((fallbackMonth - 1) / 3) + 1;
        if (TryParseEntryDate(e.DocDate, out var dt))
        {
            docYear = dt.Year;
            docQuarter = ((dt.Month - 1) / 3) + 1;
        }

        var declYear = string.IsNullOrWhiteSpace(e.DeclarationYear) ? docYear.ToString(CultureInfo.InvariantCulture) : e.DeclarationYear.Trim();
        var declQuarter = string.IsNullOrWhiteSpace(e.DeclarationQuarter)
            ? (e.InvoiceStatusCode is 4 or 6 || e.ExcludeFromAmis ? "KKK" : docQuarter.ToString(CultureInfo.InvariantCulture))
            : e.DeclarationQuarter.Trim();

        var (sym, no) = SplitSymbolAndNumber(e.InvoiceSymbol, e.InvoiceNo, e.DocNumber);
        var cleanDebit = AmisMasterExcelParser.SanitizeRuleAccountCode(e.DebitAccount, e.DebitAccount);
        var cleanCredit = AmisMasterExcelParser.SanitizeRuleAccountCode(e.CreditAccount, e.CreditAccount);
        var preTax = e.PreTaxAmount;
        var rateText = e.VatRateText;
        if (preTax == 0m && e.VatAmount == 0m && e.TotalAmount > 0m)
        {
            preTax = e.TotalAmount;
            if (!string.Equals(rateText?.Trim(), "0%", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(rateText?.Trim(), "0", StringComparison.OrdinalIgnoreCase))
            {
                rateText = "KCT";
            }
        }

        rateText = string.IsNullOrWhiteSpace(rateText)
            ? Step5ClassificationService.ResolveVatRateText(preTax, e.VatAmount)
            : NormalizeRateToken(rateText, preTax, e.VatAmount);

        bool isShared = e.IsSharedVat ||
                        (e.SourceType == Step5SourceType.InvoicePurchase &&
                         string.IsNullOrWhiteSpace(e.ProjectCode) &&
                         (cleanDebit.StartsWith("642", StringComparison.Ordinal) ||
                          cleanDebit.StartsWith("242", StringComparison.Ordinal) ||
                          cleanDebit.StartsWith("153", StringComparison.Ordinal) ||
                          cleanDebit.StartsWith("156", StringComparison.Ordinal) ||
                          cleanDebit.StartsWith("635", StringComparison.Ordinal)));

        bool isFct = e.IsContractorTax ||
                     (e.SourceType == Step5SourceType.BankOut &&
                      Step5ClassificationService.DetectForeignContractorCardPayment(e.Description, e.PartnerName));

        return e with
        {
            DeclarationYear = declYear,
            DeclarationQuarter = declQuarter,
            InvoiceSymbol = sym,
            InvoiceNo = no,
            DebitAccount = cleanDebit,
            CreditAccount = cleanCredit,
            PreTaxAmount = preTax,
            VatRateText = rateText,
            IsSharedVat = isShared,
            IsContractorTax = isFct
        };
    }

    private async Task<VatCompanyProfile> ResolveCompanyProfileAsync(string mst, int year, CancellationToken ct)
    {
        if (invoiceRepo == null) return new VatCompanyProfile(mst);
        try
        {
            var companies = await invoiceRepo.GetCompaniesAsync();
            var rawName = companies.FirstOrDefault(c => c.TaxCode.Equals(mst, StringComparison.OrdinalIgnoreCase))?.CompanyName?.Trim() ?? "";
            var name = IsPlaceholderCompanyName(rawName, mst) ? "" : rawName;
            var address = "";

            var (soldSample, _) = await invoiceRepo.QueryInvoicesAsync(new InvoiceFilter
            {
                CompanyTaxCode = mst, InvoiceType = "SOLD", DateFrom = new DateTime(year, 1, 1), DateTo = new DateTime(year, 12, 31), Limit = 5
            }, includeLines: false);
            var firstSold = soldSample.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.Nbten) || !string.IsNullOrWhiteSpace(x.Nbdchi));
            if (firstSold != null)
            {
                if (string.IsNullOrEmpty(name) && !string.IsNullOrWhiteSpace(firstSold.Nbten)) name = firstSold.Nbten.Trim();
                if (!string.IsNullOrWhiteSpace(firstSold.Nbdchi)) address = firstSold.Nbdchi.Trim();
            }

            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(address))
            {
                var (purSample, _) = await invoiceRepo.QueryInvoicesAsync(new InvoiceFilter
                {
                    CompanyTaxCode = mst, InvoiceType = "PURCHASE", DateFrom = new DateTime(year, 1, 1), DateTo = new DateTime(year, 12, 31), Limit = 5
                }, includeLines: false);
                var firstPur = purSample.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.Nmten) || !string.IsNullOrWhiteSpace(x.Nmdchi));
                if (firstPur != null)
                {
                    if (string.IsNullOrEmpty(name) && !string.IsNullOrWhiteSpace(firstPur.Nmten)) name = firstPur.Nmten.Trim();
                    if (string.IsNullOrEmpty(address) && !string.IsNullOrWhiteSpace(firstPur.Nmdchi)) address = firstPur.Nmdchi.Trim();
                }
            }

            return new VatCompanyProfile(mst, string.IsNullOrWhiteSpace(name) ? rawName : name, address);
        }
        catch
        {
            return new VatCompanyProfile(mst);
        }
    }

    private static bool IsPlaceholderCompanyName(string? name, string mst)
    {
        if (string.IsNullOrWhiteSpace(name)) return true;
        var trimmed = name.Trim();
        if (trimmed.Equals(mst, StringComparison.OrdinalIgnoreCase)) return true;
        return Regex.IsMatch(trimmed, @"^MST\s*[:\-]?\s*\d{10,14}$", RegexOptions.IgnoreCase);
    }

    public async Task<List<VatDeclarationRowData>> Load01GtgtDeclarationsForYearAsync(string mst, int year)
    {
        if (taxRepo == null) return [];
        var list = await taxRepo.QueryToKhaiAsync(new ToKhaiFilter { UserName = mst });
        if (list.Count == 0) return [];

        var parser = new TaxXmlParserService();
        var results = new List<(int Quarter, int SupplementNo, DateTime NgayNop, VatDeclarationRowData Row)>();

        foreach (var tk in list)
        {
            var formTitle = (tk.ToKhai ?? "").ToUpperInvariant();
            if (!formTitle.Contains("01/GTGT", StringComparison.Ordinal) &&
                !formTitle.Contains("GIÁ TRỊ GIA TĂNG", StringComparison.Ordinal) &&
                !formTitle.Contains("GIA TRI GIA TANG", StringComparison.Ordinal))
                continue;

            if (!IsAcceptedTaxStatus(tk.TrangThai))
                continue;

            var xml = await TryReadToKhaiXmlAsync(tk);
            if (string.IsNullOrWhiteSpace(xml)) continue;

            var parsed = parser.Parse01GtgtXml(xml, tk.TrangThai);
            if (parsed == null) continue;

            if (!TryExtractQuarterAndYear(parsed.Header.KieuKy, parsed.Header.KyKKhai, tk.KyTinhThue, out var q, out var y) || y != year)
                continue;

            int bsNo = ResolveSupplementNumber(parsed.Header, tk);
            string rowKind = bsNo <= 0 ? "CT" : $"BS{bsNo}";
            string filingDate = tk.NgayNop != default ? tk.NgayNop.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : parsed.Header.NgayLapTKhai;

            var row = new VatDeclarationRowData(
                Year: year,
                Quarter: q,
                RowKind: rowKind,
                FilingDateText: filingDate,
                Ct22: ParseNullableCt(parsed.ChiTieu, "ct22"),
                Ct23: ParseNullableCt(parsed.ChiTieu, "ct23"),
                Ct24: ParseNullableCt(parsed.ChiTieu, "ct24"),
                Ct23a: ParseNullableCt(parsed.ChiTieu, "ct23a"),
                Ct24a: ParseNullableCt(parsed.ChiTieu, "ct24a"),
                Ct25: ParseNullableCt(parsed.ChiTieu, "ct25"),
                Ct26: ParseNullableCt(parsed.ChiTieu, "ct26"),
                Ct29: ParseNullableCt(parsed.ChiTieu, "ct29"),
                Ct30: ParseNullableCt(parsed.ChiTieu, "ct30"),
                Ct31: ParseNullableCt(parsed.ChiTieu, "ct31"),
                Ct32: SumNullable(ParseNullableCt(parsed.ChiTieu, "ct32"), ParseNullableCt(parsed.ChiTieu, "ct32a")),
                Ct33: ParseNullableCt(parsed.ChiTieu, "ct33"),
                Ct34: ParseNullableCt(parsed.ChiTieu, "ct34"),
                Ct37: ParseNullableCt(parsed.ChiTieu, "ct37"),
                Ct38: ParseNullableCt(parsed.ChiTieu, "ct38"));

            results.Add((q, bsNo, tk.NgayNop, row));
        }

        // Khử trùng lặp nếu cùng 1 kỳ & cùng lần bổ sung có ở cả cổng DVC và TĐT (ưu tiên bản nộp mới nhất)
        return results
            .GroupBy(x => (x.Quarter, x.Row.RowKind))
            .Select(g => g.OrderByDescending(x => x.NgayNop).First())
            .OrderBy(x => x.Quarter)
            .ThenBy(x => x.SupplementNo)
            .Select(x => x.Row)
            .ToList();
    }

    private async Task<string?> TryReadToKhaiXmlAsync(ToKhaiMainEntity tk)
    {
        if (!string.IsNullOrWhiteSpace(tk.FileUrl) && File.Exists(tk.FileUrl) &&
            Path.GetExtension(tk.FileUrl).Equals(".xml", StringComparison.OrdinalIgnoreCase))
        {
            return await File.ReadAllTextAsync(tk.FileUrl, Encoding.UTF8);
        }

        var inline = tk.ToKhaiAttachments?.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a.NoiDungTep))?.NoiDungTep;
        if (!string.IsNullOrWhiteSpace(inline)) return inline;

        if (taxRepo != null && !string.IsNullOrWhiteSpace(tk.Id))
        {
            var full = await taxRepo.GetToKhaiByIdAsync(tk.Id);
            var fullInline = full?.ToKhaiAttachments?.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a.NoiDungTep))?.NoiDungTep;
            if (!string.IsNullOrWhiteSpace(fullInline)) return fullInline;
            var attFile = full?.ToKhaiAttachments?.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a.FileUrl) && File.Exists(a.FileUrl))?.FileUrl;
            if (!string.IsNullOrWhiteSpace(attFile)) return await File.ReadAllTextAsync(attFile, Encoding.UTF8);
        }

        return null;
    }

    private static Dictionary<int, SoftwareQuarterTotals> BuildSoftwareQuarterTotals(
        IReadOnlyList<Step5EntryDto> entries, int year)
    {
        var dict = new Dictionary<int, SoftwareQuarterTotals>();
        for (int q = 1; q <= 4; q++)
        {
            var qStr = q.ToString(CultureInfo.InvariantCulture);
            var yStr = year.ToString(CultureInfo.InvariantCulture);
            var inQ = entries.Where(e =>
                !e.ExcludeFromAmis &&
                !e.IsContractorTax &&
                e.DeclarationYear == yStr &&
                e.DeclarationQuarter == qStr).ToList();

            decimal dr1331 = inQ
                .Where(e => e.SourceType == Step5SourceType.InvoicePurchase && e.VatAccount.StartsWith("133", StringComparison.Ordinal))
                .Sum(e => e.VatAmount);
            decimal rev511 = inQ
                .Where(e => e.SourceType == Step5SourceType.InvoiceSold &&
                            (e.CreditAccount.StartsWith("511", StringComparison.Ordinal) || e.CreditAccount.StartsWith("5153", StringComparison.Ordinal)))
                .Sum(e => e.PreTaxAmount);
            decimal cr3331 = inQ
                .Where(e => e.SourceType == Step5SourceType.InvoiceSold && e.VatAccount.StartsWith("3331", StringComparison.Ordinal))
                .Sum(e => e.VatAmount);

            dict[q] = new SoftwareQuarterTotals(0m, dr1331, rev511, cr3331);
        }
        return dict;
    }

    public static byte[] RenderThlVatWorkbook(Step5PeriodSnapshotDto snap)
    {
        var entries = snap.Entries.Select(e => NormalizeLegacyEntry(e, snap.Year, snap.Month)).ToList();
        var company = new VatCompanyProfile(snap.CompanyTaxCode);
        var sw = BuildSoftwareQuarterTotals(entries, snap.Year);
        return RenderAnnualThlVatWorkbook(snap.Year, company, entries, [], sw);
    }

    private const string VatWorkbookTemplateFileName = "THL-Bang_ke_thue.xlsx";

    private static string OpenVatTemplatePath()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "AccountingFlowTemplates", "Excel", VatWorkbookTemplateFileName);
        if (!File.Exists(path))
            throw new FileNotFoundException($"Không tìm thấy mẫu bảng kê thuế Excel: {path}", path);
        return path;
    }

    private static IXLStyle[] CaptureRowStyles(IXLWorksheet ws, int row, int maxCol)
    {
        var styles = new IXLStyle[maxCol];
        for (int c = 1; c <= maxCol; c++)
            styles[c - 1] = ws.Cell(row, c).Style;
        return styles;
    }

    private static void ApplyRowStyles(IXLWorksheet ws, int row, IXLStyle[] styles)
    {
        for (int c = 1; c <= styles.Length; c++)
            ws.Cell(row, c).Style = styles[c - 1];
    }

    private static void ReplaceHeaderTokens(IXLWorksheet ws, IReadOnlyDictionary<string, string> tokens)
    {
        foreach (var cell in ws.CellsUsed(XLCellsUsedOptions.Contents))
        {
            if (cell.HasFormula || cell.DataType != XLDataType.Text) continue;
            var text = cell.GetString();
            if (!text.Contains("{{", StringComparison.Ordinal)) continue;
            var replaced = text;
            foreach (var (key, val) in tokens)
                replaced = replaced.Replace(key, val, StringComparison.Ordinal);
            if (!string.Equals(replaced, text, StringComparison.Ordinal))
                cell.Value = replaced;
        }
    }

    private static void ClearRowTokens(IXLWorksheet ws, int row, int maxCol)
    {
        for (int c = 1; c <= maxCol; c++)
        {
            var cell = ws.Cell(row, c);
            if (!cell.HasFormula && cell.DataType == XLDataType.Text && cell.GetString().StartsWith("{{", StringComparison.Ordinal))
                cell.Clear(XLClearOptions.Contents);
        }
    }

    public static byte[] RenderAnnualThlVatWorkbook(
        int year,
        VatCompanyProfile company,
        IReadOnlyList<Step5EntryDto> annualEntries,
        IReadOnlyList<VatDeclarationRowData> declarations,
        IReadOnlyDictionary<int, SoftwareQuarterTotals>? softwareByQuarter = null)
    {
        var templatePath = OpenVatTemplatePath();
        const bool usingTemplate = true;
        using var wb = new XLWorkbook(templatePath);

        var purchases = annualEntries.Where(e => e.SourceType == Step5SourceType.InvoicePurchase).ToList();
        var contractorTaxRows = annualEntries.Where(e => e.SourceType == Step5SourceType.BankOut && e.IsContractorTax).ToList();
        var sales = annualEntries.Where(e => e.SourceType == Step5SourceType.InvoiceSold).ToList();

        // Đủ 4 tab theo đúng thứ tự chuẩn file mẫu THL: THUẾ GTGT -> PB VAT -> Đầu vào -> Đầu ra
        var wsVat = wb.Worksheet("THUẾ GTGT");
        var wsPb = wb.Worksheet("PB VAT");
        var wsIn = wb.Worksheet("Đầu vào");
        var wsOut = wb.Worksheet("Đầu ra");

        // Chụp style dòng mẫu (prototype) và xóa token {{...}} trước khi điền dữ liệu
        var vatCtStyles = CaptureRowStyles(wsVat, 10, 34);
        var vatCheckStyles = CaptureRowStyles(wsVat, 11, 34);
        var inDataStyles = CaptureRowStyles(wsIn, 9, 27);
        var outDataStyles = CaptureRowStyles(wsOut, 10, 28);
        double vatCtHeight = wsVat.Row(10).Height;
        double vatCheckHeight = wsVat.Row(11).Height;
        double inProtoHeight = wsIn.Row(9).Height;
        double outProtoHeight = wsOut.Row(10).Height;

        ClearRowTokens(wsVat, 10, 34);
        ClearRowTokens(wsVat, 11, 34);
        ClearRowTokens(wsIn, 9, 27);
        ClearRowTokens(wsOut, 10, 28);

        // Thay thế các biến header {{COMPANY_NAME}}, {{TAX_CODE}}, {{ADDRESS}}, {{YEAR}} giống ETax
        var headerTokens = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["{{COMPANY_NAME}}"] = company.CompanyName,
            ["{{TAX_CODE}}"] = company.TaxCode,
            ["{{ADDRESS}}"] = company.Address,
            ["{{YEAR}}"] = year.ToString(CultureInfo.InvariantCulture)
        };
        ReplaceHeaderTokens(wsVat, headerTokens);
        ReplaceHeaderTokens(wsPb, headerTokens);
        ReplaceHeaderTokens(wsIn, headerTokens);
        ReplaceHeaderTokens(wsOut, headerTokens);

        // =========================================================================
        // TAB 3: ĐẦU VÀO (27 cột A..AA chuẩn kế toán THL)
        // =========================================================================
        const int inHeaderRow = 8;
        const int inFirstDataRow = 9;

        int rIn = inFirstDataRow;
        int sttIn = 1;
        foreach (var e in purchases)
        {
            if (rIn > inFirstDataRow) ApplyRowStyles(wsIn, rIn, inDataStyles);
            if (inProtoHeight > 0) wsIn.Row(rIn).Height = inProtoHeight;
            WritePurchaseRow(wsIn, rIn++, sttIn++, e, year, isContractorRow: false, usingTemplate: usingTemplate);
        }
        foreach (var fct in contractorTaxRows)
        {
            if (rIn > inFirstDataRow) ApplyRowStyles(wsIn, rIn, inDataStyles);
            if (inProtoHeight > 0) wsIn.Row(rIn).Height = inProtoHeight;
            WritePurchaseRow(wsIn, rIn++, sttIn++, fct, year, isContractorRow: true, usingTemplate: usingTemplate);
        }

        int lastInRow = Math.Max(inFirstDataRow, rIn - 1);
        // Dòng tổng cộng phía trên tiêu đề (Row 7 — khớp công thức SUBTOTAL chuẩn mẫu gốc)
        wsIn.Cell(7, 13).FormulaA1 = $"SUBTOTAL(9,M{inFirstDataRow}:M{lastInRow})";
        wsIn.Cell(7, 15).FormulaA1 = $"SUBTOTAL(9,O{inFirstDataRow}:O{lastInRow})";
        wsIn.Cell(7, 16).FormulaA1 = $"SUBTOTAL(9,P{inFirstDataRow}:P{lastInRow})";
        if (rIn > inFirstDataRow)
        {
            wsIn.Range(inHeaderRow, 1, lastInRow, 27).SetAutoFilter();
        }

        // =========================================================================
        // TAB 4: ĐẦU RA (28 cột A..AB kèm 4 cột USD & Tỷ giá)
        // =========================================================================
        const int outHeaderRow = 9;
        const int outFirstDataRow = 10;

        int rOut = outFirstDataRow;
        for (int i = 0; i < sales.Count; i++)
        {
            if (rOut > outFirstDataRow) ApplyRowStyles(wsOut, rOut, outDataStyles);
            if (outProtoHeight > 0) wsOut.Row(rOut).Height = outProtoHeight;
            WriteSalesRow(wsOut, rOut++, i + 1, sales[i], year, usingTemplate: usingTemplate);
        }

        int lastOutRow = Math.Max(outFirstDataRow, rOut - 1);
        wsOut.Cell(8, 12).FormulaA1 = $"SUBTOTAL(9,L{outFirstDataRow}:L{lastOutRow})";
        wsOut.Cell(8, 14).FormulaA1 = $"SUBTOTAL(9,N{outFirstDataRow}:N{lastOutRow})";
        wsOut.Cell(8, 15).FormulaA1 = $"SUBTOTAL(9,O{outFirstDataRow}:O{lastOutRow})";
        if (!usingTemplate)
        {
            wsOut.Range(8, 12, 8, 15).Style.Font.Bold = true;
            wsOut.Range(8, 12, 8, 15).Style.NumberFormat.Format = "#,##0";
            if (rOut > outFirstDataRow)
            {
                wsOut.Range(outFirstDataRow, 12, lastOutRow, 12).Style.NumberFormat.Format = "#,##0";
                wsOut.Range(outFirstDataRow, 14, lastOutRow, 15).Style.NumberFormat.Format = "#,##0";
                wsOut.Range(outFirstDataRow, 16, lastOutRow, 16).Style.NumberFormat.Format = "#,##0.00";
                wsOut.Range(outFirstDataRow, 17, lastOutRow, 17).Style.NumberFormat.Format = "#,##0";
                wsOut.Range(outFirstDataRow, 18, lastOutRow, 19).Style.NumberFormat.Format = "#,##0.00";
            }
            wsOut.Columns().AdjustToContents(1, 30);
        }
        else if (rOut > outFirstDataRow)
        {
            wsOut.Range(outHeaderRow, 1, lastOutRow, 28).SetAutoFilter();
        }

        // =========================================================================
        // TAB 2: PB VAT (BẢNG PHÂN BỔ THUẾ GTGT — 9 cột A..I, 4 quý + Tổng năm)
        // =========================================================================
        const int pbHeaderRow = 7;
        if (!usingTemplate)
        {
            wsPb.Cell(5, 1).Value = "BẢNG PHÂN BỔ THUẾ GTGT";
            wsPb.Cell(5, 1).Style.Font.Bold = true;
            wsPb.Cell(5, 1).Style.Font.FontSize = 15;
            string[] pbHeaders =
            [
                "Năm", "Quý", "VAT DC", "Doanh thu KCT", "Doanh thu 0%,5%,10%",
                "Doanh thu khác", "Tổng Doanh thu", "VAT ko được KT", "VAT được KT"
            ];
            WriteHeaderRow(wsPb, pbHeaderRow, pbHeaders, "#FFFF00");
            wsPb.ShowGridLines = false;
        }

        for (int q = 1; q <= 4; q++)
        {
            int rp = pbHeaderRow + q; // Rows 8..11
            wsPb.Cell(rp, 1).Value = year;
            wsPb.Cell(rp, 2).Value = q;
            wsPb.Cell(rp, 3).FormulaA1 = $"SUMIFS('Đầu vào'!$O${inFirstDataRow}:$O${lastInRow},'Đầu vào'!$A${inFirstDataRow}:$A${lastInRow},'PB VAT'!$A{rp},'Đầu vào'!$B${inFirstDataRow}:$B${lastInRow},'PB VAT'!$B{rp},'Đầu vào'!$F${inFirstDataRow}:$F${lastInRow},\"DC\")";
            wsPb.Cell(rp, 4).FormulaA1 = $"SUMIFS('Đầu ra'!$L${outFirstDataRow}:$L${lastOutRow},'Đầu ra'!$A${outFirstDataRow}:$A${lastOutRow},'PB VAT'!$A{rp},'Đầu ra'!$B${outFirstDataRow}:$B${lastOutRow},'PB VAT'!$B{rp},'Đầu ra'!$M${outFirstDataRow}:$M${lastOutRow},\"KCT\")";
            wsPb.Cell(rp, 5).FormulaA1 = $"SUMIFS('Đầu ra'!$L${outFirstDataRow}:$L${lastOutRow},'Đầu ra'!$A${outFirstDataRow}:$A${lastOutRow},'PB VAT'!$A{rp},'Đầu ra'!$B${outFirstDataRow}:$B${lastOutRow},'PB VAT'!$B{rp},'Đầu ra'!$M${outFirstDataRow}:$M${lastOutRow},\">=0\")";
            wsPb.Cell(rp, 6).FormulaA1 = $"ROUND(SUMIFS('Đầu ra'!$L${outFirstDataRow}:$L${lastOutRow},'Đầu ra'!$A${outFirstDataRow}:$A${lastOutRow},'PB VAT'!$A{rp},'Đầu ra'!$B${outFirstDataRow}:$B${lastOutRow},'PB VAT'!$B{rp})-D{rp}-E{rp},0)";
            wsPb.Cell(rp, 7).FormulaA1 = $"SUM(D{rp}:F{rp})";
            wsPb.Cell(rp, 8).FormulaA1 = $"IF(G{rp}=0,0,C{rp}*(D{rp}/G{rp}))";
            wsPb.Cell(rp, 9).FormulaA1 = $"C{rp}-H{rp}";
            if (!usingTemplate)
                wsPb.Range(rp, 3, rp, 9).Style.NumberFormat.Format = "#,##0";
        }

        int pbTotalRow = pbHeaderRow + 5; // Row 12
        wsPb.Cell(pbTotalRow, 1).Value = $"Tổng {year}";
        if (!usingTemplate) wsPb.Row(pbTotalRow).Style.Font.Bold = true;
        for (int col = 3; col <= 9; col++)
        {
            string colLet = XLHelper.GetColumnLetterFromNumber(col);
            wsPb.Cell(pbTotalRow, col).FormulaA1 = $"SUM({colLet}8:{colLet}11)";
            if (!usingTemplate)
                wsPb.Cell(pbTotalRow, col).Style.NumberFormat.Format = "#,##0";
        }
        if (!usingTemplate) wsPb.Columns().AdjustToContents();

        // =========================================================================
        // TAB 1: THUẾ GTGT (BẢNG TỔNG HỢP VAT NĂM YYYY — đủ 34 cột chuẩn THL)
        // =========================================================================
        wsVat.Cell(5, 1).Value = $"BẢNG TỔNG HỢP VAT NĂM {year}";
        if (!usingTemplate)
        {
            wsVat.Range(5, 1, 5, 33).Merge();
            wsVat.Cell(5, 1).Style.Font.Bold = true;
            wsVat.Cell(5, 1).Style.Font.FontSize = 15;
            wsVat.Cell(5, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            wsVat.Cell(6, 3).Value = "CT - chính thức";
            wsVat.Cell(6, 3).Style.Font.Italic = true;

            wsVat.Range(7, 1, 8, 1).Merge().Value = "Năm tính thuế";
            wsVat.Range(7, 2, 8, 2).Merge().Value = "Quý";
            wsVat.Range(7, 3, 8, 3).Merge().Value = "Kỳ";
            wsVat.Range(7, 4, 7, 23).Merge().Value = "Tờ khai";
            wsVat.Range(7, 24, 7, 28).Merge().Value = "Phần mềm";
            wsVat.Range(7, 29, 7, 33).Merge().Value = "Chênh lệch TK - PM";
            wsVat.Range(7, 1, 7, 34).Style.Font.Bold = true;
            wsVat.Range(7, 1, 8, 34).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            wsVat.Range(7, 1, 8, 34).Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            wsVat.Range(7, 4, 7, 23).Style.Fill.BackgroundColor = XLColor.FromHtml("#BDD6EE");
            wsVat.Range(7, 24, 7, 28).Style.Fill.BackgroundColor = XLColor.FromHtml("#F7CAAC");

            string[] vatHeaders =
            [
                "CT 22 (Thuế GTGT khấu trừ đầu kỳ)", "CT 23 (Giá trị hàng mua vào)", "CT 24 (Tổng VAT mua vào)",
                "CT 23a (Giá trị hàng nhập khẩu)", "CT 24a (VAT hàng nhập khẩu)", "CT 25 (VAT được khấu trừ kỳ này)",
                "CT 26 (DT không chịu thuế)", "CT 29 (DT thuế suất 0%)", "CT 30 (DT thuế suất 5%)",
                "CT 31 (VAT đầu ra 5%)", "CT 32 (DT thuế suất 10%)", "CT 33 (VAT đầu ra 10%)",
                "CT 34 (Tổng DT)", "CT 37 (ĐCG thuế GTGT)", "CT 38 (ĐCT thuế GTGT)",
                "Cuối kỳ", "Chênh lệch BS-CT", "Ngày nộp tờ khai", "Chỉ tiêu điều chỉnh (37/38)", "Kỳ điều chỉnh",
                "Đầu kỳ", "Phát sinh nợ 1331", "Doanh thu (511)", "Phát sinh có 3331", "Cuối kỳ",
                "Đầu kỳ", "Đầu vào", "Doanh thu", "Đầu ra", "Cuối kỳ", "Ghi chú"
            ];
            for (int i = 0; i < vatHeaders.Length; i++)
                wsVat.Cell(8, i + 4).Value = vatHeaders[i];
            for (int c = 1; c <= 34; c++)
                wsVat.Cell(9, c).Value = c;
            wsVat.ShowGridLines = false;
            wsVat.TabColor = XLColor.FromArgb(146, 208, 80);
            wsVat.SheetView.Freeze(9, 3);
        }

        int rVat = 10;
        int? prevCheckRow = null;
        for (int q = 1; q <= 4; q++)
        {
            var qDecls = declarations.Where(d => d.Quarter == q).ToList();
            var ctDecl = qDecls.FirstOrDefault(d => d.RowKind == "CT");
            var bsDecls = qDecls.Where(d => d.RowKind != "CT").ToList();

            int ctRow = rVat++;
            ApplyRowStyles(wsVat, ctRow, vatCtStyles);
            if (vatCtHeight > 0) wsVat.Row(ctRow).Height = vatCtHeight;
            WriteDeclarationRow(wsVat, ctRow, year, q, "CT", ctDecl, usingTemplate);

            int latestDeclRow = ctRow;
            foreach (var bs in bsDecls)
            {
                int bsRow = rVat++;
                ApplyRowStyles(wsVat, bsRow, vatCtStyles);
                if (vatCtHeight > 0) wsVat.Row(bsRow).Height = vatCtHeight;
                WriteDeclarationRow(wsVat, bsRow, year, q, bs.RowKind, bs, usingTemplate);
                wsVat.Cell(bsRow, 20).FormulaA1 = $"S{bsRow}-S{ctRow}";
                latestDeclRow = bsRow;
            }

            int chkRow = rVat++;
            ApplyRowStyles(wsVat, chkRow, vatCheckStyles);
            if (vatCheckHeight > 0) wsVat.Row(chkRow).Height = vatCheckHeight;
            int pbRow = pbHeaderRow + q; // 8..11
            wsVat.Cell(chkRow, 1).Value = year;
            wsVat.Cell(chkRow, 2).Value = q;
            wsVat.Cell(chkRow, 3).Value = "Check";

            // Khối Tờ khai (Check) — khớp chính xác công thức file mẫu gốc
            if (prevCheckRow.HasValue)
                wsVat.Cell(chkRow, 4).FormulaA1 = $"MAX(0,S{prevCheckRow.Value})";
            else
                wsVat.Cell(chkRow, 4).Value = ctDecl?.Ct22 ?? 0m;

            wsVat.Cell(chkRow, 5).FormulaA1 = $"SUMIFS('Đầu vào'!$M${inFirstDataRow}:$M${lastInRow},'Đầu vào'!$A${inFirstDataRow}:$A${lastInRow},$A{chkRow},'Đầu vào'!$B${inFirstDataRow}:$B${lastInRow},$B{chkRow})";
            wsVat.Cell(chkRow, 6).FormulaA1 = $"SUMIFS('Đầu vào'!$O${inFirstDataRow}:$O${lastInRow},'Đầu vào'!$A${inFirstDataRow}:$A${lastInRow},$A{chkRow},'Đầu vào'!$B${inFirstDataRow}:$B${lastInRow},$B{chkRow})";
            wsVat.Cell(chkRow, 7).Value = 0;
            wsVat.Cell(chkRow, 8).Value = 0;
            wsVat.Cell(chkRow, 9).FormulaA1 = $"F{chkRow}-'PB VAT'!H{pbRow}";
            wsVat.Cell(chkRow, 10).FormulaA1 = $"SUMIFS('Đầu ra'!$L${outFirstDataRow}:$L${lastOutRow},'Đầu ra'!$A${outFirstDataRow}:$A${lastOutRow},$A{chkRow},'Đầu ra'!$B${outFirstDataRow}:$B${lastOutRow},$B{chkRow},'Đầu ra'!$M${outFirstDataRow}:$M${lastOutRow},\"KCT\")";
            wsVat.Cell(chkRow, 11).FormulaA1 = $"SUMIFS('Đầu ra'!$L${outFirstDataRow}:$L${lastOutRow},'Đầu ra'!$A${outFirstDataRow}:$A${lastOutRow},$A{chkRow},'Đầu ra'!$B${outFirstDataRow}:$B${lastOutRow},$B{chkRow},'Đầu ra'!$M${outFirstDataRow}:$M${lastOutRow},0)";
            wsVat.Cell(chkRow, 12).FormulaA1 = $"SUMIFS('Đầu ra'!$L${outFirstDataRow}:$L${lastOutRow},'Đầu ra'!$A${outFirstDataRow}:$A${lastOutRow},$A{chkRow},'Đầu ra'!$B${outFirstDataRow}:$B${lastOutRow},$B{chkRow},'Đầu ra'!$M${outFirstDataRow}:$M${lastOutRow},\">=0.04\",'Đầu ra'!$M${outFirstDataRow}:$M${lastOutRow},\"<0.06\")";
            wsVat.Cell(chkRow, 13).FormulaA1 = $"SUMIFS('Đầu ra'!$N${outFirstDataRow}:$N${lastOutRow},'Đầu ra'!$A${outFirstDataRow}:$A${lastOutRow},$A{chkRow},'Đầu ra'!$B${outFirstDataRow}:$B${lastOutRow},$B{chkRow},'Đầu ra'!$M${outFirstDataRow}:$M${lastOutRow},\">=0.04\",'Đầu ra'!$M${outFirstDataRow}:$M${lastOutRow},\"<0.06\")";
            wsVat.Cell(chkRow, 14).FormulaA1 = $"SUMIFS('Đầu ra'!$L${outFirstDataRow}:$L${lastOutRow},'Đầu ra'!$A${outFirstDataRow}:$A${lastOutRow},$A{chkRow},'Đầu ra'!$B${outFirstDataRow}:$B${lastOutRow},$B{chkRow})-J{chkRow}-K{chkRow}-L{chkRow}";
            wsVat.Cell(chkRow, 15).FormulaA1 = $"SUMIFS('Đầu ra'!$N${outFirstDataRow}:$N${lastOutRow},'Đầu ra'!$A${outFirstDataRow}:$A${lastOutRow},$A{chkRow},'Đầu ra'!$B${outFirstDataRow}:$B${lastOutRow},$B{chkRow})-M{chkRow}";
            wsVat.Cell(chkRow, 16).FormulaA1 = $"J{chkRow}+K{chkRow}+L{chkRow}+N{chkRow}";
            if (ctDecl?.Ct37 is > 0m) wsVat.Cell(chkRow, 17).Value = ctDecl.Ct37.Value;
            if (ctDecl?.Ct38 is > 0m) wsVat.Cell(chkRow, 18).Value = ctDecl.Ct38.Value;
            wsVat.Cell(chkRow, 19).FormulaA1 = $"D{chkRow}+I{chkRow}-Q{chkRow}+R{chkRow}-M{chkRow}-O{chkRow}";
            wsVat.Cell(chkRow, 20).FormulaA1 = $"S{chkRow}-S{latestDeclRow}";

            // Khối Phần mềm (cols 24..28: X..AB)
            var sw = softwareByQuarter != null && softwareByQuarter.TryGetValue(q, out var swQ)
                ? swQ
                : new SoftwareQuarterTotals();
            if (prevCheckRow.HasValue)
                wsVat.Cell(chkRow, 24).FormulaA1 = $"MAX(0,AB{prevCheckRow.Value})";
            else
                wsVat.Cell(chkRow, 24).Value = sw.Opening1331;
            wsVat.Cell(chkRow, 25).Value = sw.Debit1331;
            wsVat.Cell(chkRow, 26).Value = sw.Revenue511;
            wsVat.Cell(chkRow, 27).Value = sw.Credit3331;
            wsVat.Cell(chkRow, 28).FormulaA1 = $"X{chkRow}+Y{chkRow}-AA{chkRow}";

            // Khối Chênh lệch TK - PM (cols 29..33: AC..AG)
            wsVat.Cell(chkRow, 29).FormulaA1 = $"D{chkRow}-X{chkRow}";
            wsVat.Cell(chkRow, 30).FormulaA1 = $"I{chkRow}-Y{chkRow}";
            wsVat.Cell(chkRow, 31).FormulaA1 = $"Z{chkRow}-P{chkRow}";
            wsVat.Cell(chkRow, 32).FormulaA1 = $"M{chkRow}+O{chkRow}-AA{chkRow}";
            wsVat.Cell(chkRow, 33).FormulaA1 = $"S{chkRow}-AB{chkRow}";

            if (!usingTemplate)
            {
                wsVat.Range(chkRow, 4, chkRow, 20).Style.NumberFormat.Format = "#,##0";
                wsVat.Range(chkRow, 24, chkRow, 33).Style.NumberFormat.Format = "#,##0";
                wsVat.Row(chkRow).Style.Fill.BackgroundColor = XLColor.FromArgb(146, 208, 80);
                wsVat.Row(chkRow).Style.Font.Bold = true;
            }

            prevCheckRow = chkRow;
        }
        int lastVatRow = Math.Max(10, rVat - 1);
        wsVat.Range(9, 1, lastVatRow, 34).SetAutoFilter();
        if (!usingTemplate) wsVat.Columns().AdjustToContents(1, 30);

        // Bắt buộc tính sẵn giá trị (cached value) cho mọi công thức và ghi thẳng thẻ <v> vào XML để mọi trình xem (Sheets/Univer/Preview/openpyxl) hiển thị đầy đủ số liệu
        wb.FullCalculationOnLoad = true;
        wb.RecalculateAllFormulas();

        using var ms = new MemoryStream();
        wb.SaveAs(ms, new SaveOptions { EvaluateFormulasBeforeSaving = true });
        return ms.ToArray();
    }

    private static void WriteDeclarationRow(
        IXLWorksheet ws, int row, int year, int quarter, string rowKind, VatDeclarationRowData? decl, bool usingTemplate = false)
    {
        ws.Cell(row, 1).Value = year;
        ws.Cell(row, 2).Value = quarter;
        ws.Cell(row, 3).Value = rowKind;

        if (decl != null)
        {
            SetOptionalDecimal(ws, row, 4, decl.Ct22);
            SetOptionalDecimal(ws, row, 5, decl.Ct23);
            SetOptionalDecimal(ws, row, 6, decl.Ct24);
            SetOptionalDecimal(ws, row, 7, decl.Ct23a);
            SetOptionalDecimal(ws, row, 8, decl.Ct24a);
            SetOptionalDecimal(ws, row, 9, decl.Ct25);
            SetOptionalDecimal(ws, row, 10, decl.Ct26);
            SetOptionalDecimal(ws, row, 11, decl.Ct29);
            SetOptionalDecimal(ws, row, 12, decl.Ct30);
            SetOptionalDecimal(ws, row, 13, decl.Ct31);
            SetOptionalDecimal(ws, row, 14, decl.Ct32);
            SetOptionalDecimal(ws, row, 15, decl.Ct33);
            SetOptionalDecimal(ws, row, 16, decl.Ct34);
            SetOptionalDecimal(ws, row, 17, decl.Ct37);
            SetOptionalDecimal(ws, row, 18, decl.Ct38);
            ws.Cell(row, 19).FormulaA1 = $"D{row}+I{row}-Q{row}+R{row}-M{row}-O{row}";
            if (!string.IsNullOrWhiteSpace(decl.FilingDateText))
                ws.Cell(row, 21).Value = decl.FilingDateText;
        }
        else
        {
            ws.Cell(row, 19).FormulaA1 = $"D{row}+I{row}-Q{row}+R{row}-M{row}-O{row}";
        }

        if (!usingTemplate)
            ws.Range(row, 4, row, 20).Style.NumberFormat.Format = "#,##0";
    }

    private static void WritePurchaseRow(
        IXLWorksheet ws, int r, int stt, Step5EntryDto e, int fallbackYear, bool isContractorRow, bool usingTemplate = false)
    {
        bool hasDate = TryParseEntryDate(e.DocDate, out var docDt);
        int iy = hasDate ? docDt.Year : fallbackYear;
        int iq = hasDate ? ((docDt.Month - 1) / 3) + 1 : 1;

        int declY = int.TryParse(e.DeclarationYear, out var dy) ? dy : iy;
        ws.Cell(r, 1).Value = declY;

        if (isContractorRow)
        {
            ws.Cell(r, 2).Value = iq;
        }
        else if (int.TryParse(e.DeclarationQuarter, out var dq))
        {
            ws.Cell(r, 2).Value = dq;
        }
        else
        {
            ws.Cell(r, 2).Value = string.IsNullOrWhiteSpace(e.DeclarationQuarter) ? iq : e.DeclarationQuarter.Trim();
        }

        ws.Cell(r, 3).FormulaA1 = $"IF(ISNUMBER(I{r}),YEAR(I{r}),{iy})";
        ws.Cell(r, 4).FormulaA1 = $"IF(ISNUMBER(I{r}),ROUNDUP(MONTH(I{r})/3,0),{iq})";
        ws.Cell(r, 5).Value = stt;
        ws.Cell(r, 6).Value = (isContractorRow || e.IsSharedVat) ? "DC" : "";

        var (sym, no) = SplitSymbolAndNumber(e.InvoiceSymbol, e.InvoiceNo, e.DocNumber);
        ws.Cell(r, 7).Value = isContractorRow ? "" : sym;
        if (!isContractorRow && int.TryParse(no, out var numNo))
            ws.Cell(r, 8).Value = numNo;
        else
            ws.Cell(r, 8).Value = isContractorRow ? "" : no;

        WriteDateCell(ws.Cell(r, 9), hasDate ? docDt : null, e.DocDate, usingTemplate);
        ws.Cell(r, 10).Value = e.PartnerName;
        ws.Cell(r, 11).Value = e.PartnerTaxCode;
        ws.Cell(r, 12).Value = e.Description;

        decimal preTax = isContractorRow ? Math.Round(e.TotalAmount / 1.1m, 0) : e.PreTaxAmount;
        decimal vat = isContractorRow ? (e.TotalAmount - preTax) : e.VatAmount;
        decimal total = e.TotalAmount;

        ws.Cell(r, 13).Value = preTax;
        WriteVatRateCell(ws.Cell(r, 14), isContractorRow ? "0.1" : e.VatRateText, usingTemplate);
        ws.Cell(r, 15).Value = vat;
        ws.Cell(r, 16).Value = total;

        ws.Cell(r, 17).Value = isContractorRow
            ? "Thuế nhà thầu"
            : (string.IsNullOrWhiteSpace(e.InvoiceStatusText) ? "Hóa đơn mới" : e.InvoiceStatusText);
        ws.Cell(r, 18).Value = isContractorRow ? "" : e.InspectionResult;
        ws.Cell(r, 19).Value = e.RelatedInvoiceRef;
        if (TryParseEntryDate(e.RelatedInvoiceDate, out var relDt))
            WriteDateCell(ws.Cell(r, 20), relDt, e.RelatedInvoiceDate, usingTemplate);
        else
            ws.Cell(r, 20).Value = e.RelatedInvoiceDate;

        var info = !string.IsNullOrWhiteSpace(e.InformationNote) ? e.InformationNote : e.ProjectCode;
        ws.Cell(r, 21).Value = info;

        bool isKht = isContractorRow ||
                     e.ExcludeFromAmis ||
                     string.Equals(e.DeclarationQuarter, "KKK", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(e.DebitAccount, "KHT", StringComparison.OrdinalIgnoreCase);

        var glAcc = isKht ? "KHT" : AmisMasterExcelParser.SanitizeRuleAccountCode(e.DebitAccount, "6422");
        ws.Cell(r, 22).Value = glAcc;
        ws.Cell(r, 23).Value = isKht ? "" : e.PartnerCode;
        ws.Cell(r, 24).Value = isKht ? "" : e.PartnerName;
        if (!isKht && hasDate)
            WriteDateCell(ws.Cell(r, 25), docDt, e.DocDate, usingTemplate);
        ws.Cell(r, 26).Value = isKht
            ? ""
            : (!string.IsNullOrEmpty(no) ? $"{e.Description} theo hóa đơn số {no}" : e.Description);
        ws.Cell(r, 27).Value = "";
    }

    private static void WriteSalesRow(IXLWorksheet ws, int r, int stt, Step5EntryDto e, int fallbackYear, bool usingTemplate = false)
    {
        bool hasDate = TryParseEntryDate(e.DocDate, out var docDt);
        int iy = hasDate ? docDt.Year : fallbackYear;
        int iq = hasDate ? ((docDt.Month - 1) / 3) + 1 : 1;

        int declY = int.TryParse(e.DeclarationYear, out var dy) ? dy : iy;
        ws.Cell(r, 1).Value = declY;
        if (int.TryParse(e.DeclarationQuarter, out var dq))
            ws.Cell(r, 2).Value = dq;
        else
            ws.Cell(r, 2).Value = string.IsNullOrWhiteSpace(e.DeclarationQuarter) ? iq : e.DeclarationQuarter.Trim();

        ws.Cell(r, 3).FormulaA1 = $"IF(ISNUMBER(H{r}),YEAR(H{r}),{iy})";
        ws.Cell(r, 4).FormulaA1 = $"IF(ISNUMBER(H{r}),ROUNDUP(MONTH(H{r})/3,0),{iq})";
        ws.Cell(r, 5).Value = stt;

        var (sym, no) = SplitSymbolAndNumber(e.InvoiceSymbol, e.InvoiceNo, e.DocNumber);
        ws.Cell(r, 6).Value = sym;
        if (int.TryParse(no, out var numNo))
            ws.Cell(r, 7).Value = numNo;
        else
            ws.Cell(r, 7).Value = no;

        WriteDateCell(ws.Cell(r, 8), hasDate ? docDt : null, e.DocDate, usingTemplate);
        ws.Cell(r, 9).Value = e.PartnerName;
        ws.Cell(r, 10).Value = e.PartnerTaxCode;
        ws.Cell(r, 11).Value = e.Description;
        ws.Cell(r, 12).Value = e.PreTaxAmount;
        WriteVatRateCell(ws.Cell(r, 13), e.VatRateText, usingTemplate);
        ws.Cell(r, 14).Value = e.VatAmount;
        ws.Cell(r, 15).Value = e.TotalAmount;

        bool isKht = e.ExcludeFromAmis ||
                     string.Equals(e.DeclarationQuarter, "KKK", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(e.DebitAccount, "KHT", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(e.CreditAccount, "KHT", StringComparison.OrdinalIgnoreCase);

        if (e.OriginalTotal > 0m)
        {
            ws.Cell(r, 16).Value = e.OriginalTotal;
            ws.Cell(r, 17).Value = e.ExchangeRate;
            if (!isKht)
            {
                ws.Cell(r, 18).Value = e.OriginalPreTax;
                ws.Cell(r, 19).Value = e.OriginalVat;
            }
        }

        ws.Cell(r, 20).Value = string.IsNullOrWhiteSpace(e.InvoiceStatusText) ? "Hóa đơn mới" : e.InvoiceStatusText;
        ws.Cell(r, 21).Value = e.InspectionResult;
        ws.Cell(r, 22).Value = e.RelatedInvoiceRef;
        if (TryParseEntryDate(e.RelatedInvoiceDate, out var relDt))
            WriteDateCell(ws.Cell(r, 23), relDt, e.RelatedInvoiceDate, usingTemplate);
        else
            ws.Cell(r, 23).Value = e.RelatedInvoiceDate;

        var revAcc = isKht
            ? "KHT"
            : (e.DebitAccount.StartsWith("642", StringComparison.Ordinal)
                ? AmisMasterExcelParser.SanitizeRuleAccountCode(e.DebitAccount, "642")
                : AmisMasterExcelParser.SanitizeRuleAccountCode(e.CreditAccount, "5113"));
        ws.Cell(r, 24).Value = revAcc;
        ws.Cell(r, 25).Value = isKht ? "" : e.PartnerCode;
        ws.Cell(r, 26).Value = isKht ? "" : e.PartnerName;
        if (!isKht && hasDate)
            WriteDateCell(ws.Cell(r, 27), docDt, e.DocDate, usingTemplate);
        ws.Cell(r, 28).Value = e.Description;
    }

    private static void WriteCompanyHeaderBlock(IXLWorksheet ws, VatCompanyProfile company)
    {
        ws.Cell(1, 1).Value = "Tên Công ty:";
        ws.Cell(1, 2).Value = company.CompanyName;
        ws.Cell(1, 1).Style.Font.Bold = true;

        ws.Cell(2, 1).Value = "MST:";
        ws.Cell(2, 2).Value = company.TaxCode;
        ws.Cell(2, 1).Style.Font.Bold = true;

        ws.Cell(3, 1).Value = "Địa chỉ";
        ws.Cell(3, 2).Value = company.Address;
        ws.Cell(3, 1).Style.Font.Bold = true;
    }

    private static void WriteDateCell(IXLCell cell, DateTime? dt, string rawFallback, bool usingTemplate = false)
    {
        if (dt.HasValue)
        {
            cell.Value = dt.Value.Date;
            if (!usingTemplate)
                cell.Style.DateFormat.Format = "dd/mm/yyyy";
        }
        else if (!string.IsNullOrWhiteSpace(rawFallback))
        {
            cell.Value = rawFallback;
        }
    }

    private static void WriteVatRateCell(IXLCell cell, string rateToken, bool usingTemplate = false)
    {
        var t = (rateToken ?? "").Trim();
        if (string.IsNullOrEmpty(t))
        {
            cell.Value = "KCT";
            return;
        }
        if (t.EndsWith('%') && decimal.TryParse(t[..^1], NumberStyles.Any, CultureInfo.InvariantCulture, out var pct))
        {
            cell.Value = pct / 100m;
            if (!usingTemplate) cell.Style.NumberFormat.Format = "0%";
            return;
        }
        if (decimal.TryParse(t, NumberStyles.Any, CultureInfo.InvariantCulture, out var dec))
        {
            cell.Value = dec;
            if (!usingTemplate) cell.Style.NumberFormat.Format = "0%";
            return;
        }
        cell.Value = t.ToUpperInvariant();
    }

    private static string NormalizeRateToken(string raw, decimal preTax, decimal vat)
    {
        var t = raw.Trim();
        if (t.EndsWith('%') && decimal.TryParse(t[..^1], NumberStyles.Any, CultureInfo.InvariantCulture, out var pct))
            return (pct / 100m).ToString(CultureInfo.InvariantCulture);
        if (string.IsNullOrEmpty(t))
            return Step5ClassificationService.ResolveVatRateText(preTax, vat);
        return t;
    }

    private static (string Symbol, string No) SplitSymbolAndNumber(string symbol, string no, string docNumber)
    {
        if (!string.IsNullOrWhiteSpace(symbol) || !string.IsNullOrWhiteSpace(no))
            return (symbol.Trim(), no.Trim());

        var d = (docNumber ?? "").Trim();
        int dash = d.IndexOf('-');
        if (dash > 0 && dash < d.Length - 1)
            return (d[..dash].Trim(), d[(dash + 1)..].Trim());
        return ("", d);
    }

    private static bool TryParseEntryDate(string? raw, out DateTime dt)
    {
        dt = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        return DateTime.TryParseExact(
                   raw.Trim(),
                   ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy"],
                   CultureInfo.InvariantCulture,
                   DateTimeStyles.None,
                   out dt)
               || DateTime.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out dt);
    }

    private static bool IsAcceptedTaxStatus(string? status)
    {
        if (string.IsNullOrWhiteSpace(status)) return true;
        var norm = AmisMasterExcelParser.Norm(status);
        return norm.Contains("CHAP NHAN", StringComparison.Ordinal) ||
               norm.Contains("THANH CONG", StringComparison.Ordinal) ||
               !norm.Contains("TU CHOI", StringComparison.Ordinal);
    }

    private static bool TryExtractQuarterAndYear(string? kieuKy, string? kyKKhai, string? fallbackKyTinhThue, out int quarter, out int year)
    {
        quarter = 0;
        year = 0;
        foreach (var candidate in new[] { $"{kieuKy}{kyKKhai}", kyKKhai, fallbackKyTinhThue })
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            var s = candidate.Trim().ToUpperInvariant();
            var mQ = Regex.Match(s, @"(?:Q|QUÝ|QUY)?\s*0?([1-4])\s*[/\-\.]\s*(\d{4})");
            if (mQ.Success &&
                int.TryParse(mQ.Groups[1].Value, out var qVal) &&
                int.TryParse(mQ.Groups[2].Value, out var yVal))
            {
                // Nếu KieuKy là tháng ("M") và số đầu 01..12 thì quy ra quý
                if (string.Equals(kieuKy?.Trim(), "M", StringComparison.OrdinalIgnoreCase))
                    quarter = ((qVal - 1) / 3) + 1;
                else
                    quarter = qVal;
                year = yVal;
                return true;
            }

            var mMonth = Regex.Match(s, @"\b(0?[1-9]|1[0-2])\s*[/\-\.]\s*(\d{4})\b");
            if (mMonth.Success &&
                int.TryParse(mMonth.Groups[1].Value, out var mVal) &&
                int.TryParse(mMonth.Groups[2].Value, out var myVal))
            {
                quarter = ((mVal - 1) / 3) + 1;
                year = myVal;
                return true;
            }
        }
        return false;
    }

    private static int ResolveSupplementNumber(TaxDeclarationHeaderXml hdr, ToKhaiMainEntity tk)
    {
        if (int.TryParse(tk.LanBoSung?.Trim(), out var bs) && bs > 0) return bs;
        if (hdr.SoLan > 0) return hdr.SoLan;
        var loai = AmisMasterExcelParser.Norm($"{hdr.LoaiTKhai} {tk.LoaiToKhai}");
        var m = Regex.Match(loai, @"BO SUNG.*?(\d+)");
        if (m.Success && int.TryParse(m.Groups[1].Value, out var n) && n > 0) return n;
        if (loai.Contains("BO SUNG", StringComparison.Ordinal) || hdr.LoaiTKhai.Equals("B", StringComparison.OrdinalIgnoreCase))
            return 1;
        return 0;
    }

    private static decimal? ParseNullableCt(Dictionary<string, string> dict, string key)
    {
        if (!dict.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw)) return null;
        return TaxXmlParserService.ParseDecimal(raw);
    }

    private static decimal? SumNullable(decimal? a, decimal? b)
    {
        if (a == null && b == null) return null;
        return (a ?? 0m) + (b ?? 0m);
    }

    private static void SetOptionalDecimal(IXLWorksheet ws, int row, int col, decimal? val)
    {
        if (val.HasValue) ws.Cell(row, col).Value = val.Value;
    }

    private static byte[] RenderControlNotesWorkbook(Step5PeriodSnapshotDto snap)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Ghi_chu_doi_chieu");
        ws.Cell(1, 1).Value = $"GHI CHÚ ĐỐI CHIẾU & KIỂM TRA — MST {snap.CompanyTaxCode} ({snap.PeriodKey})";
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 12;

        ws.Cell(3, 1).Value = "Trạng thái phê duyệt:";
        ws.Cell(3, 2).Value = snap.Approval?.Status ?? PeriodApprovalStatus.Draft;
        ws.Cell(3, 3).Value = snap.Approval?.ReviewedBy != null ? $"Người duyệt: {snap.Approval.ReviewedBy}" : "";

        string[] headers = ["#", "Mã kiểm tra", "Nội dung kiểm tra", "Trạng thái", "Số dòng ảnh hưởng", "Chi tiết"];
        WriteHeaderRow(ws, 5, headers, "#E2E8F0");
        int r = 6;
        foreach (var c in snap.Gate2?.Checks ?? [])
        {
            ws.Cell(r, 1).Value = c.Index;
            ws.Cell(r, 2).Value = c.Code;
            ws.Cell(r, 3).Value = c.Title;
            ws.Cell(r, 4).Value = c.Status;
            ws.Cell(r, 5).Value = c.AffectedCount;
            ws.Cell(r, 6).Value = c.Detail;
            if (c.Status == GateCheckStatus.Blocker)
                ws.Cell(r, 4).Style.Fill.BackgroundColor = XLColor.FromHtml("#FEE2E2");
            else if (c.Status == GateCheckStatus.Warning)
                ws.Cell(r, 4).Style.Fill.BackgroundColor = XLColor.FromHtml("#FEF3C7");
            else
                ws.Cell(r, 4).Style.Fill.BackgroundColor = XLColor.FromHtml("#DCFCE7");
            r++;
        }

        if (snap.Gate2?.ProjectBreakdowns.Count > 0)
        {
            r += 2;
            ws.Cell(r, 1).Value = "CƠ CẤU GIÁ VỐN THEO CÔNG TRÌNH (THAM CHIẾU ~95% DOANH THU; NVL 70%, NC 20%, CPC 10%)";
            ws.Cell(r, 1).Style.Font.Bold = true;
            r++;
            WriteHeaderRow(ws, r, ["Mã CT", "Tên công trình", "Doanh thu", "NVL (1541)", "NC (1542)", "CPC (1543)", "Tổng giá vốn", "% Giá vốn / DT"], "#DBEAFE");
            r++;
            foreach (var b in snap.Gate2.ProjectBreakdowns)
            {
                ws.Cell(r, 1).Value = b.ProjectCode;
                ws.Cell(r, 2).Value = b.ProjectName;
                ws.Cell(r, 3).Value = b.Revenue;
                ws.Cell(r, 4).Value = b.Material1541;
                ws.Cell(r, 5).Value = b.Labor1542;
                ws.Cell(r, 6).Value = b.Overhead1543;
                ws.Cell(r, 7).Value = b.TotalCost;
                ws.Cell(r, 8).Value = b.CostToRevenuePct / 100m;
                ws.Range(r, 3, r, 7).Style.NumberFormat.Format = "#,##0";
                ws.Cell(r, 8).Style.NumberFormat.Format = "0.0%";
                r++;
            }
        }
        ws.Columns().AdjustToContents();

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static byte[] RenderBankVoucherWorkbook(string title, List<Step5EntryDto> items)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Du_lieu");
        ws.Cell(1, 1).Value = title.ToUpperInvariant() + " — MẪU NHẬP MISA AMIS";
        ws.Cell(1, 1).Style.Font.Bold = true;
        string[] headers = ["Ngày hạch toán", "Ngày chứng từ", "Số chứng từ", "Mã đối tượng", "Tên đối tượng", "Diễn giải", "TK Nợ", "TK Có", "Số tiền", "Mã công trình"];
        WriteHeaderRow(ws, 8, headers, "#E2E8F0");
        int r = 9;
        foreach (var e in items)
        {
            ws.Cell(r, 1).Value = e.DocDate;
            ws.Cell(r, 2).Value = e.DocDate;
            ws.Cell(r, 3).Value = e.DocNumber;
            ws.Cell(r, 4).Value = e.PartnerCode;
            ws.Cell(r, 5).Value = e.PartnerName;
            ws.Cell(r, 6).Value = e.Description;
            ws.Cell(r, 7).Value = AmisMasterExcelParser.SanitizeRuleAccountCode(e.DebitAccount, e.DebitAccount);
            ws.Cell(r, 8).Value = AmisMasterExcelParser.SanitizeRuleAccountCode(e.CreditAccount, e.CreditAccount);
            ws.Cell(r, 9).Value = e.TotalAmount;
            ws.Cell(r, 10).Value = e.ProjectCode;
            r++;
        }
        ws.Range(9, 9, Math.Max(9, r - 1), 9).Style.NumberFormat.Format = "#,##0";
        ws.Columns().AdjustToContents();
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static byte[] RenderInvoiceVoucherWorkbook(string title, List<Step5EntryDto> items)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Du_lieu");
        ws.Cell(1, 1).Value = title.ToUpperInvariant() + " — MẪU NHẬP MISA AMIS";
        ws.Cell(1, 1).Style.Font.Bold = true;
        string[] headers = ["Ngày hạch toán", "Số chứng từ", "Ký hiệu HĐ", "Số hóa đơn", "Mã đối tượng", "Tên đối tượng", "Diễn giải", "TK Nợ", "TK Có", "Tiền hàng", "TK Thuế", "Tiền thuế", "Tổng tiền", "Mã công trình", "HĐ gốc (nếu TT/ĐC)"];
        WriteHeaderRow(ws, 3, headers, "#E2E8F0");
        int r = 4;
        foreach (var e in items)
        {
            var (sym, no) = SplitSymbolAndNumber(e.InvoiceSymbol, e.InvoiceNo, e.DocNumber);
            ws.Cell(r, 1).Value = e.DocDate;
            ws.Cell(r, 2).Value = e.DocNumber;
            ws.Cell(r, 3).Value = sym;
            ws.Cell(r, 4).Value = string.IsNullOrEmpty(no) ? e.DocNumber : no;
            ws.Cell(r, 5).Value = e.PartnerCode;
            ws.Cell(r, 6).Value = e.PartnerName;
            ws.Cell(r, 7).Value = !string.IsNullOrEmpty(no) ? $"{e.Description} theo hóa đơn số {no}" : e.Description;
            ws.Cell(r, 8).Value = AmisMasterExcelParser.SanitizeRuleAccountCode(e.DebitAccount, e.DebitAccount);
            ws.Cell(r, 9).Value = AmisMasterExcelParser.SanitizeRuleAccountCode(e.CreditAccount, e.CreditAccount);
            ws.Cell(r, 10).Value = e.PreTaxAmount;
            ws.Cell(r, 11).Value = e.VatAccount;
            ws.Cell(r, 12).Value = e.VatAmount;
            ws.Cell(r, 13).Value = e.TotalAmount;
            ws.Cell(r, 14).Value = e.ProjectCode;
            ws.Cell(r, 15).Value = e.RelatedInvoiceRef;
            r++;
        }
        ws.Range(4, 10, Math.Max(4, r - 1), 10).Style.NumberFormat.Format = "#,##0";
        ws.Range(4, 12, Math.Max(4, r - 1), 13).Style.NumberFormat.Format = "#,##0";
        ws.Columns().AdjustToContents();
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static byte[] RenderNvkWorkbook(Step5PeriodSnapshotDto snap)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Chung_tu_NVK");
        ws.Cell(1, 1).Value = $"CHỨNG TỪ NGHIỆP VỤ KHÁC (NVK) — MST {snap.CompanyTaxCode} ({snap.PeriodKey})";
        ws.Cell(1, 1).Style.Font.Bold = true;
        string[] headers = ["Ngày hạch toán", "Số CT", "Diễn giải", "TK Nợ", "TK Có", "Số tiền", "Mã công trình", "Ghi chú"];
        WriteHeaderRow(ws, 3, headers, "#E2E8F0");
        var endDate = new DateTime(snap.Year, snap.Month, DateTime.DaysInMonth(snap.Year, snap.Month)).ToString("yyyy-MM-dd");
        int r = 4;

        foreach (var b in snap.Gate2?.ProjectBreakdowns ?? [])
        {
            if (b.Material1541 > 0m)
                WriteNvkRow(ws, r++, endDate, $"GV08-{snap.Month:D2}", $"Tập hợp chi phí NVL công trình {b.ProjectCode}", "1545", "1541", b.Material1541, b.ProjectCode, "GV08");
            if (b.Labor1542 > 0m)
                WriteNvkRow(ws, r++, endDate, $"GV08-{snap.Month:D2}", $"Tập hợp chi phí nhân công công trình {b.ProjectCode}", "1545", "1542", b.Labor1542, b.ProjectCode, "GV08");
            if (b.Overhead1543 > 0m)
                WriteNvkRow(ws, r++, endDate, $"GV08-{snap.Month:D2}", $"Tập hợp chi phí chung công trình {b.ProjectCode}", "1545", "1543", b.Overhead1543, b.ProjectCode, "GV08");
            if (b.Revenue > 0m && b.TotalCost > 0m)
                WriteNvkRow(ws, r++, endDate, $"GV09-{snap.Month:D2}", $"Kết chuyển giá vốn công trình {b.ProjectCode}", "632", "1545", b.TotalCost, b.ProjectCode, "GV09");
        }

        ws.Range(4, 6, Math.Max(4, r - 1), 6).Style.NumberFormat.Format = "#,##0";
        ws.Columns().AdjustToContents();
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static void WriteNvkRow(IXLWorksheet ws, int r, string date, string no, string desc, string dr, string cr, decimal amt, string projectCode, string note)
    {
        ws.Cell(r, 1).Value = date;
        ws.Cell(r, 2).Value = no;
        ws.Cell(r, 3).Value = desc;
        ws.Cell(r, 4).Value = dr;
        ws.Cell(r, 5).Value = cr;
        ws.Cell(r, 6).Value = amt;
        ws.Cell(r, 7).Value = projectCode;
        ws.Cell(r, 8).Value = note;
    }

    private static void WriteHeaderRow(IXLWorksheet ws, int row, string[] headers, string bgHex)
    {
        for (int i = 0; i < headers.Length; i++)
        {
            var cell = ws.Cell(row, i + 1);
            cell.Value = headers[i];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml(bgHex);
        }
    }
}
