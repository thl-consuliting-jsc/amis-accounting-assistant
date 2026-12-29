using AmisAssistant.Server.Modules.Identity.Infrastructure;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Microsoft.AspNetCore.DataProtection;

namespace AmisAssistant.Server.Modules.FdiEInvoice;

public sealed class MonthlyInvoiceDrive(SqlIdentityRepository? identity = null, IGoogleDriveStorageClient? storage = null,
    IGoogleDriveQuotaClient? quota = null, IDataProtectionProvider? protection = null, ILogger<MonthlyInvoiceDrive>? logger = null,
    DriveSnapshotService? snapshotService = null)
{
    public async Task<string?> PublishAsync(string mst, DateTime from, DateTime to,
        Func<InvoiceFilter,Task<List<FdiInvoiceEntity>>> read, CancellationToken ct,
        Func<string,List<FdiInvoiceEntity>,Task<List<FdiInvoiceDto>>> enrich)
    {
        if (identity == null || storage == null || quota == null || protection == null)
            return "Chưa liên kết kho Drive cho MST. Sau khi liên kết, đồng bộ lại kỳ này để tạo bảng kê.";
        var uploaded = 0;
        var stage = "vault";
        try
        {
            var linked = await identity.WithInvoiceVaultAsync(mst, async (org, vault) =>
            {
                stage = "authorize";
                var refresh = protection.CreateProtector("THL.Drive.v1", org.ToString()).Unprotect(vault.Cipher);
                var token = await storage.RefreshAccessTokenAsync(refresh, ct);
                stage = "quota";
                var check = await quota.EvaluateQuotaAsync(token, null, null, ct);
                await identity.SaveQuota(org, vault.Id, check, ct);
                if (!check.Meets10GbRequirement) throw new InvalidOperationException("Drive quota");
                stage = "folders";
                var folders = await storage.EnsureAccountingFoldersAsync(token, vault.Root, mst, ct);
                var soldYearFolders = new Dictionary<int, string>();
                var purchaseYearFolders = new Dictionary<int, string>();
                stage = "migrate";
                var soldMig = await storage.MigrateLegacyMonthlyWorkbooksAsync(token, folders.Sold, soldYearFolders, ct);
                var purchaseMig = await storage.MigrateLegacyMonthlyWorkbooksAsync(token, folders.Purchase, purchaseYearFolders, ct);
                if (soldMig.Moved + soldMig.TrashedDuplicates + purchaseMig.Moved + purchaseMig.TrashedDuplicates > 0)
                {
                    logger?.LogInformation(
                        "Migrated legacy flat Drive workbooks for {Mst}: moved={Moved}, trashedDuplicates={Trashed}, skippedManual={Skipped}",
                        mst,
                        soldMig.Moved + purchaseMig.Moved,
                        soldMig.TrashedDuplicates + purchaseMig.TrashedDuplicates,
                        soldMig.SkippedManual + purchaseMig.SkippedManual);
                }
                stage = "excel";
                async Task UploadWorkbookAsync(string direction, string key, string name, Stream data)
                {
                    var baseFolder = direction == "SOLD" ? folders.Sold : folders.Purchase;
                    var yearMap = direction == "SOLD" ? soldYearFolders : purchaseYearFolders;
                    var targetFolder = baseFolder;
                    if (TryExtractYearFromKey(key, out int year))
                    {
                        if (!yearMap.TryGetValue(year, out var yf))
                        {
                            yf = await storage.EnsureChildFolderAsync(token, baseFolder, $"Năm {year}", ct);
                            yearMap[year] = yf;
                        }
                        targetFolder = yf;
                    }
                    stage = key;
                    await storage.PutWorkbookAsync(token, targetFolder, key, name, data, ct);
                    uploaded++;
                    stage = "excel";
                }

                await WriteMonthsAsync(mst, from, to, read, UploadWorkbookAsync, enrich);
                await WriteAnnualSummariesAsync(mst, from, to, read, UploadWorkbookAsync, enrich);
            }, ct);
            logger?.LogInformation("Monthly Drive {Mst} {From:yyyy-MM} to {To:yyyy-MM}, linked={Linked}, uploaded={Uploaded}",
                mst, from, to, linked, uploaded);
            return linked ? null : "Chưa liên kết kho Drive cho MST. Sau khi liên kết, đồng bộ lại kỳ này để tạo bảng kê.";
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger?.LogWarning("Monthly Drive failed for {Mst} {From:yyyy-MM} to {To:yyyy-MM}, stage={Stage}, uploaded={Uploaded}, error={ErrorType}",
                mst, from, to, stage, uploaded, ex.GetType().Name);
            return $"Đã lưu hóa đơn eTax nhưng chưa hoàn tất bảng kê Drive ({uploaded} tệp đã cập nhật). Kiểm tra kho và đồng bộ lại kỳ này.";
        }
    }

    /// <summary>
    /// Tự động cập nhật gói chuẩn ETax_PGlite_Latest_&lt;MST&gt;.json.gz lên Kho Google Drive công ty
    /// ngay sau khi Server hoàn tất đồng bộ hóa đơn / tờ khai / giấy nộp tiền để mọi thành viên cùng nhóm MST
    /// (kể cả người mới hoặc máy cũ chưa đồng bộ) có thể tự tải về nhập vào PGlite cục bộ.
    /// </summary>
    public async Task PublishPgliteSnapshotAsync(
        string mst,
        ETaxClientSyncService clientSync,
        CancellationToken ct = default)
    {
        if (snapshotService == null || identity == null) return;
        try
        {
            var allStreams = new HashSet<string>(
                Contracts.ETaxClientStreamKeys.All,
                StringComparer.OrdinalIgnoreCase);
            var boot = await clientSync.BuildBootstrapPackageAsync(mst, allStreams, ct: ct);
            int totalRows = boot.Streams.Values.Sum(s => s.RowCount);
            if (totalRows <= 0) return;

            var gzBytes = Convert.FromBase64String(boot.CompressedPayloadBase64);
            string rev = string.Join("|", boot.Streams.OrderBy(k => k.Key).Select(k => $"{k.Key}:{k.Value.Revision}"));
            await identity.WithInvoiceVaultAsync(mst, async (org, vault) =>
            {
                await snapshotService.PublishServerSnapshotAsync(
                    org, vault, mst, gzBytes, totalRows, boot.MinSchemaVersion, rev, ct);
            }, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger?.LogWarning("Auto-publish PGlite snapshot to Drive skipped ({ErrorType})", ex.GetType().Name);
        }
    }

    public async Task<(string? DriveFileId, string? Warning)> PublishOriginalInvoicePdfAsync(
        string mst,
        FdiInvoiceEntity invoice,
        byte[] pdfBytes,
        string fileName,
        CancellationToken ct = default)
    {
        if (identity == null || storage == null || protection == null)
            return (null, "Chưa cấu hình dịch vụ Google Drive.");
        try
        {
            string? uploadedId = null;
            bool linked = await identity.WithInvoiceVaultAsync(mst, async (org, vault) =>
            {
                var refresh = protection.CreateProtector("THL.Drive.v1", org.ToString()).Unprotect(vault.Cipher);
                var token = await storage.RefreshAccessTokenAsync(refresh, ct);
                var folders = await storage.EnsureAccountingFoldersAsync(token, vault.Root, mst, ct);
                var baseFolder = string.Equals(invoice.InvoiceType, "SOLD", StringComparison.OrdinalIgnoreCase)
                    ? folders.Sold
                    : folders.Purchase;
                var date = invoice.Tdlap ?? DateTime.Today;
                var yearFolder = await storage.EnsureChildFolderAsync(token, baseFolder, $"Năm {date.Year}", ct);
                var monthFolder = await storage.EnsureChildFolderAsync(token, yearFolder, $"Tháng {date:MM} - Hóa đơn gốc PDF", ct);
                await using var ms = new MemoryStream(pdfBytes, writable: false);
                var file = await storage.UpsertManagedFileAsync(
                    token,
                    monthFolder,
                    "ORIGINAL_INVOICE_PDF",
                    "thlOriginalPdf",
                    $"{mst}-{invoice.Id}",
                    fileName,
                    "application/pdf",
                    ms,
                    new Dictionary<string, string>
                    {
                        ["thlMst"] = mst,
                        ["thlInvoiceId"] = invoice.Id,
                        ["thlInvoiceType"] = invoice.InvoiceType
                    },
                    ct);
                uploadedId = file.FileId;
            }, ct);
            return linked ? (uploadedId, null) : (null, "Chưa liên kết kho Drive cho MST.");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger?.LogWarning("Upload original invoice PDF to Drive failed for {Mst}/{InvoiceId}: {Error}",
                mst, invoice.Id, ex.Message);
            return (null, ex.Message);
        }
    }

    public async Task<Dictionary<string, string>> PublishOriginalInvoicePdfsBatchAsync(
        string mst,
        IReadOnlyList<(FdiInvoiceEntity Invoice, byte[] PdfBytes, string FileName)> items,
        CancellationToken ct = default)
    {
        var uploadedIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (items.Count == 0 || identity == null || storage == null || protection == null)
            return uploadedIds;

        try
        {
            await identity.WithInvoiceVaultAsync(mst, async (org, vault) =>
            {
                var refresh = protection.CreateProtector("THL.Drive.v1", org.ToString()).Unprotect(vault.Cipher);
                var token = await storage.RefreshAccessTokenAsync(refresh, ct);
                var folders = await storage.EnsureAccountingFoldersAsync(token, vault.Root, mst, ct);
                var yearFolderCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var monthFolderCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                foreach (var (invoice, pdfBytes, fileName) in items)
                {
                    ct.ThrowIfCancellationRequested();
                    string dir = string.Equals(invoice.InvoiceType, "SOLD", StringComparison.OrdinalIgnoreCase) ? "SOLD" : "PURCHASE";
                    var baseFolder = dir == "SOLD" ? folders.Sold : folders.Purchase;
                    var date = invoice.Tdlap ?? DateTime.Today;
                    string yearKey = $"{dir}:{date.Year}";
                    if (!yearFolderCache.TryGetValue(yearKey, out var yearFolder))
                    {
                        yearFolder = await storage.EnsureChildFolderAsync(token, baseFolder, $"Năm {date.Year}", ct);
                        yearFolderCache[yearKey] = yearFolder;
                    }
                    string monthKey = $"{yearKey}:{date:MM}";
                    if (!monthFolderCache.TryGetValue(monthKey, out var monthFolder))
                    {
                        monthFolder = await storage.EnsureChildFolderAsync(token, yearFolder, $"Tháng {date:MM} - Hóa đơn gốc PDF", ct);
                        monthFolderCache[monthKey] = monthFolder;
                    }

                    try
                    {
                        await using var ms = new MemoryStream(pdfBytes, writable: false);
                        var file = await storage.UpsertManagedFileAsync(
                            token,
                            monthFolder,
                            "ORIGINAL_INVOICE_PDF",
                            "thlOriginalPdf",
                            $"{mst}-{invoice.Id}",
                            fileName,
                            "application/pdf",
                            ms,
                            new Dictionary<string, string>
                            {
                                ["thlMst"] = mst,
                                ["thlInvoiceId"] = invoice.Id,
                                ["thlInvoiceType"] = invoice.InvoiceType
                            },
                            ct);
                        if (!string.IsNullOrWhiteSpace(file.FileId))
                            uploadedIds[invoice.Id] = file.FileId;
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        logger?.LogWarning("Batch upload original PDF failed for {Mst}/{InvoiceId}: {Error}",
                            mst, invoice.Id, ex.Message);
                    }
                }
            }, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger?.LogWarning("Batch original PDF Drive session failed for {Mst}: {Error}", mst, ex.Message);
        }

        return uploadedIds;
    }

    public async Task<(byte[]? Bytes, string? FileName)> DownloadOriginalInvoicePdfAsync(
        string mst,
        string driveFileId,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(driveFileId) || identity == null || storage == null || protection == null)
            return (null, null);

        try
        {
            byte[]? resultBytes = null;
            string? resultName = null;
            await identity.WithInvoiceVaultAsync(mst, async (org, vault) =>
            {
                var refresh = protection.CreateProtector("THL.Drive.v1", org.ToString()).Unprotect(vault.Cipher);
                var token = await storage.RefreshAccessTokenAsync(refresh, ct);
                var (stream, name, _) = await storage.DownloadFileAsync(token, driveFileId, ct);
                await using (stream)
                {
                    using var ms = new MemoryStream();
                    await stream.CopyToAsync(ms, ct);
                    resultBytes = ms.ToArray();
                    resultName = name;
                }
            }, ct);
            return (resultBytes, resultName);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger?.LogWarning("Download original invoice PDF from Drive failed for {Mst}/{FileId}: {Error}",
                mst, driveFileId, ex.Message);
            return (null, null);
        }
    }

    public static bool TryExtractYearFromKey(string key, out int year) =>
        GoogleDriveStorageClient.TryExtractYearFromMonthlyKey(key, out year);

    public static async Task WriteMonthsAsync(string mst, DateTime from, DateTime to,
        Func<InvoiceFilter,Task<List<FdiInvoiceEntity>>> read,
        Func<string,string,string,Stream,Task> put,
        Func<string,List<FdiInvoiceEntity>,Task<List<FdiInvoiceDto>>>? enrich = null)
    {
        var excel = new FdiExcelExportService();
        for (var month = new DateTime(from.Year, from.Month, 1); month <= to; month = month.AddMonths(1))
        {
            var end = month.AddMonths(1).AddDays(-1);
            foreach (var direction in new[] { "SOLD", "PURCHASE" })
            {
                var rows = await read(new InvoiceFilter { CompanyTaxCode = mst, InvoiceType = direction,
                    DateFrom = month, DateTo = end, Limit = 1000 });
                var dtos = enrich == null ? rows.Select(x => x.ToDto()) : await enrich(direction, rows);
                var invoices = FdiExportPreparation.Prepare(dtos, mst, direction, month, end);
                var temp = Directory.CreateTempSubdirectory("thl-month-");
                try
                {
                    var files = excel.ExportInvoiceType(invoices, mst, direction, month, end, temp.FullName);
                    foreach (var file in files.CreatedFiles)
                    {
                        var name = Path.GetFileName(file);
                        var kind = name.StartsWith("Chi_tiet_", StringComparison.Ordinal) ? "lines" : "summary";
                        await using var stream = File.OpenRead(file);
                        await put(direction, $"{mst}-{month:yyyyMM}-{direction}-{kind}", $"{month:MM}_{name}", stream);
                    }
                }
                finally { temp.Delete(true); }
            }
        }
    }

    public static async Task WriteAnnualSummariesAsync(string mst, DateTime from, DateTime to,
        Func<InvoiceFilter, Task<List<FdiInvoiceEntity>>> read,
        Func<string, string, string, Stream, Task> put,
        Func<string, List<FdiInvoiceEntity>, Task<List<FdiInvoiceDto>>>? enrich = null)
    {
        var excel = new FdiExcelExportService();
        for (int year = from.Year; year <= to.Year; year++)
        {
            var yearStart = new DateTime(year, 1, 1);
            var yearEnd = new DateTime(year, 12, 31);
            foreach (var direction in new[] { "SOLD", "PURCHASE" })
            {
                var rows = await read(new InvoiceFilter
                {
                    CompanyTaxCode = mst,
                    InvoiceType = direction,
                    DateFrom = yearStart,
                    DateTo = yearEnd,
                    Limit = 1000
                });
                var dtos = enrich == null ? rows.Select(x => x.ToDto()) : await enrich(direction, rows);
                var invoices = FdiExportPreparation.Prepare(dtos, mst, direction, yearStart, yearEnd);
                var temp = Directory.CreateTempSubdirectory("thl-annual-");
                try
                {
                    var files = excel.ExportAnnualInvoiceType(invoices, mst, direction, year, temp.FullName);
                    foreach (var file in files.CreatedFiles)
                    {
                        var name = Path.GetFileName(file);
                        var kind = name.Contains("Chi_tiet_", StringComparison.Ordinal) ? "annual-lines" : "annual-summary";
                        await using var stream = File.OpenRead(file);
                        await put(direction, $"{mst}-{year:0000}-{direction}-{kind}", name, stream);
                    }
                }
                finally { temp.Delete(true); }
            }
        }
    }
}
