using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AmisAssistant.Server.Modules.CFlow.Contracts;
using AmisAssistant.Server.Modules.CFlow.Domain;
using AmisAssistant.Server.Modules.Identity.Domain;

namespace AmisAssistant.Server.Modules.CFlow.Application;

public interface IDocumentExtractor
{
    string EngineName { get; }
    bool IsConfigured { get; }
    Task<ExtractedContractDraft?> TryExtractAsync(
        string companyTaxCode,
        string fileName,
        string contentType,
        byte[] fileBytes,
        string localOcrText,
        IReadOnlyList<ProjectRowDto> projects,
        IReadOnlyList<ProjectAliasRowDto> aliases,
        CancellationToken ct = default);
}

/// <summary>
/// Tầng 1 (0đ): Đọc text nhúng / tên tệp + quy tắc đã học theo MST &amp; Alias công trình.
/// Nếu đọc đủ thông tin và khớp toán học -> chốt ngay không tốn API.
/// </summary>
public sealed partial class LocalRuleContractExtractor : IDocumentExtractor
{
    public string EngineName => "LOCAL_RULE";
    public bool IsConfigured => true;

    public Task<ExtractedContractDraft?> TryExtractAsync(
        string companyTaxCode,
        string fileName,
        string contentType,
        byte[] fileBytes,
        string localOcrText,
        IReadOnlyList<ProjectRowDto> projects,
        IReadOnlyList<ProjectAliasRowDto> aliases,
        CancellationToken ct = default)
    {
        var meta = AccountingDocumentNaming.Inspect("STEP4", companyTaxCode, fileName, fileBytes.Length);
        var text = Regex.Replace(localOcrText ?? "", @"(?i)\bthuê(?=\s*(?:GTGT|:|\d))", "thuế")
            .Replace("Tông giá trị", "Tổng giá trị").Replace("TỎNG HỢP", "TỔNG HỢP");
        string Field(string source, string pattern) =>
            Regex.Match(source, pattern, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(500)).Groups[1].Value.Trim();
        var contractNo = MatchGroup(ContractNoRegex(), text);
        var date = Regex.Match(text, @"(?i)hôm nay[, ]+ngày\s+(\d{1,2})\s+tháng\s+(\d{1,2})\s+năm\s+(\d{4})");
        var iso = date.Success ? $"{date.Groups[3]}-{date.Groups[2].Value.PadLeft(2,'0')}-{date.Groups[1].Value.PadLeft(2,'0')}"
            : Field(fileName, @"^(\d{4}-\d{2}-\d{2})");
        var parties = Regex.Matches(text, @"(?im)^\s*(BÊN MUA|BÊN BÁN|NHÀ THẦU)[^:\r\n]*:\s*");
        string Section(string label)
        {
            for (int i = 0; i < parties.Count; i++)
            {
                var m = parties[i];
                if (!m.Groups[1].Value.Equals(label, StringComparison.OrdinalIgnoreCase)) continue;
                var start = m.Index + m.Length;
                var end = i+1 < parties.Count ? parties[i+1].Index : text.Length;
                return text.Substring(start, Math.Min(1200, end-start));
            }
            return "";
        }
        var buyer = Section("BÊN MUA");
        var seller = Section("BÊN BÁN");
        if (seller.Length == 0) seller = Section("NHÀ THẦU");
        bool sale = MatchGroup(MstInTextRegex(), seller) == companyTaxCode;
        var direction = sale ? "SALE" : "PURCHASE";
        var partner = sale ? buyer : seller;
        var partnerMst = ExtractOtherTaxCode(partner.Length > 0 ? partner : text, companyTaxCode);
        var partnerName = Field(partner, @"^([^\r\n]+(?:\r?\n(?!Đại diện|Địa chỉ|Mã số|MST|Số tài|Tài khoản)[^\r\n]{2,90})?)");
        partnerName = Regex.Replace(partnerName, @"\s+", " ").Trim(' ', '|');
        if (partnerName.Length == 0) partnerName = meta.Partner ?? "";
        var bankAccount = Field(partner, @"(?:Số tài khoản|Tài khoản số)\s*:\s*([\d ]+)");
        var bankName = Field(partner, @"(?:Số tài khoản|Tài khoản số)[^\n]*?tại\s+([^\r\n]+)");
        var siteAddress = MatchGroup(SiteAddressRegex(), text);
        var delivery = Field(text, @"Địa điểm giao hàng\s*:\s*([^\r\n]+)");
        var street = delivery.Split('.')[0].Trim();
        var pos = siteAddress.IndexOf(street, StringComparison.OrdinalIgnoreCase);
        if (street.Length >= 5 && pos >= 0 && delivery.Contains('.'))
            siteAddress = siteAddress[..pos] + delivery;
        decimal preTax = ParseMoney(MatchGroup(PreTaxRegex(), text));
        decimal vat = ParseMoney(MatchGroup(VatRegex(), text));
        decimal total = ParseMoney(MatchGroup(TotalRegex(), text));
        var rate = Field(text, @"Thuế\s*GTGT\s*(\d{1,2})\s*%");
        decimal vatRate = decimal.TryParse(rate, out var printed) ? printed :
            preTax > 0 ? Math.Round(vat * 100m / preTax, 2) : 0;
        var warranty = Regex.Match(text, @"(?i)thời hạn bảo hành\s*:\s*(\d+)\s*(năm|tháng)");
        int? months = warranty.Success && int.TryParse(warranty.Groups[1].Value, out var count) && count < 1000
            ? count * (warranty.Groups[2].Value.Equals("năm", StringComparison.OrdinalIgnoreCase) ? 12 : 1) : null;
        var terms = Field(text, @"(?:Phương thức|Điều khoản) thanh toán\s*:\s*([\s\S]{1,600}?)(?=\r?\nĐiều\s+\d|$)");
        terms = Regex.Replace(terms, @"\s+", " ").Replace("chuyên khoản", "chuyển khoản");
        if (Regex.IsMatch(terms, @"(?i)ngay sau khi (?:2|hai) bên ký biên bản nghiệm.{0,12}thu") &&
            terms.Contains("chuyển khoản") && terms.Contains("giá trị hợp đồng") && !terms.Contains('%'))
            terms = "Chuyển khoản toàn bộ giá trị hợp đồng ngay sau khi hai bên ký biên bản nghiệm thu bàn giao.";
        var suggestedProject = ContractValidator.SuggestProjectCode(siteAddress, partnerName, contractNo, projects, aliases);

        bool hasMath = preTax > 0 && total > 0 && Math.Abs((preTax + vat) - total) == 0m && Math.Round(preTax * vatRate / 100m, MidpointRounding.AwayFromZero) == vat;
        bool hasCore = !string.IsNullOrWhiteSpace(contractNo) && !string.IsNullOrWhiteSpace(partnerMst) && hasMath;
        string confidence = hasCore ? "HIGH" : (total > 0 || !string.IsNullOrWhiteSpace(contractNo) ? "MEDIUM" : "LOW");

        var draft = new ExtractedContractDraft(
            DocType: meta.DocType,
            Direction: direction,
            ContractNo: contractNo,
            ContractType: "Thi công",
            ContractDate: iso,
            PartnerTaxCode: partnerMst,
            PartnerName: partnerName,
            PartnerBankAccount: bankAccount.Replace(" ", ""),
            PartnerBankName: bankName,
            SiteAddress: siteAddress,
            SuggestedProjectCode: suggestedProject,
            PreTaxAmount: preTax,
            VatRate: vatRate,
            VatAmount: vat,
            TotalAmount: total,
            PaymentTerms: terms,
            WarrantyMonths: months,
            StageName: meta.DocType == "BBNT" ? "Nghiệm thu bàn giao" : meta.DocType == "DNTT" ? "Đề nghị thanh toán" : "Hợp đồng gốc",
            DueDate: null,
            EngineUsed: EngineName,
            Confidence: confidence,
            LocalOcrText: text,
            RawAiJson: "{}",
            Warnings: hasCore ? [] : ["Tệp PDF scan/ảnh hoặc thiếu trường — cần AI Vision hoặc kiểm tra thủ công."]);

        return Task.FromResult<ExtractedContractDraft?>(draft);
    }

