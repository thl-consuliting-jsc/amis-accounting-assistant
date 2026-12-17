using System;
using System.Collections.Generic;
using System.Linq;

namespace FdiEInvoice.Core.Models
{
    public static class FdiSyncStreamConstants
    {
        public const string PurchaseRegular = "PURCHASE_REGULAR";
        public const string PurchaseSco = "PURCHASE_SCO";
        public const string SoldRegular = "SOLD_REGULAR";
        public const string SoldSco = "SOLD_SCO";

        public const string ToKhaiDichVuCong = "TO_KHAI_DICH_VU_CONG";
        public const string ToKhaiThueDienTu = "TO_KHAI_THUE_DIEN_TU";
        public const string GiayNopTien = "GIAY_NOP_TIEN";

        public static readonly string[] AllInvoiceStreams =
        {
            PurchaseRegular, PurchaseSco, SoldRegular, SoldSco
        };

        public static readonly string[] AllTaxStreams =
        {
            ToKhaiDichVuCong, ToKhaiThueDienTu, GiayNopTien
        };

        public static bool IsInvoiceStream(string stream) =>
            AllInvoiceStreams.Contains(stream, StringComparer.OrdinalIgnoreCase);

        public static string Normalize(string stream) =>
            stream?.Trim().ToUpperInvariant() switch
            {
                PurchaseRegular => PurchaseRegular,
                PurchaseSco => PurchaseSco,
                SoldRegular => SoldRegular,
                SoldSco => SoldSco,
                ToKhaiDichVuCong or "DICH_VU_CONG" => ToKhaiDichVuCong,
                ToKhaiThueDienTu or "THUE_DIEN_TU" => ToKhaiThueDienTu,
                GiayNopTien or "GNT" => GiayNopTien,
                _ => throw new ArgumentException($"Luồng đồng bộ không hợp lệ: {stream}")
            };

        public static string DisplayName(string stream) =>
            stream?.Trim().ToUpperInvariant() switch
            {
                PurchaseRegular => "Mua vào thông thường",
                PurchaseSco => "Mua vào máy tính tiền",
                SoldRegular => "Bán ra thông thường",
                SoldSco => "Bán ra máy tính tiền",
                ToKhaiDichVuCong => "Tờ khai Dịch vụ công",
                ToKhaiThueDienTu => "Tờ khai Thuế điện tử",
                GiayNopTien => "Giấy nộp tiền NSNN",
                _ => stream ?? ""
            };
    }

    public static class FdiInvoicePresetConstants
    {
        public const string StandardB2B = "STANDARD_B2B";
        public const string FullAll = "FULL_ALL";
        public const string PurchaseOnly = "PURCHASE_ONLY";
        public const string SoldOnly = "SOLD_ONLY";
        public const string ScoOnly = "SCO_ONLY";
        public const string Custom = "CUSTOM";

        public static GdtStreamSelection ToSelection(string? preset) =>
            preset?.Trim().ToUpperInvariant() switch
            {
                StandardB2B => new GdtStreamSelection
                {
                    PurchaseRegular = true, PurchaseSco = true, SoldRegular = true, SoldSco = false
                },
                FullAll => new GdtStreamSelection
                {
                    PurchaseRegular = true, PurchaseSco = true, SoldRegular = true, SoldSco = true
                },
                PurchaseOnly => new GdtStreamSelection
                {
                    PurchaseRegular = true, PurchaseSco = true, SoldRegular = false, SoldSco = false
                },
                SoldOnly => new GdtStreamSelection
                {
                    PurchaseRegular = false, PurchaseSco = false, SoldRegular = true, SoldSco = false
                },
                ScoOnly => new GdtStreamSelection
                {
                    PurchaseRegular = false, PurchaseSco = true, SoldRegular = false, SoldSco = true
                },
                _ => new GdtStreamSelection
                {
                    PurchaseRegular = true, PurchaseSco = true, SoldRegular = true, SoldSco = false
                }
            };

        public static string DetectPreset(bool purchaseRegular, bool purchaseSco, bool soldRegular, bool soldSco)
        {
            if (purchaseRegular && purchaseSco && soldRegular && !soldSco) return StandardB2B;
            if (purchaseRegular && purchaseSco && soldRegular && soldSco) return FullAll;
            if (purchaseRegular && purchaseSco && !soldRegular && !soldSco) return PurchaseOnly;
            if (!purchaseRegular && !purchaseSco && soldRegular && !soldSco) return SoldOnly;
            if (!purchaseRegular && purchaseSco && !soldRegular && soldSco) return ScoOnly;
            return Custom;
        }
    }

