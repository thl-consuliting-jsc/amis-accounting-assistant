using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AmisAssistant.Server.Modules.CFlow.Contracts;

namespace AmisAssistant.Server.Modules.CFlow.Domain;

public static partial class ContractValidator
{
    public static IReadOnlyList<string> ValidateDraft(
        ExtractedContractDraft draft,
        string companyTaxCode,
        IReadOnlyList<ProjectRowDto> projects)
    {
        var warnings = new List<string>(draft.Warnings);

        if (string.IsNullOrWhiteSpace(draft.ContractNo))
            warnings.Add("Chưa nhận diện được Số hợp đồng — vui lòng kiểm tra và bổ sung.");

        if (string.IsNullOrWhiteSpace(draft.PartnerTaxCode) && string.IsNullOrWhiteSpace(draft.PartnerName))
            warnings.Add("Chưa nhận diện được thông tin Đối tác (MST / Tên đơn vị).");
        else if (!string.IsNullOrWhiteSpace(draft.PartnerTaxCode) &&
                 !TaxCodeRegex().IsMatch(draft.PartnerTaxCode.Trim()))
            warnings.Add($"MST đối tác \"{draft.PartnerTaxCode}\" không đúng chuẩn 10 hoặc 13 chữ số.");

        if (!string.IsNullOrWhiteSpace(draft.PartnerTaxCode) &&
            !string.IsNullOrWhiteSpace(companyTaxCode) &&
            string.Equals(
                Regex.Replace(draft.PartnerTaxCode, "[^0-9]", ""),
                Regex.Replace(companyTaxCode, "[^0-9]", ""),
                StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add("MST đối tác trùng với MST công ty hiện tại — hãy kiểm tra lại Bên A / Bên B.");
        }

        if (draft.TotalAmount <= 0 && draft.PreTaxAmount <= 0)
        {
            warnings.Add("Chưa đọc được giá trị hợp đồng / tổng tiền thanh toán.");
        }
        else if (draft.PreTaxAmount > 0 && draft.TotalAmount > 0)
        {
            var expected = draft.PreTaxAmount + draft.VatAmount;
            var diff = Math.Abs(expected - draft.TotalAmount);
            if (diff > 0m)
            {
                warnings.Add(
                    $"Lệch cộng tiền: Trước thuế ({draft.PreTaxAmount:N0}) + VAT ({draft.VatAmount:N0}) = {expected:N0}, khác Tổng thanh toán ({draft.TotalAmount:N0}, lệch {diff:N0} đ).");
            }
        }

        if (string.IsNullOrWhiteSpace(draft.SuggestedProjectCode))
        {
            warnings.Add("Chưa tự map được Mã vụ việc (công trình) từ danh mục A3 — hãy chọn hoặc tạo mới.");
        }
        else if (projects.Count > 0 &&
                 !projects.Any(p => string.Equals(p.ProjectCode, draft.SuggestedProjectCode, StringComparison.OrdinalIgnoreCase)))
        {
            warnings.Add($"Mã vụ việc gợi ý \"{draft.SuggestedProjectCode}\" chưa có trong danh mục A3 (cần xác nhận tạo mới).");
        }

        return warnings.Distinct(StringComparer.Ordinal).ToList();
    }

    public static string NormalizeContractNo(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        return Regex.Replace(raw.Trim().ToUpperInvariant(), @"[\s]+", "");
    }

    public static string SuggestProjectCode(
        string? siteAddress,
        string? partnerName,
        string? contractNo,
        IReadOnlyList<ProjectRowDto> projects,
        IReadOnlyList<ProjectAliasRowDto> aliases)
    {
        static string Address(string? raw) => Regex.Replace(NormalizeAscii(raw), @"\b(?:THANH PHO|TP) +", "");
        var site = Address(siteAddress);
        if (site.Length < 6) return "";
        bool MatchAddress(string raw)
        {
            var candidate = Address(raw);
            if (candidate == site) return true;
            if (candidate.Length < 7) return false;
            var left = " " + candidate + " ";
            var right = " " + site + " ";
            return candidate.Any(char.IsDigit) && (right.Contains(left) || left.Contains(right));
        }
        var matches = projects.Where(p => MatchAddress(p.SiteAddress) ||
            MatchAddress(p.ProjectName) || aliases.Any(a => a.ProjectCode == p.ProjectCode &&
                a.CompanyTaxCode == p.CompanyTaxCode && MatchAddress(a.AliasText)))
            .Select(p => p.ProjectCode).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToList();
        return matches.Count == 1 ? matches[0] : "";
    }

    public static void CheckApproval(ApproveContractRequest r, string company, IReadOnlyList<ProjectRowDto> projects)
    {
        if (r.DocType is "PLHD" or "BBNT" or "DNTT" or "QT") return;
        if (r.DocType != "HDKT") throw new ArgumentException("Loại hồ sơ không hợp lệ.");
        if (string.IsNullOrWhiteSpace(r.ContractNo) ||
            !DateOnly.TryParseExact(r.ContractDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new ArgumentException("Thiếu số hợp đồng hoặc ngày hợp đồng không hợp lệ.");
        if (r.Direction is not ("PURCHASE" or "SALE") || string.IsNullOrWhiteSpace(r.PartnerName) ||
            !TaxCodeRegex().IsMatch((r.PartnerTaxCode ?? "").Trim()) ||
            r.PartnerTaxCode!.Trim().Replace("-", "") == company.Replace("-", ""))
            throw new ArgumentException("Kiểm tra chiều giao dịch, tên và MST đối tác. MST phải khác công ty đang mở.");
        if (string.IsNullOrWhiteSpace(r.SiteAddress) || string.IsNullOrWhiteSpace(r.ProjectCode) ||
            (!projects.Any(p => p.ProjectCode.Equals(r.ProjectCode.Trim(), StringComparison.OrdinalIgnoreCase))
                && string.IsNullOrWhiteSpace(r.NewProjectName)))
            throw new ArgumentException("Chọn mã A3 hoặc nhập tên để xác nhận tạo mới và điền địa chỉ thi công.");
        if (r.PreTaxAmount <= 0 || r.VatAmount < 0 || r.TotalAmount != r.PreTaxAmount + r.VatAmount ||
            r.VatRate is < 0 or > 100 || Math.Round(r.PreTaxAmount * r.VatRate / 100m, MidpointRounding.AwayFromZero) != r.VatAmount)
            throw new ArgumentException("Kiểm tra tiền trước thuế, thuế suất, tiền thuế và tổng thanh toán.");
        if (string.IsNullOrWhiteSpace(r.PaymentTerms) || r.WarrantyMonths < 0)
            throw new ArgumentException("Kiểm tra điều khoản thanh toán và thời hạn bảo hành.");
    }

    public static IReadOnlyList<string> DiffCorrectedFields(
        ExtractedContractDraft? teacher,
        ApproveContractRequest approved)
    {
        if (teacher == null) return [];
        var diffs = new List<string>();
        if (!Eq(teacher.DocType, approved.DocType)) diffs.Add("docType");
        if (!Eq(teacher.Direction, approved.Direction)) diffs.Add("direction");
        if (!Eq(NormalizeContractNo(teacher.ContractNo), NormalizeContractNo(approved.ContractNo))) diffs.Add("contractNo");
        if (!Eq(teacher.ContractDate, approved.ContractDate)) diffs.Add("contractDate");
        if (!Eq(teacher.PartnerTaxCode, approved.PartnerTaxCode)) diffs.Add("partnerTaxCode");
        if (!Eq(teacher.PartnerName, approved.PartnerName)) diffs.Add("partnerName");
        if (!Eq(teacher.SuggestedProjectCode, approved.ProjectCode)) diffs.Add("projectCode");
        if (Math.Abs(teacher.PreTaxAmount - approved.PreTaxAmount) > 1m) diffs.Add("preTaxAmount");
        if (Math.Abs(teacher.VatAmount - approved.VatAmount) > 1m) diffs.Add("vatAmount");
        if (Math.Abs(teacher.TotalAmount - approved.TotalAmount) > 1m) diffs.Add("totalAmount");
        if (!Eq(teacher.SiteAddress, approved.SiteAddress)) diffs.Add("siteAddress");
        return diffs;
    }

    public static string DefaultBucket(string direction, string? requestedBucket)
    {
        var clean = (requestedBucket ?? "").Trim().ToUpperInvariant();
        if (clean is "REV_511" or "MAT_621" or "LABOR_622" or "CPC_627" or "SUB_331")
            return clean;
        return string.Equals(direction, "SALE", StringComparison.OrdinalIgnoreCase)
            ? "REV_511"
            : "MAT_621";
    }

    public static string NormalizeAscii(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return "";
        var decomposed = input.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(ch switch
            {
                'đ' or 'Đ' => 'D',
                _ => char.ToUpperInvariant(ch)
            });
        }
        return Regex.Replace(sb.ToString(), @"[^A-Z0-9]+", " ").Trim();
    }

    private static IEnumerable<string> Tokenize(string? input) =>
        NormalizeAscii(input).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static bool Eq(string? a, string? b) =>
        string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^\d{10}(-\d{3})?$")]
    private static partial Regex TaxCodeRegex();
}