    private static string MatchGroup(Regex rx, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var m = rx.Match(text);
        return m.Success && m.Groups.Count > 1 ? m.Groups[1].Value.Trim() : "";
    }

    private static string ExtractOtherTaxCode(string text, string companyTaxCode)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var myNorm = Regex.Replace(companyTaxCode ?? "", "[^0-9]", "");
        foreach (Match m in MstInTextRegex().Matches(text))
        {
            var candidate = m.Groups[1].Value.Trim();
            var candNorm = Regex.Replace(candidate, "[^0-9]", "");
            if (candNorm.Length is 10 or 13 && !string.Equals(candNorm, myNorm, StringComparison.Ordinal))
                return candidate;
        }
        return "";
    }

    private static decimal ParseMoney(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return 0m;
        var clean = Regex.Replace(raw, "[^0-9]", "");
        return decimal.TryParse(clean, out var val) ? val : 0m;
    }

    [GeneratedRegex(@"(?:Hợp\s*đồng\s*(?:kinh\s*tế\s*)?số|Số)\s*[:\.]?\s*([0-9\p{L}/\-\._]{4,50})", RegexOptions.IgnoreCase)]
    private static partial Regex ContractNoRegex();

    [GeneratedRegex(@"(?:Mã\s*số\s*thuế|MST|M\.S\.D\.N)\s*[:\.]?\s*(\d{10}(?:-\d{3})?)", RegexOptions.IgnoreCase)]
    private static partial Regex MstInTextRegex();

    [GeneratedRegex(@"(?:BÊN\s*BÁN|NHÀ\s*THẦU|ĐƠN\s*VỊ\s*NHẬN\s*TIỀN)[^\r\n:]*:\s*([^\r\n]{4,120})", RegexOptions.IgnoreCase)]
    private static partial Regex PartnerNameRegex();

    [GeneratedRegex(@"(?:Địa\s*chỉ\s*thi\s*công|Địa\s*điểm\s*giao\s*hàng|Tại\s*công\s*trình)\s*[:\.]?\s*([^\r\n]{4,160})", RegexOptions.IgnoreCase)]
    private static partial Regex SiteAddressRegex();

    [GeneratedRegex(@"(?:Giá\s*trị\s*trước\s*thuế|Thành\s*tiền\s*trước\s*thuế)\s*[:\.]?\s*([0-9\.,]{5,20})", RegexOptions.IgnoreCase)]
    private static partial Regex PreTaxRegex();

    [GeneratedRegex(@"(?:Thuế\s*GTGT(?:\s*\d+%)?)\s*[:\.]?\s*([0-9\.,]{4,20})", RegexOptions.IgnoreCase)]
    private static partial Regex VatRegex();

    [GeneratedRegex(@"(?:Tổng\s*(?:giá\s*trị\s*)?thanh\s*toán|Số\s*tiền[^:\r\n]{0,40}là)\s*[:\.]?\s*([0-9\.,]{5,20})", RegexOptions.IgnoreCase)]
    private static partial Regex TotalRegex();
}

