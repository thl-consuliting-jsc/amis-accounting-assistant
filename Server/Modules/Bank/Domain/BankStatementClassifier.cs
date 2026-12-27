using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AmisAssistant.Server.Modules.Bank.Contracts;
using ClosedXML.Excel;

namespace AmisAssistant.Server.Modules.Bank.Domain;

public static partial class BankStatementClassifier
{
    public const string Step2FolderName = "Bước 2 - Tải sao kê ngân hàng";

    private sealed record BankRule(string Code, string ShortName, string FullName, string[] ContentTokens, string[] FileNameTokens);

    private static readonly BankRule[] Rules =
    [
        new("MB", "MB Bank", "Ngân hàng TMCP Quân Đội (MB)",
            ["NGAN HANG TMCP QUAN DOI", "MILITARY COMMERCIAL JOINT STOCK BANK", "MB BANK", "MBBANK"],
            ["MBBANK", "MB_BANK", "MB-BANK", " MB ", "_MB_", "-MB-", "SAOKE_MB", "SAO_KE_MB"]),
        new("VCB", "Vietcombank", "Ngân hàng TMCP Ngoại thương Việt Nam (Vietcombank)",
            ["NGOAI THUONG VIET NAM", "VIETCOMBANK", "JOINT STOCK COMMERCIAL BANK FOR FOREIGN TRADE"],
            ["VIETCOMBANK", "VCB"]),
        new("TCB", "Techcombank", "Ngân hàng TMCP Kỹ thương Việt Nam (Techcombank)",
            ["KY THUONG VIET NAM", "TECHCOMBANK", "VIETNAM TECHNOLOGICAL AND COMMERCIAL"],
            ["TECHCOMBANK", "TCB"]),
        new("BIDV", "BIDV", "Ngân hàng TMCP Đầu tư và Phát triển Việt Nam (BIDV)",
            ["DAU TU VA PHAT TRIEN VIET NAM", "BANK FOR INVESTMENT AND DEVELOPMENT", "BIDV"],
            ["BIDV"]),
        new("CTG", "VietinBank", "Ngân hàng TMCP Công thương Việt Nam (VietinBank)",
            ["CONG THUONG VIET NAM", "VIETINBANK", "VIETNAM JOINT STOCK COMMERCIAL BANK FOR INDUSTRY AND TRADE"],
            ["VIETINBANK", "CTG"]),
        new("ACB", "ACB", "Ngân hàng TMCP Á Châu (ACB)",
            ["NGAN HANG TMCP A CHAU", "ASIA COMMERCIAL BANK", "ASIA COMMERCIAL JOINT STOCK BANK"],
            ["ACB"]),
        new("VPB", "VPBank", "Ngân hàng TMCP Việt Nam Thịnh Vượng (VPBank)",
            ["VIET NAM THINH VUONG", "VPBANK", "VIETNAM PROSPERITY"],
            ["VPBANK", "VPB"]),
        new("STB", "Sacombank", "Ngân hàng TMCP Sài Gòn Thương Tín (Sacombank)",
            ["SAI GON THUONG TIN", "SACOMBANK"],
            ["SACOMBANK", "STB"]),
        new("TPB", "TPBank", "Ngân hàng TMCP Tiên Phong (TPBank)",
            ["TIEN PHONG", "TPBANK"],
            ["TPBANK", "TPB"]),
        new("VBA", "Agribank", "Ngân hàng Nông nghiệp và Phát triển Nông thôn (Agribank)",
            ["NONG NGHIEP VA PHAT TRIEN NONG THON", "AGRIBANK"],
            ["AGRIBANK", "VBA"]),
        new("SHB", "SHB", "Ngân hàng TMCP Sài Gòn - Hà Nội (SHB)",
            ["SAI GON - HA NOI", "SAI GON HA NOI", "SAIGON - HANOI COMMERCIAL"],
            ["SHB"]),
        new("HDB", "HDBank", "Ngân hàng TMCP Phát triển TP.HCM (HDBank)",
            ["PHAT TRIEN THANH PHO HO CHI MINH", "PHAT TRIEN TP", "HDBANK"],
            ["HDBANK", "HDB"]),
        new("VIB", "VIB", "Ngân hàng TMCP Quốc tế Việt Nam (VIB)",
            ["QUOC TE VIET NAM", "VIETNAM INTERNATIONAL COMMERCIAL"],
            ["VIB"]),
        new("MSB", "MSB", "Ngân hàng TMCP Hàng Hải Việt Nam (MSB)",
            ["HANG HAI VIET NAM", "MARITIME COMMERCIAL", "MARITIME BANK"],
            ["MSB", "MARITIME"]),
        new("OCB", "OCB", "Ngân hàng TMCP Phương Đông (OCB)",
            ["NGAN HANG TMCP PHUONG DONG", "ORIENT COMMERCIAL"],
            ["OCB"]),
        new("EIB", "Eximbank", "Ngân hàng TMCP Xuất Nhập khẩu Việt Nam (Eximbank)",
            ["XUAT NHAP KHAU VIET NAM", "EXIMBANK"],
            ["EXIMBANK", "EIB"]),
        new("SEAB", "SeABank", "Ngân hàng TMCP Đông Nam Á (SeABank)",
            ["DONG NAM A", "SOUTHEAST ASIA COMMERCIAL", "SEABANK"],
            ["SEABANK", "SEAB"]),
        new("LPB", "LPBank", "Ngân hàng TMCP Lộc Phát Việt Nam (LPBank)",
            ["LOC PHAT VIET NAM", "LIEN VIET", "LPBANK"],
            ["LPBANK", "LPB", "LIENVIET"]),
        new("NAB", "Nam A Bank", "Ngân hàng TMCP Nam Á (Nam A Bank)",
            ["NGAN HANG TMCP NAM A", "NAM A COMMERCIAL"],
            ["NAMABANK", "NAM_A"]),
        new("ABB", "ABBank", "Ngân hàng TMCP An Bình (ABBank)",
            ["NGAN HANG TMCP AN BINH", "AN BINH COMMERCIAL", "ABBANK"],
            ["ABBANK", "ABB"]),
        new("SCB", "SCB", "Ngân hàng TMCP Sài Gòn (SCB)",
            ["NGAN HANG TMCP SAI GON", "SAIGON COMMERCIAL BANK"],
            ["SCB"]),
        new("KHAC", "Ngân hàng khác", "Chưa nhận diện / Ngân hàng khác", [], [])
    ];

