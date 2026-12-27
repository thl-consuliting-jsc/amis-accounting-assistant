using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using AmisAssistant.Server.Modules.AccountingFlow.Contracts;
using AmisAssistant.Server.Modules.Bank.Domain;
using AmisAssistant.Server.Modules.Identity.Domain;
using ClosedXML.Excel;

namespace AmisAssistant.Server.Modules.AccountingFlow.Application;

/// <summary>
/// Đoán loại tài liệu và tháng cho ô thả file chung. Không chắc thì trả UNKNOWN để người dùng chọn,
/// không đoán bừa vì file xếp sai chỗ sẽ kéo theo hạch toán sai.
/// </summary>
public static partial class DocumentIntakeClassifier
{
    public const string Bank = "BANK";
    public const string Payroll = "STEP3";
    public const string Contract = "STEP4";
    public const string Unknown = "UNKNOWN";

    public static DocumentIntakeDto Inspect(string taxCode, string fileName, byte[] bytes, int defaultYear, int defaultMonth)
    {
        var safeName = Path.GetFileName(fileName);
        var ext = Path.GetExtension(safeName).ToLowerInvariant();
        var stem = Path.GetFileNameWithoutExtension(safeName);
        var name = Normalize(stem);

        if (ext is ".xml" or ".zip" or ".rar" || name.Contains("HOA DON"))
        {
            return Result(Unknown, note: ext is ".zip" or ".rar"
                ? "File nén chưa đọc được ở đây. Hãy giải nén rồi thả lại."
                : "Có vẻ là hóa đơn. Web tự lấy hóa đơn từ cổng thuế nên không cần gửi.");
        }

        var title = ReadTitle(ext, bytes);
        var kind = SingleKind(name) ?? SingleKind(title);
        var isSheet = ext is ".xlsx" or ".xlsm" or ".csv" or ".txt";
        Bank.Contracts.BankStatementInspectResult? bank = null;

        if (kind is null or Bank)
        {
            using var ms = new MemoryStream(bytes, writable: false);
            bank = BankStatementClassifier.Inspect(taxCode, safeName, ms, bytes.Length);
            // Không có chữ "sao kê" vẫn nhận nếu đọc được ngân hàng, số tài khoản và kỳ ngay trong nội dung.
            if (kind == null && bank.Confidence == "HIGH" && bank.TransactionCount > 0) kind = Bank;
        }

        if (kind == null) return Result(Unknown, note: "Web chưa nhận ra loại tài liệu này.");

        if (kind == Bank)
        {
            var notes = new List<string>();
            if (!isSheet) notes.Add("Web chưa đọc được giao dịch từ loại file này. Hãy tải bản Excel từ ngân hàng.");
            else if (bank!.TransactionCount == 0) notes.Add("Không thấy giao dịch nào trong file.");
            if (bank!.TaxCodeMismatch) notes.Add($"Mã số thuế trong file ({bank.DetectedTaxCode}) khác công ty đang chọn.");
            if (bank.BankCode == "KHAC") notes.Add("Chưa rõ ngân hàng nào.");
            var fromContent = bank.PeriodFrom != null || bank.PeriodTo != null;
            var (by, bm, bf) = fromContent ? (bank.Year, bank.Month, true) : FindPeriod(safeName, name, title, defaultYear, defaultMonth);
            return new DocumentIntakeDto(safeName, Bank, "", bank.BankCode, bank.AccountNumber ?? "", "", by, bm, bf, string.Join(" ", notes));
        }

        var step = AccountingDocumentNaming.Inspect(kind, taxCode, safeName, bytes.Length);
        var docType = step.DocType;
        if (kind == Contract && docType == "KHAC")
        {
            // Tên file không nói rõ thì xem tiêu đề bên trong.
            docType = AccountingDocumentNaming.Inspect(kind, taxCode, $"{title}.pdf", bytes.Length).DocType;
            if (docType == "KHAC" && ContractWordRegex().IsMatch(name)) docType = "HDKT";
        }
        var (y, m, found) = FindPeriod(safeName, name, title, defaultYear, defaultMonth);
        // Kho Drive ghi đè file cùng loại, cùng tháng, cùng đối tác. Dùng tên file để hai hợp đồng khác nhau không đè nhau.
        var partner = kind == Contract ? AccountingDocumentNaming.SanitizePartner(stem) : "";
        return new DocumentIntakeDto(safeName, kind, docType, "", "", partner, y, m, found, "");

        DocumentIntakeDto Result(string k, string note) =>
            new(safeName, k, "", "", "", "", defaultYear, defaultMonth, false, note);
    }

