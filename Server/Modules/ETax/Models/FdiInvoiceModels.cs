using System;
using System.Collections.Generic;

namespace FdiEInvoice.Core.Models
{
    public class PostgresConfig
    {
        public string Host { get; set; } = "127.0.0.1";
        public int Port { get; set; } = 5432;
        public string Database { get; set; } = "amis_einvoice_fdi";
        public string Username { get; set; } = "postgres";
        public string Password { get; set; } = "";
    }

    public class CompanyAccountEntity
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string TaxCode { get; set; } = "";
        public string CompanyName { get; set; } = "";
        public string? GdtUsername { get; set; }
        public string? GdtPassword { get; set; }
        public string? TdtUsername { get; set; }
        public string? TdtPassword { get; set; }
        public string CompanyType { get; set; } = "DN"; // DN | CN
        public string? SavedToken { get; set; }
        public DateTime? TokenUpdatedAt { get; set; }
        public string? DefaultExportFolder { get; set; }
        public string DisplayLabel => string.IsNullOrWhiteSpace(CompanyName) ? TaxCode : $"{TaxCode} - {CompanyName}";
    }

    /// <summary>
    /// Ánh xạ 1-1 với bảng "Invoice" trong PostgreSQL của FDI Accounting & Tax Pro.
    /// </summary>
    public class FdiInvoiceEntity
    {
        public string Id { get; set; } = Guid.NewGuid().ToString();
        public string InvoiceType { get; set; } = "SOLD"; // SOLD | PURCHASE
        public string CompanyTaxCode { get; set; } = "";
        public string? GhiChu { get; set; }
        public int Khmshdon { get; set; } = 1;
        public string Khhdon { get; set; } = "";
        public int Shdon { get; set; }
        public DateTime? Tdlap { get; set; }
        public string? Nky { get; set; }
        public string? Mhdon { get; set; }
        public string? Dvtte { get; set; } = "VND";
        public double? Tgia { get; set; } = 1.0;

        // Bên bán (Raw)
        public string? Nbten { get; set; }
        public string? Nbmst { get; set; }
        public string? Nbdchi { get; set; }
        public string? Nbstkhoan { get; set; }
        public string? Nbtnhang { get; set; }
        public string? Nbsdthoai { get; set; }
        public string? Nbwebsite { get; set; }

        // Bên mua (Raw)
        public string? Nmten { get; set; }
        public string? Nmtnmua { get; set; }
        public string? Nmmst { get; set; }
        public string? Nmdchi { get; set; }
        public string? Nmstkhoan { get; set; }
        public string? Nmcmnd { get; set; }

        // Trạng thái TCT & Tiền
        public int Tthai { get; set; } = 1; // 1 Mới, 2 Thay thế, 3 Điều chỉnh, 4 Bị thay thế, 5 Bị điều chỉnh, 6 Bị hủy
        public int Ttxly { get; set; } = 5; // 5 Đã cấp mã, 8 Máy tính tiền
        public int? Tchat { get; set; }
        public int? Ladhddt { get; set; }
        public double? Tgtcthue { get; set; }
        public double? Tgtthue { get; set; }
        public double? Ttcktmai { get; set; }
        public double? Tgtphi { get; set; }
        public double? Tgtttbso { get; set; }
        public string? Tgtttbchu { get; set; }
        public string? Thttoan { get; set; }
        public string? Cqt { get; set; }

        // Hóa đơn liên quan
        public string? Khmshdgoc { get; set; }
        public string? Khhdgoc { get; set; }
        public int? Shdgoc { get; set; }
        public string? RelativeInvoiceGroupId { get; set; }
        public string? TraCuuUrl { get; set; }
        public string? TraCuuKey { get; set; }
        public string? Tvandnkntt { get; set; }
        public string? Ngcnhat { get; set; }
        public string? Cqtcks { get; set; }
        public List<FdiRelativeInvoiceRefDto> RelativeInvoices { get; set; } = new();

        // Hóa đơn gốc PDF của nhà cung cấp (lưu 3 lớp: DB metadata + Google Drive + tải on-demand)
        public string? OriginalPdfStatus { get; set; }
        public string? OriginalPdfProvider { get; set; }
        public string? OriginalPdfDriveFileId { get; set; }
        public string? OriginalPdfFileName { get; set; }
        public long? OriginalPdfSize { get; set; }
        public string? OriginalPdfError { get; set; }
        public DateTime? OriginalPdfUpdatedAt { get; set; }

        // Trạng thái file & Nghiệp vụ kế toán FDI
        public string? FileName { get; set; }
        public string? FolderUrl { get; set; }
        public string? TrangThaiHoatDongNNT { get; set; } = "";
        public bool IsTuChoiKeKhai { get; set; }
        public bool IsKhongDuDieuKienKhauTru { get; set; }
        public bool IsNotForDeclaration { get; set; }
        public bool IsErrorInvoice { get; set; }

        public DateTime? CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }

        public List<HdHhdVuEntity> Lines { get; set; } = new();
    }

    /// <summary>
    /// Ánh xạ 1-1 với bảng "HdHhdVu" trong PostgreSQL của FDI.
    /// </summary>
    public class HdHhdVuEntity
    {
        public string Id { get; set; } = Guid.NewGuid().ToString();
        public string InvoiceId { get; set; } = "";
        public int? Stt { get; set; }
        public int? Tchat { get; set; } = 1; // 1 HH/DV, 2 KM, 3 CK, 4 Ghi chú
        public string? Mhhdvu { get; set; } = "";
        public string? Ten { get; set; }
        public string? Dvtinh { get; set; }
        public double? Sluong { get; set; }
        public double? Dgia { get; set; }
        public double? Tlckhau { get; set; }
        public double? Stckhau { get; set; }
        public string? Ltsuat { get; set; }
        public double? Tsuat { get; set; }
        public double? Thtien { get; set; }
        public double? Tthue { get; set; }
        public string? Dvtte { get; set; }
        public double? Tgia { get; set; }
        public int? Sxep { get; set; }
        public List<FdiOtherFieldDto> Ttkhac { get; set; } = new();
        public List<FdiOtherFieldDto> Tthhdtrung { get; set; } = new();
    }

    public class FlatInvoiceLineDto
    {
        public string InvoiceId { get; set; } = "";
        public string InvoiceType { get; set; } = "SOLD";
        public int Khmshdon { get; set; }
        public string Khhdon { get; set; } = "";
        public int Shdon { get; set; }
        public DateTime? Tdlap { get; set; }
        public string? Nbmst { get; set; }
        public string? Nbten { get; set; }
        public string? Nmmst { get; set; }
        public string? Nmten { get; set; }
        public int? Stt { get; set; }
        public int? Tchat { get; set; }
        public string? Mhhdvu { get; set; }
        public string? Ten { get; set; }
        public string? Dvtinh { get; set; }
        public double? Sluong { get; set; }
        public double? Dgia { get; set; }
        public double? Thtien { get; set; }
        public string? Ltsuat { get; set; }
        public double? Tthue { get; set; }
    }

    public class NhaCungCapEntity
    {
        public string Id { get; set; } = Guid.NewGuid().ToString();
        public string Mst { get; set; } = "";
        public string? NewMst { get; set; }
        public string? Name { get; set; }
        public string? InternationalName { get; set; }
        public string? ShortName { get; set; }
        public string? Address { get; set; }
        public string? Status { get; set; } = "Chưa kiểm tra";
        public bool StatusChecked { get; set; }
        public int InvoiceCount { get; set; }
        public double TotalAmount { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    public class SyncHistoryEntity
    {
        public string Id { get; set; } = Guid.NewGuid().ToString();
        public DateTime DateFrom { get; set; }
        public DateTime DateTo { get; set; }
        public string CompanyTaxCode { get; set; } = "";
        public string Description { get; set; } = "";
        public int TotalDocument { get; set; }
        public int SyncedDocument { get; set; }
        public string Status { get; set; } = "COMPLETED"; // IN_PROGRESS | COMPLETED | ERROR
        public string DocumentTye { get; set; } = "PURCHASE_INVOICE"; // PURCHASE_INVOICE | SOLD_INVOICE
        public string Type { get; set; } = "HDDT"; // HDDT | TDT
        public DateTime? CreatedAt { get; set; }
    }

    public class InvoiceFilter
    {
        public string CompanyTaxCode { get; set; } = "";
        public string InvoiceType { get; set; } = "SOLD"; // SOLD | PURCHASE
        public string? PartnerMst { get; set; }
        public string? BuyerCccd { get; set; }
        public int? Tthai { get; set; }
        public int? Ttxly { get; set; }
        public int? Khmshdon { get; set; }
        public string? Khhdon { get; set; }
        public int? Shdon { get; set; }
        public bool? OnlyUyNhiem { get; set; }
        public DateTime? DateFrom { get; set; }
        public DateTime? DateTo { get; set; }
        public int Limit { get; set; } = 50;
        public int Offset { get; set; } = 0;
    }

    public class ParityDiffItem
    {
        public string InvoiceKey { get; set; } = "";
        public string Field { get; set; } = "";
        public string ExpectedFdi { get; set; } = "";
        public string ActualCSharp { get; set; } = "";
    }

    public class ParityReport
    {
        public string CompanyTaxCode { get; set; } = "";
        public int ExpectedCount { get; set; }
        public int ActualCount { get; set; }
        public int MatchedInvoices { get; set; }
        public List<ParityDiffItem> Differences { get; set; } = new();
        public bool IsFullParity => ExpectedCount == ActualCount && Differences.Count == 0;
        public DateTime GeneratedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// Cấu hình URL tra cứu hóa đơn gốc riêng theo MST người bán (tương tự "Cấu hình thông tin lấy hóa đơn gốc" của FDI).
    /// </summary>
    public class OriginalInvoiceSettingEntity
    {
        public string CompanyTaxCode { get; set; } = "";
        public string SellerTaxCode { get; set; } = "";
        public string? Provider { get; set; }
        public string LookupUrl { get; set; } = "";
        public DateTime? UpdatedAt { get; set; }
    }
}