    public static IReadOnlyList<BankCatalogItemDto> Catalog { get; } =
        Rules.Select(r => new BankCatalogItemDto(r.Code, r.FullName, r.ShortName)).ToArray();

    public static string NormalizeBankCode(string? code)
    {
        var clean = Regex.Replace((code ?? "").Trim().ToUpperInvariant(), "[^A-Z0-9]", "");
        return Rules.Any(r => r.Code == clean) ? clean : "KHAC";
    }

    public static string GetBankName(string? code)
    {
        var norm = NormalizeBankCode(code);
        return Rules.First(r => r.Code == norm).FullName;
    }

    public static string GetBankShortName(string? code)
    {
        var norm = NormalizeBankCode(code);
        return Rules.First(r => r.Code == norm).ShortName;
    }

    public static string? SanitizeAccountNumber(string? accountNumber)
    {
        if (string.IsNullOrWhiteSpace(accountNumber)) return null;
        var clean = Regex.Replace(accountNumber.Trim(), "[^A-Za-z0-9]", "");
        return clean.Length is >= 4 and <= 24 ? clean : null;
    }

    public static string BuildStandardFileName(
        string taxCode,
        int year,
        int month,
        string bankCode,
        string? accountNumber,
        string originalExtension)
    {
        var safeMst = Regex.Replace((taxCode ?? "").Trim(), "[^0-9A-Za-z-]", "");
        var safeBank = NormalizeBankCode(bankCode);
        var safeAcc = SanitizeAccountNumber(accountNumber);
        var safeMonth = Math.Clamp(month, 1, 12);
        var safeYear = year is >= 2000 and <= 2100 ? year : DateTime.UtcNow.Year;
        var ext = string.IsNullOrWhiteSpace(originalExtension) ? ".xlsx" : originalExtension.Trim().ToLowerInvariant();
        if (!ext.StartsWith('.')) ext = "." + ext;

        return string.IsNullOrWhiteSpace(safeAcc)
            ? $"{safeMonth:00}_{safeMst}_SaoKe_{safeBank}_{safeYear:0000}{safeMonth:00}{ext}"
            : $"{safeMonth:00}_{safeMst}_SaoKe_{safeBank}_{safeAcc}_{safeYear:0000}{safeMonth:00}{ext}";
    }

