using System;
using System.Collections.Generic;

namespace FdiEInvoice.Core.Models
{
    public static class ToKhaiSourceConstants
    {
        public const string DichVuCong = "DICH_VU_CONG";
        public const string ThueDienTu = "THUE_DIEN_TU";

        public static string Normalize(string? value) =>
            value?.Trim().ToUpperInvariant() switch
            {
                "THUE_DIEN_TU" or "TDT" or "TOKHAITHUETDT" or "TO_KHAI_THUE_TDT" => ThueDienTu,
                _ => DichVuCong
            };
    }

    public static class TaxSyncDocumentTypeConstants
    {
        public const string ToKhaiDichVuCong = "TO_KHAI_DICH_VU_CONG";
        public const string ToKhaiThueDienTu = "TO_KHAI_THUE_DIEN_TU";
        public const string GiayNopTien = "GIAY_NOP_TIEN";

        public static string Normalize(string? value) =>
            value?.Trim().ToUpperInvariant() switch
            {
                "TO_KHAI_THUE" or "TO_KHAI_DICH_VU_CONG" or "DICH_VU_CONG" or "TOKHAIDICHVUCONG" => ToKhaiDichVuCong,
                "TO_KHAI_THUE_TDT" or "TO_KHAI_THUE_DIEN_TU" or "THUE_DIEN_TU" or "TOKHAI" => ToKhaiThueDienTu,
                "GIAY_NOP_TIEN" or "GIAYNOPTIEN" or "GNT" => GiayNopTien,
                _ => throw new ArgumentException("Loại giấy tờ thuế điện tử không hợp lệ.")
            };

        public static string ToSyncHistoryDocumentType(string normalizedDocType) =>
            normalizedDocType == GiayNopTien ? "GIAY_NOP_TIEN" : "TO_KHAI";
    }

    public static class TaxPortalKindConstants
    {
        public const string DichVuCong = "DICH_VU_CONG";
        public const string ThueDienTu = "THUE_DIEN_TU";
        public const string CaNhan = "CA_NHAN";
    }

    /// <summary>
    /// Ánh xạ 1-1 với bảng "ToKhaiMain" trong PostgreSQL của FDI Accounting &amp; Tax Pro.
    /// </summary>
    public class ToKhaiMainEntity
    {
        public string Id { get; set; } = Guid.NewGuid().ToString();
        public string ToKhaiId { get; set; } = "";
        public string UserName { get; set; } = "";
        public string TenTTHC { get; set; } = "";
        public string MaGiaoDich { get; set; } = "";
        public string ToKhai { get; set; } = "";
        public string KyTinhThue { get; set; } = "";
        public string LoaiToKhai { get; set; } = "";
        public string LanNop { get; set; } = "";
        public string LanBoSung { get; set; } = "";
        public DateTime NgayNop { get; set; }
        public string NoiNop { get; set; } = "";
        public string TrangThai { get; set; } = "";
        public string FileUrl { get; set; } = "";
        public string Source { get; set; } = ToKhaiSourceConstants.DichVuCong; // DICH_VU_CONG | THUE_DIEN_TU

        public List<ThongBaoEntity> ThongBao { get; set; } = new();
        public List<ToKhaiAttachmentEntity> ToKhaiAttachments { get; set; } = new();
    }

    /// <summary>
    /// Ánh xạ 1-1 với bảng "ThongBao" trong PostgreSQL của FDI.
    /// </summary>
    public class ThongBaoEntity
    {
        public string Id { get; set; } = Guid.NewGuid().ToString();
        public string Stt { get; set; } = "";
        public string SoThongBao { get; set; } = "";
        public string TieuDe { get; set; } = "";
        public string NgayGui { get; set; } = "";
        public string NguoiGui { get; set; } = "";
        public string FileUrl { get; set; } = "";
        public string ToKhaiMainId { get; set; } = "";
    }

    /// <summary>
    /// Ánh xạ 1-1 với bảng "ToKhaiAttachment" trong PostgreSQL của FDI.
    /// </summary>
    public class ToKhaiAttachmentEntity
    {
        public string Id { get; set; } = Guid.NewGuid().ToString();
        public string FileUrl { get; set; } = "";
        public string MaTep { get; set; } = "";
        public string MaHso { get; set; } = "";
        public string TenTep { get; set; } = "";
        public string DinhDangTep { get; set; } = "";
        public string? NoiDungTep { get; set; }
        public string EcmId { get; set; } = "";
        public string ToKhaiMainId { get; set; } = "";
    }

