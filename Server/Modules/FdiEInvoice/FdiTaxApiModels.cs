namespace AmisAssistant.Server.Modules.FdiEInvoice;

public sealed class FdiTaxQueryRequest
{
    public string? Source { get; set; }
    public string? MaGiaoDich { get; set; }
    public string? ToKhai { get; set; }
    public string? KyTinhThue { get; set; }
    public string? LoaiToKhai { get; set; }
    public string? NoiNop { get; set; }
    public string? TrangThai { get; set; }
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
}

public sealed class FdiGntQueryRequest
{
    public string? MaGiaoDich { get; set; }
    public string? SoChungTu { get; set; }
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
}

public sealed class FdiTaxPortalCaptchaRequest
{
    public string Portal { get; set; } = "DICH_VU_CONG"; // DICH_VU_CONG | THUE_DIEN_TU | CA_NHAN
    public string? SessionId { get; set; }
}

public sealed class FdiTaxPortalLoginRequest
{
    public string SessionId { get; set; } = "";
    public string Portal { get; set; } = "DICH_VU_CONG";
    public string? TaxCode { get; set; }
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string CaptchaCode { get; set; } = "";
    public string AccountType { get; set; } = "DN"; // DN | CN
}

public sealed class FdiTaxSyncRequest
{
    public string? SessionId { get; set; }
    public string DocumentType { get; set; } = "TO_KHAI_DICH_VU_CONG"; // TO_KHAI_DICH_VU_CONG | TO_KHAI_THUE_DIEN_TU | GIAY_NOP_TIEN
    public string AccountType { get; set; } = "DN"; // DN | CN
    public string? TdtUsername { get; set; }
    public DateTime From { get; set; }
    public DateTime To { get; set; }
}

public sealed class FdiTaxDeleteRequest
{
    public string DataType { get; set; } = "ALL"; // ALL | tokhai | giayNopTien
    public DateTime From { get; set; }
    public DateTime To { get; set; }
    public bool DeleteFiles { get; set; } = true;
}

public sealed class FdiTaxExportRequest
{
    public string Source { get; set; } = "DICH_VU_CONG"; // DICH_VU_CONG | THUE_DIEN_TU
    public DateTime From { get; set; }
    public DateTime To { get; set; }
}
