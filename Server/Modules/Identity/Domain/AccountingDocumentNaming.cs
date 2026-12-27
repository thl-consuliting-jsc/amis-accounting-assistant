using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AmisAssistant.Server.Modules.Identity.Domain;

public sealed record StepDocumentCatalogItem(string Code, string Label);

public sealed record StepDocumentInspectResult(
    string Step,
    string OriginalFileName,
    long SizeBytes,
    string Category,
    string DocType,
    string? Partner,
    int Year,
    int Month,
    string SuggestedFileName,
    string TargetDrivePath,
    string ManagedKey,
    IReadOnlyList<string> Warnings);

public sealed record StepDocumentOverrideDto(
    string? DocType = null,
    string? Partner = null,
    int? Year = null,
    int? Month = null,
    // Hồ sơ gửi từ màn duyệt hợp đồng: đặt tên theo tên file và dùng lại bản cùng nội dung đã có trên Drive.
    bool FromContract = false);

public sealed record StepDocumentUploadItemResult(
    string OriginalFileName,
    bool Success,
    string? Error,
    string? DriveFileId,
    string? FileName,
    string? DrivePath,
    string? DocType,
    string? Partner,
    int? Year,
    int? Month,
    long SizeBytes,
    bool UpdatedExisting,
    string? WebViewLink);

public sealed record StepDocumentBatchUploadResult(
    string Step,
    int Total,
    int Succeeded,
    int Updated,
    int Failed,
    IReadOnlyList<StepDocumentUploadItemResult> Items);

public static partial class AccountingDocumentNaming
{
    public const string Step3Key = "STEP3";
    public const string Step4Key = "STEP4";

    public const string Step3FolderName = "Bước 3 - Bảng lương, BHXH";
    public const string Step4FolderName = "Bước 4 - Hồ sơ hợp đồng, nghiệm thu, quyết toán";

    public static readonly IReadOnlyList<StepDocumentCatalogItem> Step3Types =
    [
        new("BangLuong_BHXH", "Bảng lương & BHXH"),
        new("BangLuong", "Bảng lương"),
        new("BHXH", "BHXH / BHYT / BHTN"),
        new("ChamCong", "Bảng chấm công"),
        new("ThueTNCN", "Khấu trừ thuế TNCN"),
        new("C12", "Thông báo C12 BHXH")
    ];

    public static readonly IReadOnlyList<StepDocumentCatalogItem> Step4Types =
    [
        new("HDKT", "Hợp đồng kinh tế / Nguyên tắc"),
        new("PLHD", "Phụ lục hợp đồng"),
        new("BBNT", "Biên bản nghiệm thu / Bàn giao"),
        new("DNTT", "Đề nghị thanh toán"),
        new("QT", "Hồ sơ quyết toán"),
        new("BG", "Báo giá"),
        new("KHAC", "Hồ sơ khác")
    ];

    public static string NormalizeStep(string? raw)
    {
        var s = (raw ?? "").Trim().ToUpperInvariant();
        return s switch
        {
            "STEP3" or "B3" or "3" or "03_BANGLUONG_BHXH" => Step3Key,
            "STEP4" or "B4" or "4" or "04_HOSOHOPDONG" => Step4Key,
            _ => throw new ArgumentException("Bước tải tài liệu không hợp lệ (chỉ hỗ trợ STEP3 hoặc STEP4).")
        };
    }

    public static string GetFolderName(string step) =>
        NormalizeStep(step) == Step3Key ? Step3FolderName : Step4FolderName;

    public static int GetStepIndex(string step) =>
        NormalizeStep(step) == Step3Key ? 2 : 3;

    public static string GetDriveCategory(string step) =>
        NormalizeStep(step) == Step3Key ? "03_BangLuong_BHXH" : "04_HoSoHopDong";

    public static IReadOnlyList<StepDocumentCatalogItem> GetCatalog(string step) =>
        NormalizeStep(step) == Step3Key ? Step3Types : Step4Types;