    /// <summary>
    /// Ánh xạ 1-1 với bảng "GiayNopTien" trong PostgreSQL của FDI.
    /// </summary>
    public class GiayNopTienEntity
    {
        public string Id { get; set; } = Guid.NewGuid().ToString();
        public string UserName { get; set; } = "";
        public string MaGiaoDich { get; set; } = "";
        public string MaGiaoDichDs { get; set; } = "";
        public string LanNop { get; set; } = "";
        public string SoGnt { get; set; } = "";
        public string SoTien { get; set; } = "";
        public string LoaiTien { get; set; } = "";
        public string TrangThai { get; set; } = "";
        public string SoChungTu { get; set; } = "";
        public DateTime NgayLapGNT { get; set; }
        public string NgayGuiGNT { get; set; } = "";
        public string NgayNopThue { get; set; } = "";
        public string NgayNopDsChiTiet { get; set; } = "";
        public string HinhThucNop { get; set; } = "";
        public string NganHang { get; set; } = "";
        public string TaiKhoanNganHang { get; set; } = "";
        public string? CtuId { get; set; }
        public string FileUrl { get; set; } = "";
    }

    public class ToKhaiFilter
    {
        public string UserName { get; set; } = "";
        public string? Source { get; set; }
        public string? MaGiaoDich { get; set; }
        public string? ToKhai { get; set; }
        public string? KyTinhThue { get; set; }
        public string? LoaiToKhai { get; set; }
        public string? NoiNop { get; set; }
        public string? TrangThai { get; set; }
        public List<string> SearchToKhai { get; set; } = new();
        public List<string> SearchTrangThai { get; set; } = new();
        public DateTime? NgayNopFrom { get; set; }
        public DateTime? NgayNopTo { get; set; }
    }

    public class GiayNopTienFilter
    {
        public string UserName { get; set; } = "";
        public string? MaGiaoDich { get; set; }
        public string? SoChungTu { get; set; }
        public DateTime? NgayLapGNTFrom { get; set; }
        public DateTime? NgayLapGNTTo { get; set; }
    }

    public class TaxPortalCaptchaResult
    {
        public bool Success { get; set; }
        public string SessionId { get; set; } = "";
        public string Portal { get; set; } = "";
        public string CaptchaBase64 { get; set; } = "";
        public string Message { get; set; } = "";
    }

    public class TaxPortalLoginResult
    {
        public bool Success { get; set; }
        public string SessionId { get; set; } = "";
        public string Portal { get; set; } = "";
        public bool CaptchaWrong { get; set; }
        public bool ExpiredPassword { get; set; }
        public bool IsWafBlocked { get; set; }
        public string Message { get; set; } = "";
    }

    public class TaxSyncProgressInfo
    {
        public int TotalItems { get; set; }
        public int ProcessedItems { get; set; }
        public string Message { get; set; } = "";
    }

    public class TaxSyncResult
    {
        public bool Success { get; set; }
        public int Fetched { get; set; }
        public int Inserted { get; set; }
        public int Updated { get; set; }
        public List<string> Warnings { get; set; } = new();
        public string? ErrorMessage { get; set; }
    }

    // ==================== PARSED XML MODELS ====================

    public class GiayNopTienHeaderXml
    {
        public string PbanTlieuXml { get; set; } = "";
        public string IdCtu { get; set; } = "";
        public string SoGnt { get; set; } = "";
        public string MaCtu { get; set; } = "";
        public string HthucNop { get; set; } = "";
        public string MstNnop { get; set; } = "";
        public string TenNnop { get; set; } = "";
        public string DiachiNnop { get; set; } = "";
        public string MaCqt { get; set; } = "";
        public string TenCqt { get; set; } = "";
        public string MaNhangNop { get; set; } = "";
        public string TenNhangNop { get; set; } = "";
        public string StkNhangNop { get; set; } = "";
        public string MaCqthu { get; set; } = "";
        public string TenCqthu { get; set; } = "";
        public string NgayLap { get; set; } = "";
        public decimal TongTien { get; set; }
        public string MaNguyente { get; set; } = "";
        public string MaThamchieu { get; set; } = "";
    }

