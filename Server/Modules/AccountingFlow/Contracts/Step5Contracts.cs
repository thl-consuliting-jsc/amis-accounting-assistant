namespace AmisAssistant.Server.Modules.AccountingFlow.Contracts;

public static class Step5SourceType
{
    public const string InvoicePurchase = "INVOICE_PURCHASE";
    public const string InvoiceSold = "INVOICE_SOLD";
    public const string BankOut = "BANK_OUT";
    public const string BankIn = "BANK_IN";
    public const string Payroll = "PAYROLL";
}

public static class Step5EntryStatus
{
    public const string AutoMatched = "AUTO_MATCHED";
    public const string NeedsReview = "NEEDS_REVIEW";
    public const string ManuallyEdited = "MANUALLY_EDITED";
    public const string Blocked = "BLOCKED";
}

public static class GateCheckStatus
{
    public const string Pass = "PASS";
    public const string Warning = "WARNING";
    public const string Blocker = "BLOCKER";
}

public static class PeriodApprovalStatus
{
    public const string Draft = "DRAFT";
    public const string Submitted = "SUBMITTED";
    public const string Approved = "APPROVED";
    public const string Rejected = "REJECTED";
}

public sealed record Step5EntryDto(
    string EntryId,
    string SourceType,
    string SourceId,
    string DocDate,
    string DocNumber,
    string Description,
    string PartnerTaxCode,
    string PartnerName,
    string PartnerCode,
    bool PartnerPendingAmis,
    string ProjectCode,
    string ProjectName,
    string DebitAccount,
    string CreditAccount,
    string VatAccount,
    decimal PreTaxAmount,
    decimal VatAmount,
    decimal TotalAmount,
    string AmisVoucherType,
    string MatchedRuleCode,
    string MatchOrigin, // "RULE_A5" | "LEDGER_HINT" | "DEFAULT" | "MANUAL" | "INV_REPLACED"
    string Status,      // "AUTO_MATCHED" | "NEEDS_REVIEW" | "MANUALLY_EDITED" | "BLOCKED"
    string ReviewReason,
    DateTime UpdatedAtUtc,
    // --- Construction & NĐ 254/2026 extensions ---
    int InvoiceStatusCode = 1,          // 1 Mới, 2 Thay thế, 3 Điều chỉnh, 4 Bị thay thế, 5 Bị điều chỉnh, 6 Bị hủy
    string InvoiceStatusText = "",
    string DeclarationYear = "",        // Cột A trên bảng kê VAT
    string DeclarationQuarter = "",     // Cột B trên bảng kê VAT ("1".."4" hoặc "KKK")
    string RelatedInvoiceRef = "",      // Số/ký hiệu HĐ gốc (nếu thay thế/điều chỉnh)
    string RelatedInvoiceDate = "",     // Ngày HĐ gốc
    bool IsSharedVat = false,           // Cờ "DC" đưa vào tab PB VAT (TH02)
    bool ExcludeFromAmis = false,       // true với HĐ bị thay thế (KHT) hoặc bị hủy
    string VatRateText = "",            // "8%", "10%", "KCT"...
    string CostBucket = "",             // "MAT_1541" | "LABOR_1542" | "CPC_1543" | "WIP_1545" | "OPEX_6422" | "REV_511" | "NONE"
    string InvoiceSymbol = "",          // Ký hiệu hóa đơn (VD: C26TWF)
    string InvoiceNo = "",              // Số hóa đơn (VD: 1, 3580)
    string InspectionResult = "",       // Đã cấp mã hoá đơn | Cục Thuế đã nhận...
    string InformationNote = "",        // Ghi chú chuỗi thay thế / điều chỉnh
    string Currency = "VND",            // VND | USD...
    decimal ExchangeRate = 1m,          // Tỷ giá
    decimal OriginalTotal = 0m,         // Tổng tiền nguyên tệ (USD)
    decimal OriginalPreTax = 0m,        // Doanh thu / tiền hàng nguyên tệ (USD)
    decimal OriginalVat = 0m,           // Tiền thuế nguyên tệ (USD)
    bool IsContractorTax = false,       // Giao dịch thẻ quốc tế / Thuế nhà thầu (MOTO)
    string CustomerAnswer = "",         // Câu trả lời của người dùng về khoản tiền chưa rõ (không tự đổi tài khoản)
    string AnsweredBy = "",
    DateTime? AnsweredAtUtc = null,
    string BankKey = "",                // Dấu nhận ra giao dịch theo nội dung, không đổi khi gửi lại sao kê
    string ConfirmedBy = "",            // Kế toán xác nhận định khoản web đề xuất là đúng
    bool SharedVatChosen = false,       // Kế toán đã tự bật hoặc tắt "dùng chung", lúc xuất không suy lại
    bool AutoAnswered = false,          // Câu trả lời do web tự điền theo các lần trước, chưa ai xác nhận
    bool AutoFillOff = false);          // Người dùng đã bỏ câu trả lời ở khoản này nên web không tự điền lại