    /// <summary>Không rõ ngân hàng thì lấy theo tài khoản cùng số đã có, để không sinh thêm tài khoản "Ngân hàng khác".</summary>
    public static string ResolveKnownBank(string bankCode, string? accountNumber, IEnumerable<BankAccountRowDto> known)
    {
        if (bankCode != "KHAC" || string.IsNullOrWhiteSpace(accountNumber)) return bankCode;
        var codes = known.Where(a => a.BankCode != "KHAC" && string.Equals(a.AccountNumber, accountNumber, StringComparison.OrdinalIgnoreCase))
            .Select(a => a.BankCode).Distinct().ToList();
        return codes.Count == 1 ? codes[0] : bankCode;
    }

    public static string BuildManagedKey(
        string taxCode,
        int year,
        int month,
        string bankCode,
        string? accountNumber)
    {
        var safeMst = Regex.Replace((taxCode ?? "").Trim(), "[^0-9A-Za-z-]", "");
        var safeBank = NormalizeBankCode(bankCode);
        var safeAcc = SanitizeAccountNumber(accountNumber) ?? "NA";
        var safeMonth = Math.Clamp(month, 1, 12);
        var safeYear = year is >= 2000 and <= 2100 ? year : DateTime.UtcNow.Year;
        return $"{safeMst}-{safeYear:0000}{safeMonth:00}-{safeBank}-{safeAcc}";
    }

    public static string BuildDrivePath(int year, string standardFileName) =>
        $"{Step2FolderName} / Năm {year:0000} / {standardFileName}";

    public static (string BankCode, string BankName, string? AccountNumber, int? Year, int? Month, string DrivePath)
        ParseStandardFileName(string fileName)
    {
        var m = StandardFileNameRegex().Match(fileName ?? "");
        if (m.Success)
        {
            var bankCode = NormalizeBankCode(m.Groups["bank"].Value);
            var acc = m.Groups["acc"].Success ? m.Groups["acc"].Value : null;
            int? year = int.TryParse(m.Groups["year"].Value, out var y) ? y : null;
            int? month = int.TryParse(m.Groups["month"].Value, out var mo) ? mo : null;
            var path = year.HasValue ? BuildDrivePath(year.Value, fileName!) : $"{Step2FolderName} / {fileName}";
            return (bankCode, GetBankShortName(bankCode), acc, year, month, path);
        }

        var fallbackBank = DetectBankFromFileName(fileName ?? "") ?? "KHAC";
        TryExtractPeriodFromFileName(fileName ?? "", out var fbYear, out var fbMonth);
        var fbAcc = ExtractAccountFromFileName(fileName ?? "", null);
        var fbPath = fbYear.HasValue ? BuildDrivePath(fbYear.Value, fileName ?? "") : $"{Step2FolderName} / {fileName}";
        return (fallbackBank, GetBankShortName(fallbackBank), fbAcc, fbYear, fbMonth, fbPath);
    }