    public static class FdiSyncDepthConstants
    {
        public const string Full = "FULL";
        public const string HeaderOnly = "HEADER_ONLY";
        public const string StatusOnly = "STATUS_ONLY";

        public static string Normalize(string? value) =>
            value?.Trim().ToUpperInvariant() switch
            {
                HeaderOnly or "HEADER" => HeaderOnly,
                StatusOnly or "STATUS" => StatusOnly,
                _ => Full
            };
    }

    public sealed class GdtStreamSelection
    {
        public bool PurchaseRegular { get; set; } = true;
        public bool PurchaseSco { get; set; } = true;
        public bool SoldRegular { get; set; } = true;
        public bool SoldSco { get; set; } = true;
        public string SyncDepth { get; set; } = FdiSyncDepthConstants.Full;

        public bool HasAny => PurchaseRegular || PurchaseSco || SoldRegular || SoldSco;

        public List<string> EnabledStreams()
        {
            var list = new List<string>(4);
            if (PurchaseRegular) list.Add(FdiSyncStreamConstants.PurchaseRegular);
            if (PurchaseSco) list.Add(FdiSyncStreamConstants.PurchaseSco);
            if (SoldRegular) list.Add(FdiSyncStreamConstants.SoldRegular);
            if (SoldSco) list.Add(FdiSyncStreamConstants.SoldSco);
            return list;
        }

        public static GdtStreamSelection FromLegacyType(string? invoiceType, string? depth = null)
        {
            string norm = (invoiceType ?? "ALL").Trim().ToUpperInvariant();
            bool wantSold = norm is "ALL" or "SOLD" or "OUT";
            bool wantPurchase = norm is "ALL" or "PURCHASE" or "IN";
            if (!wantSold && !wantPurchase)
                throw new ArgumentException("Loại hóa đơn không hợp lệ.");

            return new GdtStreamSelection
            {
                PurchaseRegular = wantPurchase,
                PurchaseSco = wantPurchase,
                SoldRegular = wantSold,
                SoldSco = wantSold,
                SyncDepth = FdiSyncDepthConstants.Normalize(depth)
            };
        }

        public static GdtStreamSelection SingleStream(string stream, string depth = FdiSyncDepthConstants.Full)
        {
            string norm = FdiSyncStreamConstants.Normalize(stream);
            return new GdtStreamSelection
            {
                PurchaseRegular = norm == FdiSyncStreamConstants.PurchaseRegular,
                PurchaseSco = norm == FdiSyncStreamConstants.PurchaseSco,
                SoldRegular = norm == FdiSyncStreamConstants.SoldRegular,
                SoldSco = norm == FdiSyncStreamConstants.SoldSco,
                SyncDepth = FdiSyncDepthConstants.Normalize(depth)
            };
        }
    }

    public sealed class GdtStreamFetchOutcome
    {
        public string Stream { get; set; } = "";
        public bool Succeeded { get; set; }
        public bool IsAuthFailure { get; set; }
        public int FetchedCount { get; set; }
        public List<string> Warnings { get; set; } = new();
        public string? ErrorMessage { get; set; }
    }

    public sealed class GdtDetailedFetchResult
    {
        public List<FdiInvoiceEntity> Invoices { get; set; } = new();
        public List<string> Warnings { get; set; } = new();
        public List<GdtStreamFetchOutcome> StreamOutcomes { get; set; } = new();
        public int XmlFailures { get; set; }
        public int DetailFailures { get; set; }
        public bool AnyAuthFailure => StreamOutcomes.Any(x => x.IsAuthFailure);
    }

    public class SyncScheduleEntity
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string CompanyTaxCode { get; set; } = "";
        public string ScheduleName { get; set; } = "";
        public string TargetGroup { get; set; } = "ALL"; // ALL | INVOICE | TAX
        public bool Enabled { get; set; } = true;