    public static string NormalizeDocType(string step, string? raw)
    {
        var normStep = NormalizeStep(step);
        var clean = Regex.Replace((raw ?? "").Trim(), "[^A-Za-z0-9_]", "");
        var catalog = GetCatalog(normStep);
        var match = catalog.FirstOrDefault(x => string.Equals(x.Code, clean, StringComparison.OrdinalIgnoreCase));
        if (match != null) return match.Code;
        return normStep == Step3Key ? "BangLuong_BHXH" : "KHAC";
    }

    public static string SanitizePartner(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var ascii = RemoveVietnameseDiacritics(raw.Trim());
        var clean = Regex.Replace(ascii.ToUpperInvariant(), "[^A-Z0-9]+", "_").Trim('_');
        if (clean.Length > 40) clean = clean[..40].TrimEnd('_');
        return clean;
    }

    /// <summary>Tên file dài bị cắt nên thêm mã ngắn, để hai hợp đồng khác nhau không đè nhau trên Drive.
    /// Có <paramref name="sha256"/> thì luôn thêm mã theo nội dung, vì nhiều bản scan trùng tên nhau.</summary>
    public static string PartnerFromFileName(string stem, string? sha256 = null)
    {
        var full = Regex.Replace(RemoveVietnameseDiacritics(stem.Trim()).ToUpperInvariant(), "[^A-Z0-9]+", "_").Trim('_');
        if (sha256 == null && full.Length <= 40) return full;
        var code = sha256 != null ? sha256[..6].ToUpperInvariant() : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(full)))[..6];
        return $"{full[..Math.Min(33, full.Length)].TrimEnd('_')}_{code}";
    }

    public static StepDocumentInspectResult Inspect(
        string step,
        string taxCode,
        string originalFileName,
        long sizeBytes,
        StepDocumentOverrideDto? ov = null)
    {
        var normStep = NormalizeStep(step);
        var safeFileName = Path.GetFileName(originalFileName ?? "document");
        var ext = Path.GetExtension(safeFileName);
        if (string.IsNullOrWhiteSpace(ext)) ext = ".pdf";
        var warnings = new List<string>();

        var detectedType = !string.IsNullOrWhiteSpace(ov?.DocType)
            ? NormalizeDocType(normStep, ov.DocType)
            : DetectDocType(normStep, safeFileName);

        string? partner = normStep == Step4Key
            ? SanitizePartner(!string.IsNullOrWhiteSpace(ov?.Partner) ? ov.Partner : DetectPartner(safeFileName, taxCode))
            : null;

        int year;
        int month;
        if (ov?.Year is >= 2000 and <= 2100 && ov?.Month is >= 1 and <= 12)
        {
            year = ov.Year.Value;
            month = ov.Month.Value;
        }
        else if (TryExtractPeriod(safeFileName, out var fnYear, out var fnMonth))
        {
            year = ov?.Year is >= 2000 and <= 2100 ? ov.Year.Value : fnYear;
            month = ov?.Month is >= 1 and <= 12 ? ov.Month.Value : fnMonth;
        }
        else
        {
            var now = DateTime.UtcNow.AddHours(7);
            year = ov?.Year is >= 2000 and <= 2100 ? ov.Year.Value : now.Year;
            month = ov?.Month is >= 1 and <= 12 ? ov.Month.Value : now.Month;
            warnings.Add("Không tự phát hiện được tháng/năm từ tên tệp; tạm dùng tháng hiện tại (vui lòng kiểm tra lại).");
        }

        if (normStep == Step4Key && string.IsNullOrWhiteSpace(partner))
        {
            warnings.Add("Chưa rõ tên đối tác / công trình; bạn có thể nhập ngắn gọn (VD: BBHOUSE, VCI) để tên tệp rõ nghĩa hơn.");
        }

        var suggestedName = BuildStandardFileName(normStep, taxCode, year, month, detectedType, partner, ext);
        var drivePath = BuildDrivePath(normStep, year, suggestedName);
        var managedKey = BuildManagedKey(normStep, taxCode, year, month, detectedType, partner);

        return new StepDocumentInspectResult(
            normStep,
            safeFileName,
            sizeBytes,
            GetDriveCategory(normStep),
            detectedType,
            partner,
            year,
            month,
            suggestedName,
            drivePath,
            managedKey,
            warnings);
    }

    public static string BuildStandardFileName(
        string step,
        string taxCode,
        int year,
        int month,
        string docType,
        string? partner,
        string originalExtension)
    {
        var normStep = NormalizeStep(step);
        var safeMst = Regex.Replace((taxCode ?? "").Trim(), "[^0-9A-Za-z-]", "");
        var safeType = NormalizeDocType(normStep, docType);
        var safeMonth = Math.Clamp(month, 1, 12);
        var safeYear = year is >= 2000 and <= 2100 ? year : DateTime.UtcNow.Year;
        var ext = string.IsNullOrWhiteSpace(originalExtension) ? ".pdf" : originalExtension.Trim().ToLowerInvariant();
        if (!ext.StartsWith('.')) ext = "." + ext;

        if (normStep == Step3Key)
            return $"{safeMonth:00}_{safeMst}_{safeType}_{safeYear:0000}{safeMonth:00}{ext}";

        var cleanPartner = SanitizePartner(partner);
        return string.IsNullOrWhiteSpace(cleanPartner)
            ? $"{safeMonth:00}_{safeMst}_{safeType}_{safeYear:0000}{safeMonth:00}{ext}"
            : $"{safeMonth:00}_{safeMst}_{safeType}_{cleanPartner}_{safeYear:0000}{safeMonth:00}{ext}";
    }

    public static string BuildManagedKey(
        string step,
        string taxCode,
        int year,
        int month,
        string docType,
        string? partner)
    {
        var normStep = NormalizeStep(step);
        var safeMst = Regex.Replace((taxCode ?? "").Trim(), "[^0-9A-Za-z-]", "");
        var safeType = NormalizeDocType(normStep, docType);
        var safeMonth = Math.Clamp(month, 1, 12);
        var safeYear = year is >= 2000 and <= 2100 ? year : DateTime.UtcNow.Year;
        var bTag = normStep == Step3Key ? "B3" : "B4";
        if (normStep == Step3Key)
            return $"{safeMst}-{bTag}-{safeYear:0000}{safeMonth:00}-{safeType}";

        var cleanPartner = SanitizePartner(partner);
        return string.IsNullOrWhiteSpace(cleanPartner)
            ? $"{safeMst}-{bTag}-{safeYear:0000}{safeMonth:00}-{safeType}"
            : $"{safeMst}-{bTag}-{safeYear:0000}{safeMonth:00}-{safeType}-{cleanPartner}";
    }

    public static string BuildDrivePath(string step, int year, string standardFileName) =>
        $"{GetFolderName(step)} / Năm {year:0000} / {standardFileName}";

    private static string DetectDocType(string normStep, string fileName)
    {
        var norm = RemoveVietnameseDiacritics(Path.GetFileNameWithoutExtension(fileName)).ToUpperInvariant();
        if (normStep == Step3Key)
        {
            if (norm.Contains("C12")) return "C12";
            if (norm.Contains("CHAM CONG") || norm.Contains("CHAMCONG")) return "ChamCong";
            if (norm.Contains("TNCN")) return "ThueTNCN";
            bool hasLuong = norm.Contains("LUONG") || norm.Contains("PAYROLL");
            bool hasBhxh = norm.Contains("BHXH") || norm.Contains("BHYT") || norm.Contains("BHTN");
            if (hasLuong && hasBhxh) return "BangLuong_BHXH";
            if (hasBhxh) return "BHXH";
            if (hasLuong) return "BangLuong";
            return "BangLuong_BHXH";
        }

        if (norm.Contains("BBNT") || norm.Contains("NGHIEM THU") || norm.Contains("BAN GIAO")) return "BBNT";
        if (norm.Contains("DNTT") || norm.Contains("DE NGHI THANH TOAN")) return "DNTT";
        if (norm.Contains("PLHD") || norm.Contains("PHU LUC")) return "PLHD";
        if (norm.Contains("QUYET TOAN") || Regex.IsMatch(norm, @"\bQT\b")) return "QT";
        if (norm.Contains("BAO GIA") || Regex.IsMatch(norm, @"\bBG\b")) return "BG";
        if (norm.Contains("HDKT") || norm.Contains("HDNT") || norm.Contains("HDVV") || norm.Contains("HOP DONG")) return "HDKT";
        return "KHAC";
    }

    private static string? DetectPartner(string fileName, string taxCode)
    {
        var stem = RemoveVietnameseDiacritics(Path.GetFileNameWithoutExtension(fileName));
        var parts = stem.Split(['_', '-'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var normMst = Regex.Replace(taxCode ?? "", "[^0-9]", "");
        foreach (var part in parts.Reverse())
        {
            var p = part.Trim();
            if (p.Length < 2) continue;
            if (Regex.IsMatch(p, @"^\d{4}$") || Regex.IsMatch(p, @"^\d{6,8}$") || Regex.IsMatch(p, @"^\d{1,2}\.\d{1,2}\.\d{4}$")) continue;
            if (Regex.IsMatch(p, @"^T\d{1,2}(\.\d{4})?$", RegexOptions.IgnoreCase)) continue;
            if (!string.IsNullOrEmpty(normMst) && Regex.Replace(p, "[^0-9]", "") == normMst) continue;
            var up = p.ToUpperInvariant();
            if (up is "HDKT" or "PLHD" or "BBNT" or "DNTT" or "QT" or "BG" or "BAN" or "GIAO" or "QUYET" or "TOAN") continue;
            return SanitizePartner(p);
        }
        return null;
    }

    public static bool TryExtractPeriod(string fileName, out int year, out int month)
    {
        year = 0;
        month = 0;
        if (string.IsNullOrWhiteSpace(fileName)) return false;

        var fullDate = FullDateVnRegex().Match(fileName);
        if (fullDate.Success &&
            int.TryParse(fullDate.Groups["month"].Value, out var mo0) && mo0 is >= 1 and <= 12 &&
            int.TryParse(fullDate.Groups["year"].Value, out var yr0) && yr0 is >= 2000 and <= 2100)
        {
            year = yr0;
            month = mo0;
            return true;
        }

        var isoDate = IsoDateRegex().Match(fileName);
        if (isoDate.Success &&
            int.TryParse(isoDate.Groups["year"].Value, out var yrIso) && yrIso is >= 2000 and <= 2100 &&
            int.TryParse(isoDate.Groups["month"].Value, out var moIso) && moIso is >= 1 and <= 12)
        {
            year = yrIso;
            month = moIso;
            return true;
        }

        var my = MonthYearRegex().Match(fileName);
        if (my.Success &&
            int.TryParse(my.Groups["month"].Value, out var mo1) && mo1 is >= 1 and <= 12 &&
            int.TryParse(my.Groups["year"].Value, out var yr1) && yr1 is >= 2000 and <= 2100)
        {
            year = yr1;
            month = mo1;
            return true;
        }

        var ym = YearMonthRegex().Match(fileName);
        if (ym.Success &&
            int.TryParse(ym.Groups["year"].Value, out var yr2) && yr2 is >= 2000 and <= 2100 &&
            int.TryParse(ym.Groups["month"].Value, out var mo2) && mo2 is >= 1 and <= 12)
        {
            year = yr2;
            month = mo2;
            return true;
        }

        return false;
    }

    private static string RemoveVietnameseDiacritics(string input)
    {
        if (string.IsNullOrEmpty(input)) return "";
        var decomposed = input.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(ch switch
            {
                'đ' => 'd',
                'Đ' => 'D',
                _ => ch
            });
        }
        return sb.ToString();
    }

    [GeneratedRegex(@"(?<!\d)(?:\d{1,2})[\.\-/](?<month>0?[1-9]|1[0-2])[\.\-/](?<year>20\d{2})(?!\d)")]
    private static partial Regex FullDateVnRegex();

    [GeneratedRegex(@"(?<!\d)(?<year>20\d{2})[\.\-/](?<month>0?[1-9]|1[0-2])[\.\-/]\d{1,2}(?!\d)")]
    private static partial Regex IsoDateRegex();

    [GeneratedRegex(@"(?:^|[\s_\-\.])(?:T|Thang\s*)?(?<month>0?[1-9]|1[0-2])[\.\-_/\s](?<year>20\d{2})(?:\b|[^0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex MonthYearRegex();

    [GeneratedRegex(@"(?:^|[\s_\-\.])(?<year>20\d{2})[\.\-_/]?(?<month>0[1-9]|1[0-2])(?:\b|[^0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex YearMonthRegex();
}