    public static BankStatementInspectResult Inspect(
        string companyTaxCode,
        string originalFileName,
        Stream stream,
        long sizeBytes)
    {
        var warnings = new List<string>();
        var ext = Path.GetExtension(originalFileName).ToLowerInvariant();

        string? bankCode = null;
        string? accountNumber = null;
        string? detectedTaxCode = null;
        string? branch = null;
        string currency = "VND";
        DateTime? periodFrom = null;
        DateTime? periodTo = null;
        decimal? openingBalance = null;
        int txCount = 0;
        decimal totalDebit = 0;
        decimal totalCredit = 0;
        bool parsedWorkbook = false;

        if (ext is ".xlsx" or ".xlsm")
        {
            try
            {
                if (stream.CanSeek) stream.Position = 0;
                using var wb = new XLWorkbook(stream);
                var ws = wb.Worksheets.FirstOrDefault();
                if (ws != null)
                {
                    parsedWorkbook = true;
                    AnalyzeWorksheet(
                        ws,
                        ref bankCode,
                        ref accountNumber,
                        ref detectedTaxCode,
                        ref branch,
                        ref currency,
                        ref periodFrom,
                        ref periodTo,
                        ref openingBalance,
                        ref txCount,
                        ref totalDebit,
                        ref totalCredit);
                }
            }
            catch
            {
                warnings.Add("Không đọc được nội dung Excel bằng ClosedXML; hệ thống tự suy luận từ tên tệp.");
            }
        }
        else if (ext is ".csv" or ".txt")
        {
            try
            {
                if (stream.CanSeek) stream.Position = 0;
                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
                var lines = new List<string>();
                for (int i = 0; i < 40 && !reader.EndOfStream; i++)
                {
                    var line = reader.ReadLine();
                    if (!string.IsNullOrWhiteSpace(line)) lines.Add(line);
                }
                var joined = string.Join("\n", lines);
                bankCode = DetectBankFromText(joined);
                accountNumber = ExtractAccountFromText(joined);
                detectedTaxCode = ExtractTaxCodeFromText(joined);
                ExtractPeriodFromText(joined, ref periodFrom, ref periodTo);
            }
            catch
            {
                warnings.Add("Không đọc được nội dung CSV; hệ thống tự suy luận từ tên tệp.");
            }
        }
        else
        {
            warnings.Add($"Định dạng {ext} chưa hỗ trợ đọc sâu nội dung; hệ thống nhận diện qua tên tệp (bạn có thể chỉnh lại Ngân hàng / Kỳ trước khi lưu).");
        }

        // Fallback to filename when content did not provide fields
        bool bankFromContent = !string.IsNullOrWhiteSpace(bankCode);
        bankCode ??= DetectBankFromFileName(originalFileName) ?? "KHAC";
        accountNumber ??= ExtractAccountFromFileName(originalFileName, companyTaxCode);

        int year;
        int month;
        if (periodFrom.HasValue)
        {
            year = periodFrom.Value.Year;
            month = periodFrom.Value.Month;
        }
        else if (periodTo.HasValue)
        {
            year = periodTo.Value.Year;
            month = periodTo.Value.Month;
        }
        else if (TryExtractPeriodFromFileName(originalFileName, out var fnYear, out var fnMonth) && fnYear.HasValue && fnMonth.HasValue)
        {
            year = fnYear.Value;
            month = fnMonth.Value;
        }
        else
        {
            var now = DateTime.UtcNow.AddHours(7);
            year = now.Year;
            month = now.Month;
            warnings.Add("Không tìm thấy tháng/năm trong tệp; tạm chọn tháng hiện tại (vui lòng kiểm tra lại).");
        }

        if (bankCode == "KHAC")
        {
            warnings.Add("Chưa tự nhận diện được ngân hàng; vui lòng chọn đúng ngân hàng trước khi lưu lên Drive.");
        }

        if (string.IsNullOrWhiteSpace(accountNumber))
        {
            warnings.Add("Chưa tìm thấy số tài khoản ngân hàng trong tệp; bạn có thể nhập bổ sung để đặt tên chuẩn hơn.");
        }

        bool taxMismatch = false;
        if (!string.IsNullOrWhiteSpace(detectedTaxCode) && !string.IsNullOrWhiteSpace(companyTaxCode))
        {
            var normDetected = Regex.Replace(detectedTaxCode, "[^0-9]", "");
            var normCompany = Regex.Replace(companyTaxCode, "[^0-9]", "");
            if (!string.Equals(normDetected, normCompany, StringComparison.OrdinalIgnoreCase))
            {
                taxMismatch = true;
                warnings.Add($"Cảnh báo: MST trong file sao kê ({detectedTaxCode}) khác với MST đang chọn ({companyTaxCode}).");
            }
        }

        string confidence = bankFromContent && !string.IsNullOrWhiteSpace(accountNumber) && periodFrom.HasValue
            ? "HIGH"
            : bankCode != "KHAC" && (parsedWorkbook || !string.IsNullOrWhiteSpace(accountNumber))
                ? "MEDIUM"
                : "LOW";

        var suggestedName = BuildStandardFileName(companyTaxCode, year, month, bankCode, accountNumber, ext);
        var targetPath = BuildDrivePath(year, suggestedName);
        var managedKey = BuildManagedKey(companyTaxCode, year, month, bankCode, accountNumber);

        return new BankStatementInspectResult(
            OriginalFileName: Path.GetFileName(originalFileName),
            SizeBytes: sizeBytes,
            BankCode: bankCode,
            BankName: GetBankName(bankCode),
            AccountNumber: accountNumber,
            Year: year,
            Month: month,
            PeriodFrom: periodFrom?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            PeriodTo: periodTo?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DetectedTaxCode: detectedTaxCode,
            TaxCodeMismatch: taxMismatch,
            Currency: currency,
            Branch: branch,
            TransactionCount: txCount,
            OpeningBalance: openingBalance,
            TotalDebit: totalDebit,
            TotalCredit: totalCredit,
            Confidence: confidence,
            SuggestedFileName: suggestedName,
            TargetDrivePath: targetPath,
            ManagedKey: managedKey,
            Warnings: warnings);
    }