/// <summary>
/// Tầng 2 (0đ - Tự host): Gọi Local Model tự train (Ollama / vLLM chuẩn OpenAI Chat Completions)
/// khi cấu hình CFlow:LocalModelEndpoint (VD: http://localhost:11434/v1/chat/completions).
/// </summary>
public sealed class LocalModelContractExtractor(
    IHttpClientFactory httpFactory,
    IConfiguration config) : IDocumentExtractor
{
    public string EngineName => "LOCAL_MODEL";
    private string Endpoint => (config["CFlow:LocalModelEndpoint"] ?? Environment.GetEnvironmentVariable("CFLOW_LOCAL_MODEL_ENDPOINT") ?? "").Trim();
    private string ModelName => (config["CFlow:LocalModelName"] ?? "qwen2.5:7b-instruct").Trim();
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Endpoint);

    public async Task<ExtractedContractDraft?> TryExtractAsync(
        string companyTaxCode,
        string fileName,
        string contentType,
        byte[] fileBytes,
        string localOcrText,
        IReadOnlyList<ProjectRowDto> projects,
        IReadOnlyList<ProjectAliasRowDto> aliases,
        CancellationToken ct = default)
    {
        if (!IsConfigured || string.IsNullOrWhiteSpace(localOcrText)) return null;
        try
        {
            var client = httpFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(45);
            var prompt = BuildExtractionPrompt(companyTaxCode, fileName, projects) + "\n\nVĂN BẢN OCR:\n" + localOcrText;
            var payload = JsonSerializer.Serialize(new
            {
                model = ModelName,
                temperature = 0.0,
                response_format = new { type = "json_object" },
                messages = new[]
                {
                    new { role = "system", content = "Bạn là chuyên gia kế toán xây dựng Việt Nam. Chỉ trả về JSON hợp lệ đúng schema." },
                    new { role = "user", content = prompt }
                }
            });
            using var res = await client.PostAsync(Endpoint, new StringContent(payload, Encoding.UTF8, "application/json"), ct);
            if (!res.IsSuccessStatusCode) return null;
            var raw = await res.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(raw);
            var jsonText = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
            if (string.IsNullOrWhiteSpace(jsonText)) return null;
            return GeminiVisionContractExtractor.ParseStructuredJson(
                jsonText, EngineName, companyTaxCode, fileName, localOcrText, projects, aliases);
        }
        catch
        {
            return null;
        }
    }

    internal static string BuildExtractionPrompt(
        string companyTaxCode,
        string fileName,
        IReadOnlyList<ProjectRowDto> projects)
    {
        var projectHints = projects.Count > 0
            ? string.Join("; ", projects.Take(40).Select(p => $"{p.ProjectCode} ({p.ProjectName} - {p.SiteAddress})"))
            : "(chưa có danh mục A3)";

        return $$"""
        Hãy đọc kỹ hồ sơ kế toán (tệp: {{fileName}}) của doanh nghiệp có MST {{companyTaxCode}}.
        Danh mục Mã vụ việc/Công trình hiện có (A3): {{projectHints}}.

        Trả về DUY NHẤT 1 đối tượng JSON (không markdown) với các khóa chính xác:
        {
          "docType": "HDKT | PLHD | BBNT | DNTT | QT",
          "direction": "PURCHASE (nếu MST {{companyTaxCode}} là Bên mua/Chủ đầu tư) | SALE (nếu là Bên bán/Nhà thầu)",
          "contractNo": "Số hợp đồng gốc",
          "contractType": "Thi công | Nguyên tắc | Cho thuê | Dịch vụ",
          "contractDate": "YYYY-MM-DD hoặc rỗng",
          "partnerTaxCode": "MST đối tác (khác {{companyTaxCode}})",
          "partnerName": "Tên đầy đủ đối tác theo con dấu / hợp đồng",
          "partnerBankAccount": "Số tài khoản ngân hàng đối tác nếu có",
          "partnerBankName": "Tên ngân hàng đối tác nếu có",
          "siteAddress": "Địa chỉ thi công / tên công trình",
          "suggestedProjectCode": "Mã vụ việc khớp nhất từ danh mục A3 hoặc gợi ý ngắn gọn không dấu",
          "preTaxAmount": 0,
          "vatRate": 8,
          "vatAmount": 0,
          "totalAmount": 0,
          "paymentTerms": "Điều khoản & thời gian thanh toán tóm tắt",
          "warrantyMonths": 12,
          "stageName": "Tên giai đoạn / đợt nghiệm thu hoặc thanh toán",
          "dueDate": "YYYY-MM-DD nếu xác định được hạn thanh toán, ngược lại rỗng",
          "warnings": ["Cảnh báo nếu phát hiện lệch tên giữa văn bản & con dấu, thiếu ngày ký, hoặc lệch số tiền"]
        }
        """;
    }
}