    private static string? SingleKind(string text)
    {
        if (text.Length == 0) return null;
        var hits = new List<string>(3);
        if (BankWordRegex().IsMatch(text)) hits.Add(Bank);
        if (PayrollWordRegex().IsMatch(text)) hits.Add(Payroll);
        if (ContractWordRegex().IsMatch(text)) hits.Add(Contract);
        return hits.Count == 1 ? hits[0] : null;
    }

    private static (int Year, int Month, bool Found) FindPeriod(string fileName, string name, string title, int year, int month)
    {
        if (AccountingDocumentNaming.TryExtractPeriod(fileName, out var y, out var m)) return (y, m, true);
        foreach (var text in new[] { name, title })
        {
            var full = MonthYearRegex().Match(text);
            if (full.Success) return (int.Parse(full.Groups["y"].Value), int.Parse(full.Groups["m"].Value), true);
            var only = MonthOnlyRegex().Match(text);
            if (only.Success) return (year, int.Parse(only.Groups["m"].Value), true);
        }
        return (year, month, false);
    }

    // Chỉ đọc phần đầu file: nội dung giao dịch hay ghi "thanh toan luong", dễ làm nhầm sao kê thành bảng lương.
    private static string ReadTitle(string ext, byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            if (ext is ".xlsx" or ".xlsm")
            {
                using var wb = new XLWorkbook(ms);
                var cells = wb.Worksheets.First().RowsUsed().TakeWhile(r => r.RowNumber() <= 8)
                    .SelectMany(r => r.CellsUsed().Take(12)).Select(c => c.GetFormattedString());
                return Normalize(string.Join(' ', cells));
            }
            if (ext == ".docx")
            {
                using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
                using var reader = new StreamReader(zip.GetEntry("word/document.xml")!.Open());
                var buffer = new char[200_000];
                var length = reader.ReadBlock(buffer, 0, buffer.Length);
                var text = Normalize(Regex.Replace(new string(buffer, 0, length), "<[^>]*>", " "));
                return text[..Math.Min(400, text.Length)];
            }
        }
        catch (Exception)
        {
            // File hỏng hoặc đặt mật khẩu: vẫn thử nhận qua tên file.
        }
        return "";
    }

    private static string Normalize(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            var c = ch is 'đ' or 'Đ' ? 'D' : char.ToUpperInvariant(ch);
            sb.Append(char.IsLetterOrDigit(c) ? c : ' ');
        }
        return Regex.Replace(sb.ToString(), " +", " ").Trim();
    }

    [GeneratedRegex(@"\b(SAO KE|SAOKE|SO PHU|SOPHU|STATEMENT)\b")]
    private static partial Regex BankWordRegex();

    [GeneratedRegex(@"(?<!\b(SO|KHOI|CHAT|TRONG|DUNG|SAN|NANG|DINH|LUU) )\bLUONG\b|BANGLUONG|\b(PAYROLL|BHXH|BHYT|BHTN|CHAM CONG|CHAMCONG|TNCN|C12)\b")]
    private static partial Regex PayrollWordRegex();

    [GeneratedRegex(@"\b(HOP DONG|HD|HDKT|HDNT|HDVV|PLHD|PHU LUC|NGHIEM THU|BBNT|BAN GIAO|QUYET TOAN|THANH LY|BAO GIA|DNTT|DE NGHI THANH TOAN)\b")]
    private static partial Regex ContractWordRegex();

    [GeneratedRegex(@"(?<!\d)(?<m>0?[1-9]|1[0-2]) ?(NAM )?(?<y>20\d{2})(?!\d)")]
    private static partial Regex MonthYearRegex();

    [GeneratedRegex(@"\b(T|THANG) ?(?<m>0?[1-9]|1[0-2])\b")]
    private static partial Regex MonthOnlyRegex();
}