    private static void AnalyzeWorksheet(
        IXLWorksheet ws,
        ref string? bankCode,
        ref string? accountNumber,
        ref string? detectedTaxCode,
        ref string? branch,
        ref string currency,
        ref DateTime? periodFrom,
        ref DateTime? periodTo,
        ref decimal? openingBalance,
        ref int txCount,
        ref decimal totalDebit,
        ref decimal totalCredit)
    {
        var lastRow = Math.Min(ws.LastRowUsed()?.RowNumber() ?? 0, 5000);
        var lastCol = Math.Min(ws.LastColumnUsed()?.ColumnNumber() ?? 0, 20);
        if (lastRow == 0 || lastCol == 0) return;

        var headerText = new StringBuilder();
        int headerScanRows = Math.Min(lastRow, 35);
        int tableHeaderRow = -1;
        int dateCol = -1, debitCol = -1, creditCol = -1;

        for (int r = 1; r <= headerScanRows; r++)
        {
            int rowDebit = -1, rowCredit = -1, rowDate = -1;
            for (int c = 1; c <= lastCol; c++)
            {
                var cellText = ws.Cell(r, c).GetFormattedString().Trim();
                if (string.IsNullOrEmpty(cellText)) continue;

                headerText.AppendLine(cellText);
                var norm = NormalizeAsciiUpper(cellText);

                if (rowDate < 0 && (norm.Contains("NGAY GIAO DICH") || norm.Contains("NGAY HACH TOAN") || norm.Contains("TRANSACTION DATE") || norm.Contains("POSTING DATE")))
                    rowDate = c;
                if (rowDebit < 0 && (norm.Contains("PHAT SINH NO") || norm.Contains("GHI NO") || norm == "NO" || norm.Contains("DEBIT")))
                    rowDebit = c;
                if (rowCredit < 0 && (norm.Contains("PHAT SINH CO") || norm.Contains("GHI CO") || norm == "CO" || norm.Contains("CREDIT")))
                    rowCredit = c;
            }

            if (tableHeaderRow < 0 && rowDebit > 0 && rowCredit > 0)
            {
                tableHeaderRow = r;
                dateCol = rowDate;
                debitCol = rowDebit;
                creditCol = rowCredit;
            }
        }

        var allHeader = headerText.ToString();
        bankCode = DetectBankFromText(allHeader);
        accountNumber = ExtractAccountFromText(allHeader);
        detectedTaxCode = ExtractTaxCodeFromText(allHeader);
        branch = ExtractBranchFromText(allHeader);
        var detectedCurrency = ExtractCurrencyFromText(allHeader);
        if (!string.IsNullOrWhiteSpace(detectedCurrency)) currency = detectedCurrency;
        ExtractPeriodFromText(allHeader, ref periodFrom, ref periodTo);
        openingBalance = ExtractOpeningBalanceFromText(allHeader);

        if (tableHeaderRow > 0)
        {
            DateTime? minTxDate = null;
            DateTime? maxTxDate = null;

            for (int r = tableHeaderRow + 1; r <= lastRow; r++)
            {
                var debitVal = TryReadDecimal(ws.Cell(r, debitCol));
                var creditVal = TryReadDecimal(ws.Cell(r, creditCol));
                DateTime? rowDate = dateCol > 0 ? TryReadDate(ws.Cell(r, dateCol)) : null;

                // Stop or skip summary/total footer rows
                var firstCellsNorm = NormalizeAsciiUpper(
                    (ws.Cell(r, 1).GetFormattedString() + " " + (dateCol > 0 ? ws.Cell(r, dateCol).GetFormattedString() : "")));
                if (firstCellsNorm.Contains("TONG CONG") || firstCellsNorm.Contains("TOTAL") || firstCellsNorm.Contains("SO DU CUOI KY"))
                    continue;

                if (rowDate.HasValue || (debitVal ?? 0) > 0 || (creditVal ?? 0) > 0)
                {
                    txCount++;
                    if (debitVal.HasValue && debitVal.Value > 0) totalDebit += debitVal.Value;
                    if (creditVal.HasValue && creditVal.Value > 0) totalCredit += creditVal.Value;
                    if (rowDate.HasValue)
                    {
                        if (!minTxDate.HasValue || rowDate.Value < minTxDate.Value) minTxDate = rowDate.Value;
                        if (!maxTxDate.HasValue || rowDate.Value > maxTxDate.Value) maxTxDate = rowDate.Value;
                    }
                }
            }

            periodFrom ??= minTxDate;
            periodTo ??= maxTxDate;
        }
    }

