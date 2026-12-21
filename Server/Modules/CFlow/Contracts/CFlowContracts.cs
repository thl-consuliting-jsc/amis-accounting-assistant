namespace AmisAssistant.Server.Modules.CFlow.Contracts;

public sealed record ProjectRowDto(
    string ProjectCode,
    string CompanyTaxCode,
    string ProjectName,
    string CustomerTaxCode,
    string CustomerName,
    string SiteAddress,
    int Year,
    string Status, // "dang thi cong" | "da xong"
    decimal OpeningWip154,
    string Notes,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);

public sealed record ProjectAliasRowDto(
    string Id,
    string CompanyTaxCode,
    string ProjectCode,
    string AliasText,
    string Source, // "MANUAL" | "AUTO_LEARNED" | "A3_IMPORT"
    DateTime CreatedAtUtc);

public sealed record ContractRowDto(
    string Id,
    string CompanyTaxCode,
    string ProjectCode,
    string Direction, // "SALE" | "PURCHASE"
    string DocType,   // "HDKT" | "PLHD" | "BBNT" | "DNTT" | "QT"
    string ContractNo,
    string ContractType, // "Thi cong" | "Nguyen tac" | "Cho thue" | "Dich vu"
    DateTime? ContractDate,
    string PartnerTaxCode,
    string PartnerName,
    string PartnerBankAccount,
    string PartnerBankName,
    string SiteAddress,
    decimal PreTaxAmount,
    decimal VatRate,
    decimal VatAmount,
    decimal TotalAmount,
    string CurrencyCode,
    string PaymentTerms,
    int? WarrantyMonths,
    string Status, // "NEEDS_REVIEW" | "APPROVED" | "IN_PROGRESS" | "ACCEPTED" | "PAID"
    string? DriveFileId,
    string FileName,
    string FileSha256,
    string EngineUsed, // "LOCAL_RULE" | "LOCAL_MODEL" | "GEMINI_VISION" | "MANUAL"
    string Confidence, // "HIGH" | "MEDIUM" | "LOW"
    string AiRawJson,
    string WarningsJson,
    string? ApprovedBy,
    DateTime? ApprovedAtUtc,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);

public sealed record ContractMilestoneRowDto(
    string Id,
    string ContractId,
    string CompanyTaxCode,
    string DocType, // "PLHD" | "BBNT" | "DNTT" | "QT"
    string StageName,
    DateTime? DocDate,
    DateTime? DueDate,
    decimal AcceptedPreTax,
    decimal AcceptedVat,
    decimal AcceptedTotal,
    string? LinkedInvoiceId,
    string? LinkedBankTxId,
    string? DriveFileId,
    string FileName,
    string Status, // "PENDING" | "APPROVED" | "PAID"
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);

public sealed record DocumentProjectLinkRowDto(
    string Id,
    string CompanyTaxCode,
    string ProjectCode,
    string? ContractId,
    string SourceType, // "CONTRACT_SALE" | "CONTRACT_PURCHASE" | "INVOICE_SOLD" | "INVOICE_PURCHASE" | "BANK_TX" | "PAYROLL"
    string SourceId,
    string Bucket, // "REV_511" | "MAT_621" | "LABOR_622" | "CPC_627" | "SUB_331"
    decimal Amount,
    decimal VatAmount,
    string MatchSource, // "AUTO_RULE" | "AI" | "MANUAL"
    string Confidence,
    DateTime CreatedAtUtc);

public sealed record AiTrainingSampleRowDto(
    string SampleId,
    string CompanyTaxCode,
    string DocType,
    string FileName,
    string? DriveFileId,
    string FileSha256,
    string LocalOcrText,
    string TeacherOutputJson,
    string ApprovedOutputJson,
    IReadOnlyList<string> CorrectedFields,
    string EngineUsed,
    bool IsVerified,
    string? VerifiedBy,
    DateTime? VerifiedAtUtc,
    DateTime CreatedAtUtc);

public sealed record ExtractedContractDraft(
    string DocType,
    string Direction,
    string ContractNo,
    string ContractType,
    string? ContractDate, // yyyy-MM-dd
    string PartnerTaxCode,
    string PartnerName,
    string PartnerBankAccount,
    string PartnerBankName,
    string SiteAddress,
    string SuggestedProjectCode,
    decimal PreTaxAmount,
    decimal VatRate,
    decimal VatAmount,
    decimal TotalAmount,
    string PaymentTerms,
    int? WarrantyMonths,
    string StageName,
    string? DueDate,
    string EngineUsed,
    string Confidence,
    string LocalOcrText,
    string RawAiJson,
    IReadOnlyList<string> Warnings)
{
    public Dictionary<string,string> Sources { get; init; } = new();
    public string? LinkedContractId { get; init; }
    public string? LinkedMilestoneId { get; init; }
    public string? CostBucket { get; init; }
    public List<string> ConflictFields { get; init; } = [];
}

public sealed record ApproveContractRequest(
    string? SampleId,
    string? ContractId,
    string DocType,
    string Direction,
    string ContractNo,
    string ContractType,
    string? ContractDate,
    string PartnerTaxCode,
    string PartnerName,
    string PartnerBankAccount,
    string PartnerBankName,
    string SiteAddress,
    string ProjectCode,
    string? NewProjectName,
    decimal PreTaxAmount,
    decimal VatRate,
    decimal VatAmount,
    decimal TotalAmount,
    string PaymentTerms,
    int? WarrantyMonths,
    string? StageName,
    string? DueDate,
    string? CostBucket, // "REV_511" | "MAT_621" | "LABOR_622" | "CPC_627" | "SUB_331"
    string? DriveFileId,
    string FileName,
    string FileSha256,
    string EngineUsed,
    string? LocalOcrText,
    string? TeacherOutputJson,
    bool LearnAlias = true, bool ReviewedWarnings = false, string? LinkedMilestoneId = null);

public sealed record UpsertProjectRequest(
    string ProjectCode,
    string ProjectName,
    string? CustomerTaxCode,
    string? CustomerName,
    string? SiteAddress,
    int? Year,
    string? Status,
    decimal? OpeningWip154,
    string? Notes);

public sealed record ProjectPnLRowDto(
    string ProjectCode,
    int Year,
    string ProjectName,
    string ContractType,
    string CustomerName,
    string CustomerTaxCode,
    string ContractNo,
    decimal NetRevenue,
    decimal OutputVat,
    decimal TotalRevenueWithVat,
    decimal OpeningWip154,
    decimal Material621,
    decimal Labor622,
    decimal Overhead627,
    decimal Subcontract331,
    decimal TotalWip154Period,
    decimal CostOfGoodsSold,
    decimal EndingWip154,
    decimal GrossProfit,
    decimal CostToRevenueRatioPct,
    string Status,
    int ContractCount,
    int MilestoneCount);

public sealed record TrainingDatasetStatsDto(
    string CompanyTaxCode,
    string StorageBackend,
    int TotalSamples,
    int VerifiedSamples,
    int TargetForLocalFineTune,
    int LocalRuleCount,
    int LocalModelCount,
    int CloudApiCount,
    double ZeroEditAccuracyPct,
    bool CloudApiConfigured,
    bool LocalModelConfigured,
    IReadOnlyDictionary<string, int> TopCorrectedFields);