public sealed record Step5MissingInvoiceAlertDto(
    string ContractId,
    string ContractNo,
    string Direction,
    string PartnerTaxCode,
    string PartnerName,
    string ProjectCode,
    string StageName,
    string DocDate,
    decimal ExpectedTotal,
    string Reason);

public sealed record Gate2CheckItemDto(
    int Index,
    string Code,
    string Title,
    string Criteria,
    string Status,          // "PASS" | "WARNING" | "BLOCKER"
    int AffectedCount,
    string Detail,
    List<string> AffectedEntryIds);

public sealed record ProjectCostBreakdownDto(
    string ProjectCode,
    string ProjectName,
    decimal Revenue,
    decimal Material1541,
    decimal Labor1542,
    decimal Overhead1543,
    decimal TotalCost,
    decimal CostToRevenuePct);

public sealed record Gate2ReportDto(
    int PassCount,
    int WarningCount,
    int BlockerCount,
    bool CanSubmit,
    List<Gate2CheckItemDto> Checks,
    List<ProjectCostBreakdownDto> ProjectBreakdowns,
    DateTime EvaluatedAtUtc);

public sealed record PeriodApprovalDto(
    string Status,          // "DRAFT" | "SUBMITTED" | "APPROVED" | "REJECTED"
    string? SubmittedBy,
    DateTime? SubmittedAtUtc,
    string? ReviewedBy,
    DateTime? ReviewedAtUtc,
    string? ReviewNote);

public sealed record Step5SummaryDto(
    int TotalEntries,
    int AutoMatchedCount,
    int NeedsReviewCount,
    int ManuallyEditedCount,
    int BlockedCount,
    int MissingInvoicesCount,
    decimal TotalPurchaseAmount,
    decimal TotalSoldAmount,
    decimal TotalBankIn,
    decimal TotalBankOut,
    decimal SharedVatPoolAmount = 0m);

public sealed record Step5PeriodSnapshotDto(
    string CompanyTaxCode,
    int Month,
    int Year,
    string PeriodKey,
    Step5SummaryDto Summary,
    List<Step5EntryDto> Entries,
    List<Step5MissingInvoiceAlertDto> MissingInvoices,
    DateTime? GeneratedAtUtc,
    Gate2ReportDto? Gate2 = null,
    PeriodApprovalDto? Approval = null,
    List<string>? Notes = null);         // Việc web chưa tự làm được, kế toán cần xem

public sealed record UpdateStep5EntryRequest(
    string? DebitAccount,
    string? CreditAccount,
    string? VatAccount,
    string? PartnerCode,
    string? PartnerName,
    string? ProjectCode,
    string? AmisVoucherType,
    string? Description,
    bool SaveAsRule = false,
    string? RuleGroupName = null,
    string? RuleKeywords = null,
    bool? IsSharedVat = null,
    string? DeclarationYear = null,
    string? DeclarationQuarter = null,
    string? RelatedInvoiceRef = null,
    string? RelatedInvoiceDate = null,
    string? CostBucket = null,
    decimal? ExchangeRate = null);      // Tỷ giá cho giao dịch ngân hàng ngoại tệ

public sealed record Gate3ActionRequest(string? Note = null);

public sealed record Step6PublishResultDto(
    string PeriodKey,
    int UploadedCount,
    List<string> FileNames,
    bool DriveArchived,
    string? Message);