    private static string? DetectBankFromText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var norm = NormalizeAsciiUpper(text);
        foreach (var rule in Rules)
        {
            if (rule.Code == "KHAC") continue;
            if (rule.ContentTokens.Any(tok => norm.Contains(tok, StringComparison.Ordinal)))
                return rule.Code;
        }
        return null;
    }

    private static string? DetectBankFromFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;
        var norm = " " + NormalizeAsciiUpper(Path.GetFileNameWithoutExtension(fileName)) + " ";
        foreach (var rule in Rules)
        {
            if (rule.Code == "KHAC") continue;
            if (rule.FileNameTokens.Any(tok => norm.Contains(tok, StringComparison.Ordinal)))
                return rule.Code;
        }
        return null;
    }

    private static string? ExtractAccountFromText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = AccountNumberRegex().Match(text);
        return m.Success ? SanitizeAccountNumber(m.Groups[1].Value) : null;
    }

    private static string? ExtractAccountFromFileName(string fileName, string? companyTaxCode)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName ?? "");
        var normMst = Regex.Replace(companyTaxCode ?? "", "[^0-9]", "");
        foreach (Match m in LongDigitsRegex().Matches(stem))
        {
            var candidate = m.Value;
            if (candidate.Length == 8 && candidate.StartsWith("20", StringComparison.Ordinal)) continue;
            if (!string.IsNullOrEmpty(normMst) && candidate == normMst) continue;
            return candidate;
        }
        return null;
    }

    private static string? ExtractTaxCodeFromText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = TaxCodeRegex().Match(text);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    private static string? ExtractBranchFromText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = BranchRegex().Match(text);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    private static string? ExtractCurrencyFromText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = CurrencyRegex().Match(text);
        return m.Success ? m.Groups[1].Value.Trim().ToUpperInvariant() : null;
    }

    private static decimal? ExtractOpeningBalanceFromText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = OpeningBalanceRegex().Match(text);
        if (!m.Success) return null;
        var cleaned = m.Groups[1].Value.Replace(",", "").Trim();
        return decimal.TryParse(cleaned, NumberStyles.Any, CultureInfo.InvariantCulture, out var val) ? val : null;
    }

    private static void ExtractPeriodFromText(string text, ref DateTime? from, ref DateTime? to)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var m = PeriodRangeRegex().Match(text);
        if (m.Success)
        {
            if (TryParseDateString(m.Groups[1].Value, out var d1)) from = d1;
            if (TryParseDateString(m.Groups[2].Value, out var d2)) to = d2;
        }
    }

    public static bool TryExtractPeriodFromFileName(string fileName, out int? year, out int? month)
    {
        year = null;
        month = null;
        if (string.IsNullOrWhiteSpace(fileName)) return false;

        var m1 = FileMonthYearRegex().Match(fileName);
        if (m1.Success &&
            int.TryParse(m1.Groups["month"].Value, out var mo1) && mo1 is >= 1 and <= 12 &&
            int.TryParse(m1.Groups["year"].Value, out var yr1) && yr1 is >= 2000 and <= 2100)
        {
            month = mo1;
            year = yr1;
            return true;
        }

        var m2 = FileYearMonthRegex().Match(fileName);
        if (m2.Success &&
            int.TryParse(m2.Groups["year"].Value, out var yr2) && yr2 is >= 2000 and <= 2100 &&
            int.TryParse(m2.Groups["month"].Value, out var mo2) && mo2 is >= 1 and <= 12)
        {
            month = mo2;
            year = yr2;
            return true;
        }

        return false;
    }

    private static decimal? TryReadDecimal(IXLCell cell)
    {
        if (cell.IsEmpty()) return null;
        if (cell.DataType == XLDataType.Number) return (decimal)cell.GetDouble();
        var raw = cell.GetFormattedString().Trim().Replace(",", "").Replace(" ", "");
        if (string.IsNullOrEmpty(raw)) return null;
        return decimal.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var val) ? val : null;
    }

    private static DateTime? TryReadDate(IXLCell cell)
    {
        if (cell.IsEmpty()) return null;
        if (cell.DataType == XLDataType.DateTime) return cell.GetDateTime();
        var raw = cell.GetFormattedString().Trim();
        return TryParseDateString(raw, out var dt) ? dt : null;
    }

    private static bool TryParseDateString(string raw, out DateTime result)
    {
        string[] formats =
        [
            "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy", "d-M-yyyy",
            "dd/MM/yyyy HH:mm:ss", "d/M/yyyy HH:mm:ss", "dd/MM/yyyy HH:mm",
            "yyyy-MM-dd", "yyyy/MM/dd"
        ];
        return DateTime.TryParseExact(raw.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out result);
    }

    private static string NormalizeAsciiUpper(string input)
    {
        if (string.IsNullOrEmpty(input)) return "";
        var decomposed = input.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(ch switch { 'đ' or 'Đ' => 'D', _ => char.ToUpperInvariant(ch) });
        }
        return sb.ToString();
    }

    [GeneratedRegex(@"(?:Tài\s*khoản(?:\s*/\s*Account\s*No)?|Số\s*tài\s*khoản|Account\s*(?:No|Number)\.?|STK)\s*[:\-]\s*([0-9A-Za-z]{4,24})", RegexOptions.IgnoreCase)]
    private static partial Regex AccountNumberRegex();

    [GeneratedRegex(@"(?:Mã\s*số\s*thuế(?:\s*/\s*Tax\s*code)?|Tax\s*(?:code|ID)|MST)\s*[:\-]\s*([0-9\-]{10,14})", RegexOptions.IgnoreCase)]
    private static partial Regex TaxCodeRegex();

    [GeneratedRegex(@"(?:Chi\s*nhánh(?:\s*/\s*Branch)?|Branch)\s*[:\-]\s*([^\r\n]+)", RegexOptions.IgnoreCase)]
    private static partial Regex BranchRegex();

    [GeneratedRegex(@"(?:Loại\s*tiền(?:\s*/\s*Currency)?|Currency)\s*[:\-]\s*([A-Z]{3})", RegexOptions.IgnoreCase)]
    private static partial Regex CurrencyRegex();

    [GeneratedRegex(@"(?:Số\s*dư\s*đầu\s*kỳ(?:\s*/\s*Opening\s*Balance)?|Opening\s*Balance)\s*[:\-]\s*([0-9,\.]+)", RegexOptions.IgnoreCase)]
    private static partial Regex OpeningBalanceRegex();

    [GeneratedRegex(@"(?:Từ\s*ngày(?:\s*/\s*From)?|From)\s*[:\-]?\s*(\d{1,2}[/-]\d{1,2}[/-]\d{4})(?:[^\r\n]{0,40})?(?:Đến\s*ngày(?:\s*/\s*To)?|To)\s*[:\-]?\s*(\d{1,2}[/-]\d{1,2}[/-]\d{4})", RegexOptions.IgnoreCase)]
    private static partial Regex PeriodRangeRegex();

    [GeneratedRegex(@"(?:^|[\s_\-\.])(?:T|Thang\s*)?(?<month>0?[1-9]|1[0-2])[\.\-_/\s](?<year>20\d{2})(?:\b|[^0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex FileMonthYearRegex();

    [GeneratedRegex(@"(?:^|[\s_\-\.])(?<year>20\d{2})[\.\-_/]?(?<month>0[1-9]|1[0-2])(?:\b|[^0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex FileYearMonthRegex();

    [GeneratedRegex(@"(?<![0-9])[0-9]{6,20}(?![0-9])")]
    private static partial Regex LongDigitsRegex();

    [GeneratedRegex(@"^(?<month>\d{2})_(?<mst>[0-9A-Za-z-]+)_SaoKe_(?<bank>[A-Z0-9]+)(?:_(?<acc>[0-9A-Za-z]+))?_(?<year>\d{4})\d{2}\.[^.]+$", RegexOptions.IgnoreCase)]
    private static partial Regex StandardFileNameRegex();
}
