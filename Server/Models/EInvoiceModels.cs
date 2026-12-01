using System;
using System.Collections.Generic;

namespace AmisAssistant.Server.Models
{
    public class EInvoiceRecordDto
    {
        public int Id { get; set; }
        public int CompanyId { get; set; }
        public string? GdtInvoiceId { get; set; }
        public string InvoiceNo { get; set; } = "";
        public string InvoiceSymbol { get; set; } = "";
        public string TemplateCode { get; set; } = "1";
        public DateTime InvoiceDate { get; set; }
        public DateTime? SignedDate { get; set; }
        public string? TaxAuthorityCode { get; set; }
        public string InvoiceType { get; set; } = "IN"; // IN | OUT

        public string PartnerCode { get; set; } = "";
        public string PartnerName { get; set; } = "";
        public string TaxCode { get; set; } = ""; // Counterparty MST
        public string? SellerTaxCode { get; set; }
        public string? SellerName { get; set; }
        public string? SellerAddress { get; set; }
        public string? SellerBankAccount { get; set; }
        public string? SellerBankName { get; set; }
        public string? BuyerTaxCode { get; set; }
        public string? BuyerName { get; set; }
        public string? BuyerAddress { get; set; }
        public string? BuyerBankAccount { get; set; }
        public string? SellerTaxStatus { get; set; }

        public string CurrencyCode { get; set; } = "VND";
        public decimal ExchangeRate { get; set; } = 1m;
        public decimal PreTaxAmount { get; set; }
        public decimal TaxAmount { get; set; }
        public decimal FeeAmount { get; set; }
        public decimal DiscountAmount { get; set; }
        public decimal TotalAmount { get; set; }
        public string? TotalAmountInWords { get; set; }
        public string? PaymentMethod { get; set; }

        public string DebitAccount { get; set; } = "";
        public string CreditAccount { get; set; } = "";

        public int InvoiceState { get; set; } = 1; // 1: Mới, 2: Thay thế, 3: Điều chỉnh, 4: Bị thay thế, 5: Bị điều chỉnh, 6: Bị hủy
        public int ProcessingStatus { get; set; } = 5;
        public string Status { get; set; } = "Hóa đơn mới";
        public bool IsNotForDeclaration { get; set; }
        public bool IsRejectedForDeclaration { get; set; }
        public bool IsNotDeductible { get; set; }
        public bool IsErrorInvoice { get; set; }

        public string? RelatedOriginalSymbol { get; set; }
        public string? RelatedOriginalTemplateCode { get; set; }
        public string? RelatedOriginalNo { get; set; }
        public string? RelatedGroupId { get; set; }

        public string? XmlFilePath { get; set; }
        public string? LookupKey { get; set; }
        public string? LookupUrl { get; set; }
        public string? PdfFileName { get; set; }
        public bool HasXml => !string.IsNullOrWhiteSpace(XmlFilePath);
        public string? RawFileSource { get; set; }
        public string? Note { get; set; }

        public int Month { get; set; }
        public int Year { get; set; }
        public int ItemCount { get; set; }
        public int MissingCodeCount { get; set; }
        public string MappingSummaryStatus { get; set; } = "MAPPED"; // MAPPED | MISSING_CODE | NO_ITEMS

        public List<EInvoiceItemDto> Items { get; set; } = new();
    }

    public class EInvoiceItemDto
    {
        public int Id { get; set; }
        public int InvoiceId { get; set; }
        public int LineNo { get; set; }
        public int LineNature { get; set; } = 1; // 1: HH/DV, 2: Khuyến mại, 3: Chiết khấu, 4: Ghi chú
        public string ItemCode { get; set; } = "";
        public string ItemName { get; set; } = "";
        public string Unit { get; set; } = "";
        public decimal Quantity { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal DiscountRate { get; set; }
        public decimal DiscountAmount { get; set; }
        public string TaxRateLabel { get; set; } = "10%";
        public decimal TaxRate { get; set; } = 10m;
        public decimal PreTaxAmount { get; set; }
        public decimal TaxAmount { get; set; }
        public decimal TotalAmount { get; set; }

        public string? MappedMisaItemCode { get; set; }
        public string? MappedMisaItemName { get; set; }
        public string? MappedAccountCode { get; set; }
        public string MappingStatus { get; set; } = "MISSING_CODE"; // MAPPED | MISSING_CODE | IGNORED
    }

    public class ItemMappingRuleDto
    {
        public int Id { get; set; }
        public int CompanyId { get; set; }
        public string? PartnerTaxCode { get; set; }
        public string RawItemName { get; set; } = "";
        public string NormalizedItemName { get; set; } = "";
        public string InvoiceType { get; set; } = "IN";
        public string MisaItemCode { get; set; } = "";
        public string? MisaItemName { get; set; }
        public string AccountCode { get; set; } = "";
        public string? TaxRateLabel { get; set; }
        public DateTime UpdatedAt { get; set; }
    }

    public class PartnerTaxCacheDto
    {
        public string TaxCode { get; set; } = "";
        public string? CompanyName { get; set; }
        public string? Address { get; set; }
        public string? Representative { get; set; }
        public string? TaxStatus { get; set; }
        public bool IsRisky { get; set; }
        public DateTime LastCheckedAt { get; set; }
    }

