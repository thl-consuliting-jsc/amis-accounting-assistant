namespace AmisAssistant.Server.Modules.AccountingFlow.Contracts;

public static class MonthCellStatus
{
    public const string Ok = "OK";      // Đã đủ
    public const string Todo = "TODO";  // Cần người dùng làm
    public const string Wait = "WAIT";  // Web hoặc kế toán đang làm
    public const string None = "NONE";  // Chưa đến hoặc không phát sinh
}

public static class MonthTaskAction
{
    public const string Upload = "UPLOAD";
    public const string Answer = "ANSWER";
    public const string Classify = "CLASSIFY";
}

public static class MonthRow
{
    public const string Invoice = "INVOICE";
    public const string Tax = "TAX";
    public const string Bank = "BANK";
    public const string Payroll = "PAYROLL";
    public const string Contract = "CONTRACT";
    public const string Classify = "CLASSIFY";
    public const string Amis = "AMIS";
}

public sealed record MonthCellDto(string Status, string Text, string Detail);

public sealed record MonthTaskDto(string Row, string Action, string Title, string Detail, bool CanSkip = false);

public sealed record MonthOverviewDto(
    int Month,
    bool Ended,
    Dictionary<string, MonthCellDto> Cells,
    List<MonthTaskDto> Tasks,
    string ApprovalStatus);

public sealed record YearOverviewDto(
    string TaxCode,
    string CompanyName,
    int Year,
    int FocusMonth,
    List<MonthOverviewDto> Months);

public sealed record MoneyQuestionDto(
    string EntryId,
    bool IsIncome,
    string Date,
    decimal Amount,
    string PartnerName,
    string Description,
    string Answer,
    string Suggestion,      // Chỉ để gợi ý, người dùng vẫn phải nhận
    string SuggestionFrom,  // "CONTENT" theo nội dung chuyển khoản | "HISTORY" theo câu trả lời lần trước | ""
    string AnsweredBy,
    DateTime? AnsweredAtUtc,
    bool AutoAnswered = false);         // Web tự điền theo các lần trước

public sealed record MoneyAnswerRequest(string EntryId, string? Answer, decimal? Amount = null);

public sealed record MonthSkipRequest(string Row, bool Skipped);

public sealed record DocumentIntakeDto(
    string FileName,
    string Kind,        // "BANK" | "STEP3" | "STEP4" | "UNKNOWN"
    string DocType,
    string BankCode,
    string AccountNumber,
    string Partner,
    int Year,
    int Month,
    bool MonthFound,
    string Note,
    bool Readable = true); // false: sao kê không đọc được giao dịch nào, không cho lưu