    public class GiayNopTienDetailRowXml
    {
        public string IdCtuCtiet { get; set; } = "";
        public string IdCtu { get; set; } = "";
        public string SoTkTbQd { get; set; } = "";
        public string NdungNop { get; set; } = "";
        public string MaTieuMuc { get; set; } = "";
        public string MaChuong { get; set; } = "";
        public string KyThue { get; set; } = "";
        public decimal TienPnop { get; set; }
        public string GhiChu { get; set; } = "";
    }

    public class GiayNopTienXmlData
    {
        public string MaHieuCtu { get; set; } = "";
        public string SoCtu { get; set; } = "";
        public GiayNopTienHeaderXml ChungTuHdr { get; set; } = new();
        public List<GiayNopTienDetailRowXml> RowCtiet { get; set; } = new();
    }

    public class ParsedGiayNopTienItem
    {
        public GiayNopTienEntity GiayNopTien { get; set; } = new();
        public GiayNopTienXmlData XmlData { get; set; } = new();
    }

    public class TaxDeclarationHeaderXml
    {
        public string TenTKhai { get; set; } = "";
        public string MaTKhai { get; set; } = "";
        public string KieuKy { get; set; } = "";
        public string KyKKhai { get; set; } = "";
        public string KyTinhThue { get; set; } = "";
        public int SoLan { get; set; }
        public int LanNop { get; set; }
        public string NgayLapTKhai { get; set; } = "";
        public string NgayKy { get; set; } = "";
        public string LoaiTKhai { get; set; } = "";
        public string MstNnt { get; set; } = "";
        public string TenNnt { get; set; } = "";
        public string TrangThai { get; set; } = "";
    }

    public class ToKhai01GtgtXmlData
    {
        public TaxDeclarationHeaderXml Header { get; set; } = new();
        public string TieuMucHachToan { get; set; } = "";
        public Dictionary<string, string> ChiTieu { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public class ToKhai03TndnXmlData
    {
        public TaxDeclarationHeaderXml Header { get; set; } = new();
        public Dictionary<string, string> ChiTieu { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public class ToKhai05KkTncnXmlData
    {
        public TaxDeclarationHeaderXml Header { get; set; } = new();
        public Dictionary<string, string> ChiTieu { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public class ToKhai05QttTncnXmlData
    {
        public TaxDeclarationHeaderXml Header { get; set; } = new();
        public string NgayLapDisplay { get; set; } = "";
        public Dictionary<string, string> NVuKhauTruThue { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> NVuQToanThay { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public class TaxReconciliationSummaryRow
    {
        public string TaxGroup { get; set; } = "";
        public string KyTinhThue { get; set; } = "";
        public decimal TaxPayableFromDeclaration { get; set; }
        public decimal TaxPaidFromGnt { get; set; }
        public decimal Difference => TaxPayableFromDeclaration - TaxPaidFromGnt;
        public string Status { get; set; } = "";
    }

    public class FdiTaxExportResult
    {
        public string CompanyDir { get; set; } = "";
        public string ExcelFile { get; set; } = "";
        public int CopiedToKhaiFiles { get; set; }
        public int CopiedGntFiles { get; set; }
        public int ToKhaiCount { get; set; }
        public int GiayNopTienCount { get; set; }
        public List<string> Warnings { get; set; } = new();
    }

    public class TaxParityDiffItem
    {
        public string RecordType { get; set; } = ""; // TO_KHAI | GIAY_NOP_TIEN
        public string RecordKey { get; set; } = "";
        public string Field { get; set; } = "";
        public string ExpectedFdi { get; set; } = "";
        public string ActualCSharp { get; set; } = "";
    }

    public class TaxParityReport
    {
        public string CompanyTaxCode { get; set; } = "";
        public int ExpectedToKhaiCount { get; set; }
        public int ActualToKhaiCount { get; set; }
        public int MatchedToKhaiCount { get; set; }
        public int ExpectedGntCount { get; set; }
        public int ActualGntCount { get; set; }
        public int MatchedGntCount { get; set; }
        public List<TaxParityDiffItem> Differences { get; set; } = new();
        public bool IsFullParity =>
            ExpectedToKhaiCount == ActualToKhaiCount &&
            ExpectedGntCount == ActualGntCount &&
            Differences.Count == 0;
        public DateTime GeneratedAt { get; set; } = DateTime.UtcNow;
    }
}
