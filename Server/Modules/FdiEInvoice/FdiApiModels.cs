namespace AmisAssistant.Server.Modules.FdiEInvoice;

public sealed class FdiQueryRequest
{
    public string Type { get; set; } = "SOLD";
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
    public string? PartnerTaxCode { get; set; }
    public string? BuyerCccd { get; set; }
    public int? InvoiceState { get; set; }
    public int? ProcessingStatus { get; set; }
    public int? TemplateCode { get; set; }
    public string? Symbol { get; set; }
    public int? InvoiceNumber { get; set; }
    public bool? OnlyAuthorized { get; set; }
    public int Limit { get; set; } = 100;
    public int Offset { get; set; }
}

public sealed class FdiSyncRequest
{
    public string Token { get; set; } = "";
    public string Type { get; set; } = "ALL";
    public DateTime From { get; set; }
    public DateTime To { get; set; }
    public bool IncludeLines { get; set; } = true;
    public bool DownloadXml { get; set; } = true;
}

public sealed class FdiLoginRequest
{
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string CaptchaKey { get; set; } = "";
    public string CaptchaValue { get; set; } = "";
}

public sealed class FdiExportRequest
{
    public string Type { get; set; } = "ALL";
    public DateTime From { get; set; }
    public DateTime To { get; set; }
    public bool IncludeHtml { get; set; } = true;
    public bool IncludeXml { get; set; } = true;
    public bool IncludePdf { get; set; } = true;
}