        // Lịch hẹn giờ & Ngày chạy
        public string Frequency { get; set; } = "DAILY"; // DAILY | WEEKLY | TAX_SEASON_HYBRID | ONCE
        public List<string> TimeSlots { get; set; } = new() { "12:00", "17:30" };
        public List<int> DaysOfWeek { get; set; } = new() { 1, 2, 3, 4, 5 }; // 0=CN, 1=T2 .. 6=T7
        public bool CatchUpOnStartup { get; set; } = true;
        public bool AutoResumeOnLogin { get; set; } = true;
        public int OverlapDays { get; set; } = 15;
        public int ChunkDays { get; set; } = 7;

        // Kiểu chọn đồng bộ Hóa đơn (4 luồng độc lập + Preset + Độ sâu)
        public string InvoicePreset { get; set; } = FdiInvoicePresetConstants.StandardB2B;
        public bool PurchaseRegular { get; set; } = true;
        public bool PurchaseSco { get; set; } = true;
        public bool SoldRegular { get; set; } = true;
        public bool SoldSco { get; set; } = false;
        public string SyncDepth { get; set; } = FdiSyncDepthConstants.Full;
        public bool AutoVerifySuppliers { get; set; } = true;

        // Kiểu chọn đồng bộ Tờ khai & Giấy nộp tiền (DVC + TĐT)
        public bool TaxToKhaiDvc { get; set; } = true;
        public bool TaxToKhaiTdt { get; set; } = true;
        public bool TaxGiayNopTien { get; set; } = true;
        public bool TaxSeasonPeakDaily { get; set; } = true; // Cao điểm ngày 15-22 hàng tháng & 25-02 đầu quý

        // Khởi tạo lần đầu (Cold-Start Onboarding)
        public DateTime? AnchorFromDate { get; set; }
        public bool InitialSyncCompleted { get; set; }

        // Trạng thái vận hành, Phiên & Retry phân loại lỗi
        public string ConnectionState { get; set; } = "READY"; // READY | NEED_REAUTH
        public string LastRunStatus { get; set; } = "IDLE"; // IDLE | RUNNING | COMPLETED | PARTIAL | FAILED | NEED_REAUTH
        public DateTime? LastRunAt { get; set; }
        public string? LastError { get; set; }
        public int RetryCount { get; set; }
        public DateTime? NextRetryAt { get; set; }
        public DateTime? NextScheduledAt { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        public List<string> GetEnabledInvoiceStreams()
        {
            if (TargetGroup.Equals("TAX", StringComparison.OrdinalIgnoreCase)) return new();
            var list = new List<string>(4);
            if (PurchaseRegular) list.Add(FdiSyncStreamConstants.PurchaseRegular);
            if (PurchaseSco) list.Add(FdiSyncStreamConstants.PurchaseSco);
            if (SoldRegular) list.Add(FdiSyncStreamConstants.SoldRegular);
            if (SoldSco) list.Add(FdiSyncStreamConstants.SoldSco);
            return list;
        }

        public List<string> GetEnabledTaxStreams()
        {
            if (TargetGroup.Equals("INVOICE", StringComparison.OrdinalIgnoreCase)) return new();
            var list = new List<string>(3);
            if (TaxToKhaiDvc) list.Add(FdiSyncStreamConstants.ToKhaiDichVuCong);
            if (TaxToKhaiTdt) list.Add(FdiSyncStreamConstants.ToKhaiThueDienTu);
            if (TaxGiayNopTien) list.Add(FdiSyncStreamConstants.GiayNopTien);
            return list;
        }
    }

    public class SyncCoverageEntry
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string CompanyTaxCode { get; set; } = "";
        public string Stream { get; set; } = FdiSyncStreamConstants.PurchaseRegular;
        public DateTime DateFrom { get; set; }
        public DateTime DateTo { get; set; }
        public string SyncDepth { get; set; } = FdiSyncDepthConstants.Full;
        public string Status { get; set; } = "COMPLETED"; // COMPLETED | PARTIAL | FAILED
        public int FetchedCount { get; set; }
        public string? ErrorMessage { get; set; }
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    public sealed class StreamCoverageSummaryDto
    {
        public string Stream { get; set; } = "";
        public string StreamLabel { get; set; } = "";
        public bool Enabled { get; set; }
        public DateTime? ConfirmedWatermark { get; set; }
        public int MissingDaysCount { get; set; }
        public DateTime? PlannedFrom { get; set; }
        public DateTime? PlannedTo { get; set; }
        public string LastStatus { get; set; } = "NONE";
        public string? LastError { get; set; }
    }
}