/// <summary>
/// Tầng 3 (Thầy tạm thời): Gemini Vision API đọc trực tiếp PDF scan có dấu đỏ/chữ ký tay.
/// Cấu hình qua CFlow:GeminiApiKey hoặc biến môi trường GEMINI_API_KEY.
/// </summary>
public sealed class GeminiVisionContractExtractor(
    IHttpClientFactory httpFactory,
    IConfiguration config) : IDocumentExtractor
{
    public string EngineName => "GEMINI_VISION";
    private string ApiKey => (config["CFlow:GeminiApiKey"] ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY") ?? "").Trim();
    private string ModelName => (config["CFlow:GeminiModel"] ?? "gemini-2.5-flash").Trim();
    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey);

    public async Task<ExtractedContractDraft?> TryExtractAsync(
        string companyTaxCode,
        string fileName,
        string contentType,
        byte[] fileBytes,
        string localOcrText,
        IReadOnlyList<ProjectRowDto> projects,
        IReadOnlyList<ProjectAliasRowDto> aliases,
        CancellationToken ct = default)
    {
        if (!IsConfigured || fileBytes.Length == 0 || fileBytes.Length > 20 * 1024 * 1024) return null;

        var mime = ResolveGeminiMime(fileName, contentType);
        if (mime == null) return null;

        var prompt = LocalModelContractExtractor.BuildExtractionPrompt(companyTaxCode, fileName, projects);
        var url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(ModelName)}:generateContent?key={Uri.EscapeDataString(ApiKey)}";

        var body = JsonSerializer.Serialize(new
        {
            contents = new[]
            {
                new
                {
                    parts = new object[]
                    {
                        new { text = prompt },
                        new
                        {
                            inline_data = new
                            {
                                mime_type = mime,
                                data = Convert.ToBase64String(fileBytes)
                            }
                        }
                    }
                }
            },
            generationConfig = new
            {
                temperature = 0.0,
                responseMimeType = "application/json"
            }
        });

        var client = httpFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(60);
        using var res = await client.PostAsync(url, new StringContent(body, Encoding.UTF8, "application/json"), ct);
        if (!res.IsSuccessStatusCode) return null;

        var raw = await res.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(raw);
        var textPart = doc.RootElement
            .GetProperty("candidates")[0]
            .GetProperty("content")
            .GetProperty("parts")[0]
            .GetProperty("text")
            .GetString();

        if (string.IsNullOrWhiteSpace(textPart)) return null;
        return ParseStructuredJson(textPart, EngineName, companyTaxCode, fileName, localOcrText, projects, aliases);
    }

    internal static ExtractedContractDraft ParseStructuredJson(
        string jsonText,
        string engineName,
        string companyTaxCode,
        string fileName,
        string localOcrText,
        IReadOnlyList<ProjectRowDto> projects,
        IReadOnlyList<ProjectAliasRowDto> aliases)
    {
        var cleanJson = jsonText.Trim();
        if (cleanJson.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNl = cleanJson.IndexOf('\n');
            var lastFence = cleanJson.LastIndexOf("```", StringComparison.Ordinal);
            if (firstNl > 0 && lastFence > firstNl)
                cleanJson = cleanJson[(firstNl + 1)..lastFence].Trim();
        }

        using var doc = JsonDocument.Parse(cleanJson);
        var root = doc.RootElement;

        string Str(string name, string fallback = "") =>
            root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String
                ? (el.GetString() ?? fallback).Trim()
                : fallback;

        decimal Dec(string name)
        {
            if (!root.TryGetProperty(name, out var el)) return 0m;
            if (el.ValueKind == JsonValueKind.Number && el.TryGetDecimal(out var d)) return d;
            if (el.ValueKind == JsonValueKind.String)
            {
                var digits = Regex.Replace(el.GetString() ?? "", "[^0-9\\.]", "");
                if (decimal.TryParse(digits, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
                    return parsed;
            }
            return 0m;
        }

        int? IntNull(string name)
        {
            if (!root.TryGetProperty(name, out var el)) return null;
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var v)) return v;
            return null;
        }

        var warnings = new List<string>();
        if (root.TryGetProperty("warnings", out var wEl) && wEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in wEl.EnumerateArray())
            {
                var s = item.GetString();
                if (!string.IsNullOrWhiteSpace(s)) warnings.Add(s.Trim());
            }
        }

        var siteAddr = Str("siteAddress");
        var partnerName = Str("partnerName");
        var contractNo = Str("contractNo");
        var projectCode = Str("suggestedProjectCode");
        var aliasMatch = ContractValidator.SuggestProjectCode(siteAddr, partnerName, contractNo, projects, aliases);
        if (!string.IsNullOrWhiteSpace(aliasMatch))
            projectCode = aliasMatch;

        var preTax = Dec("preTaxAmount");
        var vat = Dec("vatAmount");
        var total = Dec("totalAmount");
        bool mathOk = preTax > 0 && total > 0 && Math.Abs((preTax + vat) - total) <= 5m;

        return new ExtractedContractDraft(
            DocType: Str("docType", "HDKT").ToUpperInvariant(),
            Direction: Str("direction", "PURCHASE").ToUpperInvariant() == "SALE" ? "SALE" : "PURCHASE",
            ContractNo: contractNo,
            ContractType: Str("contractType", "Thi công"),
            ContractDate: Str("contractDate"),
            PartnerTaxCode: Str("partnerTaxCode"),
            PartnerName: partnerName,
            PartnerBankAccount: Str("partnerBankAccount"),
            PartnerBankName: Str("partnerBankName"),
            SiteAddress: siteAddr,
            SuggestedProjectCode: projectCode,
            PreTaxAmount: preTax,
            VatRate: Dec("vatRate"),
            VatAmount: vat,
            TotalAmount: total,
            PaymentTerms: Str("paymentTerms"),
            WarrantyMonths: IntNull("warrantyMonths"),
            StageName: Str("stageName", "Hợp đồng gốc"),
            DueDate: Str("dueDate"),
            EngineUsed: engineName,
            Confidence: mathOk && !string.IsNullOrWhiteSpace(contractNo) ? "HIGH" : "MEDIUM",
            LocalOcrText: localOcrText,
            RawAiJson: cleanJson,
            Warnings: warnings);
    }

    private static string? ResolveGeminiMime(string fileName, string contentType)
    {
        var ext = Path.GetExtension(fileName ?? "").ToLowerInvariant();
        return ext switch
        {
            ".pdf" => "application/pdf",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            _ => contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ? contentType : null
        };
    }
}
