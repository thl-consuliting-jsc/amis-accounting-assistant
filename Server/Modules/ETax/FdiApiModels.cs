using FdiEInvoice.Core.Models;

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
    public string? SortBy { get; set; }
    public string? SortDir { get; set; }
}

public sealed class FdiSyncRequest
{
    public string Token { get; set; } = "";
    public string Type { get; set; } = "ALL";
    public DateTime From { get; set; }
    public DateTime To { get; set; }
    public bool IncludeLines { get; set; } = true;
    public bool DownloadXml { get; set; } = true;
    public bool DownloadOriginalPdf { get; set; } = true;

    // Chọn chi tiết 4 luồng Hóa đơn (nếu không truyền sẽ suy ra từ Type để tương thích ngược)
    public string? Preset { get; set; }
    public bool? PurchaseRegular { get; set; }
    public bool? PurchaseSco { get; set; }
    public bool? SoldRegular { get; set; }
    public bool? SoldSco { get; set; }
    public string? SyncDepth { get; set; } // FULL | HEADER_ONLY | STATUS_ONLY
    public bool AutoVerifySuppliers { get; set; }
    public bool ForceRefresh { get; set; }

    public GdtStreamSelection ResolveSelection()
    {
        string depth = !string.IsNullOrWhiteSpace(SyncDepth)
            ? FdiSyncDepthConstants.Normalize(SyncDepth)
            : (!IncludeLines && !DownloadXml ? FdiSyncDepthConstants.HeaderOnly : FdiSyncDepthConstants.Full);

        if (PurchaseRegular.HasValue || PurchaseSco.HasValue || SoldRegular.HasValue || SoldSco.HasValue)
        {
            var sel = new GdtStreamSelection
            {
                PurchaseRegular = PurchaseRegular ?? false,
                PurchaseSco = PurchaseSco ?? false,
                SoldRegular = SoldRegular ?? false,
                SoldSco = SoldSco ?? false,
                SyncDepth = depth
            };
            if (!sel.HasAny)
                throw new ArgumentException("Phải chọn ít nhất một luồng hóa đơn để đồng bộ.");
            return sel;
        }

        if (!string.IsNullOrWhiteSpace(Preset) &&
            !Preset.Equals(FdiInvoicePresetConstants.Custom, StringComparison.OrdinalIgnoreCase))
        {
            var sel = FdiInvoicePresetConstants.ToSelection(Preset);
            sel.SyncDepth = depth;
            return sel;
        }

        return GdtStreamSelection.FromLegacyType(Type, depth);
    }
}

public sealed class FdiLoginRequest
{
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string CaptchaKey { get; set; } = "";
    public string CaptchaValue { get; set; } = "";
    public string? TaxCode { get; set; }
    public bool SuppressAutoResume { get; set; }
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

public sealed class FdiScheduleUpsertRequest
{
    public string? Id { get; set; }
    public string? ScheduleName { get; set; }
    public string TargetGroup { get; set; } = "ALL"; // ALL | INVOICE | TAX
    public bool Enabled { get; set; } = true;

    public string Frequency { get; set; } = "DAILY"; // DAILY | WEEKLY | TAX_SEASON_HYBRID | ONCE
    public List<string>? TimeSlots { get; set; }
    public List<int>? DaysOfWeek { get; set; }
    public bool CatchUpOnStartup { get; set; } = true;
    public bool AutoResumeOnLogin { get; set; } = true;
    public int OverlapDays { get; set; } = 15;
    public int ChunkDays { get; set; } = 7;

    public string InvoicePreset { get; set; } = FdiInvoicePresetConstants.FullAll;
    public bool PurchaseRegular { get; set; } = true;
    public bool PurchaseSco { get; set; } = true;
    public bool SoldRegular { get; set; } = true;
    public bool SoldSco { get; set; } = true;
    public string SyncDepth { get; set; } = FdiSyncDepthConstants.Full;
    public bool AutoVerifySuppliers { get; set; } = true;

    public bool TaxToKhaiDvc { get; set; } = true;
    public bool TaxToKhaiTdt { get; set; } = true;
    public bool TaxGiayNopTien { get; set; } = true;
    public bool TaxSeasonPeakDaily { get; set; } = true;

    public DateTime? AnchorFromDate { get; set; }
}

public sealed class FdiOnboardingSyncRequest
{
    public string? Token { get; set; }
    public string Scope { get; set; } = "CURRENT_YEAR"; // CURRENT_QUARTER | CURRENT_YEAR | TWO_YEARS | CUSTOM
    public DateTime? CustomFrom { get; set; }
    public string InvoicePreset { get; set; } = FdiInvoicePresetConstants.FullAll;
    public bool? PurchaseRegular { get; set; }
    public bool? PurchaseSco { get; set; }
    public bool? SoldRegular { get; set; }
    public bool? SoldSco { get; set; }
    public string SyncDepth { get; set; } = FdiSyncDepthConstants.Full;
    public int ChunkDays { get; set; } = 7;
    public bool IncludeTaxPortals { get; set; } = true;
    public bool AutoEnableDailySchedule { get; set; } = true;
    public bool AutoVerifySuppliers { get; set; } = true;
}

public sealed class FdiScheduleToggleRequest
{
    public bool Enabled { get; set; }
}

public sealed class FdiRunScheduleNowRequest
{
    public string? Token { get; set; }
    public string? TaxSessionId { get; set; }
}

public sealed class FdiBatchScheduleUpsertRequest
{
    public List<string> TaxCodes { get; set; } = new();
    public FdiScheduleUpsertRequest Config { get; set; } = new();
    public bool RunNow { get; set; }
}

public sealed class FdiBatchScheduleIdsRequest
{
    public List<string> ScheduleIds { get; set; } = new();
    public bool? Enabled { get; set; }
}
