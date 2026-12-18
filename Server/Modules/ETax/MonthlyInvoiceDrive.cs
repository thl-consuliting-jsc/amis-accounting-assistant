using AmisAssistant.Server.Modules.Identity.Infrastructure;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Microsoft.AspNetCore.DataProtection;

namespace AmisAssistant.Server.Modules.FdiEInvoice;

public sealed class MonthlyInvoiceDrive(SqlIdentityRepository identity, IGoogleDriveStorageClient storage,
    IGoogleDriveQuotaClient quota, IDataProtectionProvider protection, ILogger<MonthlyInvoiceDrive> logger)
{
    public async Task<string?> PublishAsync(string mst, DateTime from, DateTime to,
        Func<InvoiceFilter,Task<List<FdiInvoiceEntity>>> read, CancellationToken ct,
        Func<string,List<FdiInvoiceEntity>,Task<List<FdiInvoiceDto>>> enrich)
    {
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
                if (!check.Meets10GbRequirement) throw new InvalidOperationException("Drive quota");
                stage = "folders";
                var folders = await storage.EnsureAccountingFoldersAsync(token, vault.Root, mst, ct);
                stage = "excel";
                await WriteMonthsAsync(mst, from, to, read, async (direction, key, name, data) =>
                {
                    var folder = direction == "SOLD" ? folders.Sold : folders.Purchase;
                    stage = key;
                    await storage.PutWorkbookAsync(token, folder, key, name, data, ct);
                    uploaded++;
                    stage = "excel";
                }, enrich);
            }, ct);
            logger.LogInformation("Monthly Drive {Mst} {From:yyyy-MM} to {To:yyyy-MM}, linked={Linked}, uploaded={Uploaded}",
                mst, from, to, linked, uploaded);
            return linked ? null : "Chưa liên kết kho Drive cho MST. Sau khi liên kết, đồng bộ lại kỳ này để tạo bảng kê.";
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Monthly Drive failed for {Mst} {From:yyyy-MM} to {To:yyyy-MM}, stage={Stage}, uploaded={Uploaded}, error={ErrorType}",
                mst, from, to, stage, uploaded, ex.GetType().Name);
            return $"Đã lưu hóa đơn eTax nhưng chưa hoàn tất bảng kê Drive ({uploaded} tệp đã cập nhật). Kiểm tra kho và đồng bộ lại kỳ này.";
        }
    }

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
}
