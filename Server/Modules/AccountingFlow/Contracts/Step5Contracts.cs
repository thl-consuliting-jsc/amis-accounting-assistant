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
    string MatchOrigin, // "RULE_A5" | "LEDGER_HINT" | "DEFAULT" | "MANUAL"
    string Status,      // "AUTO_MATCHED" | "NEEDS_REVIEW" | "MANUALLY_EDITED"
    string ReviewReason,
    DateTime UpdatedAtUtc);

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

public sealed record Step5SummaryDto(
    int TotalEntries,
    int AutoMatchedCount,
    int NeedsReviewCount,
    int ManuallyEditedCount,
    int MissingInvoicesCount,
    decimal TotalPurchaseAmount,
    decimal TotalSoldAmount,
    decimal TotalBankIn,
    decimal TotalBankOut);

public sealed record Step5PeriodSnapshotDto(
    string CompanyTaxCode,
    int Month,
    int Year,
    string PeriodKey,
    Step5SummaryDto Summary,
    List<Step5EntryDto> Entries,
    List<Step5MissingInvoiceAlertDto> MissingInvoices,
    DateTime? GeneratedAtUtc);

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
    string? RuleKeywords = null);