    public class EInvoiceSyncLogDto
    {
        public int Id { get; set; }
        public int CompanyId { get; set; }
        public string SourceType { get; set; } = "XML_IMPORT";
        public string InvoiceType { get; set; } = "ALL";
        public DateTime? DateFrom { get; set; }
        public DateTime? DateTo { get; set; }
        public int TotalFetched { get; set; }
        public int InsertedCount { get; set; }
        public int UpdatedCount { get; set; }
        public int MissingCodeCount { get; set; }
        public string Status { get; set; } = "COMPLETED";
        public string? Message { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    public class GdtCaptchaResult
    {
        public bool Success { get; set; }
        public string? Key { get; set; }
        public string? SvgContent { get; set; }
        public string? Message { get; set; }
    }

    public class GdtLoginRequest
    {
        public string Username { get; set; } = "";
        public string Password { get; set; } = "";
        public string CaptchaKey { get; set; } = "";
        public string CaptchaValue { get; set; } = "";
    }

    public class GdtLoginResult
    {
        public bool Success { get; set; }
        public string? Token { get; set; }
        public string? Message { get; set; }
    }

    public class GdtSyncRequest
    {
        public string Token { get; set; } = "";
        public string InvoiceType { get; set; } = "ALL"; // ALL | IN | OUT
        public DateTime DateFrom { get; set; }
        public DateTime DateTo { get; set; }
        public bool IncludeLineDetails { get; set; } = true;
        public bool DownloadXml { get; set; } = false;
        public int WindowDays { get; set; } = 7;
        public bool ForceRefresh { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public bool RequireComplete { get; set; }
    }

    public class GdtSyncJobDto
    {
        public Guid Id { get; set; }
        public int CompanyId { get; set; }
        public string Status { get; set; } = "PENDING";
        public DateTime DateFrom { get; set; }
        public DateTime DateTo { get; set; }
        public int WindowDays { get; set; }
        public int TotalSteps { get; set; }
        public int CompletedSteps { get; set; }
        public int SkippedSteps { get; set; }
        public int TotalFetched { get; set; }
        public int InsertedCount { get; set; }
        public int UpdatedCount { get; set; }
        public string? Error { get; set; }
        public DateTime CreatedAt { get; set; }
        public List<GdtSyncStepDto> Steps { get; set; } = new();
    }

    public class GdtSyncStepDto
    {
        public Guid Id { get; set; }
        public Guid JobId { get; set; }
        public string InvoiceType { get; set; } = "IN";
        public DateTime DateFrom { get; set; }
        public DateTime DateTo { get; set; }
        public string Status { get; set; } = "PENDING";
        public int TotalFetched { get; set; }
        public int InsertedCount { get; set; }
        public int UpdatedCount { get; set; }
        public string? Error { get; set; }
    }

    public class SaveItemMappingRequest
    {
        public string MisaItemCode { get; set; } = "";
        public string? MisaItemName { get; set; }
        public string AccountCode { get; set; } = "";
        public bool RememberRule { get; set; } = true;
        public bool ApplyToPartnerOnly { get; set; } = true;
    }

    public class UpdateInvoiceFlagsRequest
    {
        public bool? IsNotForDeclaration { get; set; }
        public bool? IsRejectedForDeclaration { get; set; }
        public bool? IsNotDeductible { get; set; }
        public bool? IsErrorInvoice { get; set; }
        public string? Note { get; set; }
    }

    public class EInvoiceImportResult
    {
        public bool Success { get; set; }
        public int TotalFiles { get; set; }
        public int TotalFetched { get; set; }
        public int TotalParsed { get; set; }
        public int InsertedCount { get; set; }
        public int UpdatedCount { get; set; }
        public int MissingCodeCount { get; set; }
        public List<string> Errors { get; set; } = new();
        public string Message { get; set; } = "";
    }

    public class MisaMissingItemWarning
    {
        public int InvoiceId { get; set; }
        public string InvoiceNo { get; set; } = "";
        public string InvoiceSymbol { get; set; } = "";
        public string PartnerName { get; set; } = "";
        public int ItemId { get; set; }
        public int LineNo { get; set; }
        public string RawItemName { get; set; } = "";
        public string? CurrentAccountCode { get; set; }
    }

    public class EInvoiceFlatLineDto
    {
        public int ItemId { get; set; }
        public int InvoiceId { get; set; }
        public string InvoiceType { get; set; } = "IN";
        public string TemplateCode { get; set; } = "1";
        public string InvoiceSymbol { get; set; } = "";
        public string InvoiceNo { get; set; } = "";
        public DateTime InvoiceDate { get; set; }
        public string PartnerTaxCode { get; set; } = "";
        public string PartnerName { get; set; } = "";
        public int LineNo { get; set; }
        public int LineNature { get; set; }
        public string ItemCode { get; set; } = "";
        public string ItemName { get; set; } = "";
        public string Unit { get; set; } = "";
        public decimal Quantity { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal DiscountAmount { get; set; }
        public string TaxRateLabel { get; set; } = "10%";
        public decimal PreTaxAmount { get; set; }
        public decimal TaxAmount { get; set; }
        public decimal TotalAmount { get; set; }
        public string? MappedMisaItemCode { get; set; }
        public string? MappedMisaItemName { get; set; }
        public string? MappedAccountCode { get; set; }
        public string MappingStatus { get; set; } = "MISSING_CODE";
    }

    public class SupplierStatusDto
    {
        public string TaxCode { get; set; } = "";
        public string CompanyName { get; set; } = "";
        public string? Address { get; set; }
        public string TaxStatus { get; set; } = "Chưa kiểm tra";
        public bool IsRisky { get; set; }
        public DateTime? LastCheckedAt { get; set; }
        public int InvoiceCount { get; set; }
        public decimal TotalAmount { get; set; }
    }
}
