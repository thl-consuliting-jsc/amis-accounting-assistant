using AmisAssistant.Server.Modules.Identity.Infrastructure;
using Microsoft.AspNetCore.DataProtection;

namespace AmisAssistant.Server.Modules.AccountingFlow.Application;

/// <summary>Lấy bảng lương của tháng từ kho Google Drive của công ty rồi đọc số liệu.</summary>
public sealed class PayrollReader(
    SqlIdentityRepository identityRepo,
    IGoogleDriveStorageClient storage,
    IDataProtectionProvider dataProtection,
    ILogger<PayrollReader> logger)
{
    private const string Category = "03_BangLuong_BHXH";

    /// <summary>Trả null khi tháng này không có bảng lương nào. Không tải được thì ghi lý do vào Problem.</summary>
    public async Task<PayrollMonth?> ReadAsync(Guid orgId, string taxCode, int month, int year, CancellationToken ct = default)
    {
        try
        {
            var files = Pick((await identityRepo.Documents(orgId, taxCode, ct, Category)).OrderByDescending(d => d.Created), month, year);
            if (files.Count == 0) return null;

            PayrollMonth? result = null;
            string token = "";
            foreach (var file in files)
            {
                if (!file.Name.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) && !file.Name.EndsWith(".xlsm", StringComparison.OrdinalIgnoreCase))
                {
                    result = Merge(result, new(file.Name, [], null, null, $"web chưa đọc được file {file.Name}, hãy gửi bản Excel .xlsx"));
                    continue;
                }
                if (await identityRepo.ResolveDrive(orgId, taxCode, file.Id, ct) is not { } target) continue;
                if (token.Length == 0)
                    token = await storage.RefreshAccessTokenAsync(
                        dataProtection.CreateProtector("THL.Drive.v1", orgId.ToString()).Unprotect(target.Key.Cipher), ct);
                var download = await storage.DownloadFileAsync(token, target.FileId, ct);
                await using var content = download.Content;
                using var buffer = new MemoryStream();
                await content.CopyToAsync(buffer, ct);
                buffer.Position = 0;
                PayrollMonth read;
                try { read = PayrollWorkbook.Read(buffer, file.Name, year, month); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Không đọc được bảng lương tháng {Month}/{Year}", month, year);
                    read = new(file.Name, [], null, null, $"không mở được file {file.Name}, hãy lưu lại bằng Excel rồi gửi lại");
                }
                result = Merge(result, read);
                if (result.People.Count > 0 && result.Employer != null) break;
            }
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Không tải được bảng lương tháng {Month}/{Year}", month, year);
            return new("", [], null, null, Unavailable);
        }
    }

    public const string Unavailable = "chưa tải được file từ Google Drive, hãy bấm Chạy phân loại lại sau";

    internal static List<StoredDocument> Pick(IEnumerable<StoredDocument> files, int month, int year) => files
        .Where(f => Path.GetFileNameWithoutExtension(f.Name).EndsWith($"_{year}{month:D2}", StringComparison.Ordinal) &&
                    (f.Name.Contains("_BangLuong", StringComparison.OrdinalIgnoreCase) || f.Name.Contains("_BHXH", StringComparison.OrdinalIgnoreCase)))
        .OrderBy(f => f.Name.Contains("_BangLuong", StringComparison.OrdinalIgnoreCase) ? 0 : 1).Take(4).ToList();

    /// <summary>Lương và BHXH có thể nằm ở hai file: file trước thiếu phần nào thì lấy phần đó ở file sau.</summary>
    internal static PayrollMonth Merge(PayrollMonth? first, PayrollMonth next)
    {
        if (first == null) return next;
        var (people, name) = first.People.Count > 0 ? (first.People, first.FileName) : next.People.Count > 0 ? (next.People, next.FileName) : (first.People, first.FileName);
        var insurance = first.Employer != null || next.Employee == null ? first : next;
        return new(name, people, insurance.Employee, insurance.Employer, people.Count > 0 || insurance.Employee != null ? "" : first.Problem);
    }
}
