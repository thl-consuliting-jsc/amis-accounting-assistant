using System;
using System.Collections.Generic;

namespace FdiEInvoiceStandalone.Models
{
    public class AppStoreData
    {
        public List<CompanyAccount> Companies { get; set; } = new();
        public List<FdiInvoice> Invoices { get; set; } = new();
        public List<SupplierInfo> Suppliers { get; set; } = new();
        public List<SyncHistoryRecord> SyncHistories { get; set; } = new();
        public string AmisSqlConnectionString { get; set; } =
            "Data Source=103.107.183.86,1234;Initial Catalog=HUNG_DB2;User ID=sa;Password=amaTECH2026@;TrustServerCertificate=True;Command Timeout=60;";
    }

    public class CompanyAccount
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string TaxCode { get; set; } = "";
        public string CompanyName { get; set; } = "";
        public string? GdtUsername { get; set; }
        public string? GdtPassword { get; set; }
        public string? SavedToken { get; set; }
        public DateTime? TokenUpdatedAt { get; set; }
        public string? DefaultExportFolder { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// Mô hình hóa đơn chuẩn FDI: lưu raw đầy đủ cả 2 phía người bán (Nb*) và người mua (Nm*),
    /// tách riêng ký hiệu mẫu số (Khmshdon), ký hiệu hóa đơn (Khhdon), số hóa đơn (Shdon).
    /// </summary>
    public class FdiInvoice
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string CompanyTaxCode { get; set; } = "";
        public string InvoiceType { get; set; } = "SOLD"; // SOLD | PURCHASE
        public string? GdtId { get; set; }

        public string Khmshdon { get; set; } = "1";
        public string Khhdon { get; set; } = "";
        public string Shdon { get; set; } = "";
        public DateTime Tdlap { get; set; }
        public DateTime? Nky { get; set; }
        public string? Mhdon { get; set; }
        public string? Cqt { get; set; }
        public string? Thttoan { get; set; }
        public string Dvtte { get; set; } = "VND";
        public decimal Tgia { get; set; } = 1m;

        // Raw Người bán
        public string Nbmst { get; set; } = "";
        public string Nbten { get; set; } = "";
        public string? Nbdchi { get; set; }
        public string? Nbstkhoan { get; set; }
        public string? Nbtnhang { get; set; }
        public string? Nbsdthoai { get; set; }
        public string? Nbwebsite { get; set; }

        // Raw Người mua
        public string? Nmmst { get; set; }
        public string? Nmcmnd { get; set; }
        public string? Nmten { get; set; }
        public string? Nmtnmua { get; set; }
        public string? Nmdchi { get; set; }
        public string? Nmstkhoan { get; set; }

        // Tổng tiền
        public decimal Tgtcthue { get; set; }
        public decimal Tgtthue { get; set; }
        public decimal Ttcktmai { get; set; }
        public decimal Tgtphi { get; set; }
        public decimal Tgtttbso { get; set; }
        public string? Tgtttbchu { get; set; }

        // Trạng thái chuẩn TCT & FDI
        public int Tthai { get; set; } = 1; // 1 Mới, 2 Thay thế, 3 Điều chỉnh, 4 Bị thay thế, 5 Bị điều chỉnh, 6 Bị hủy
        public int Ttxly { get; set; } = 5; // 5 Đã cấp mã, 8 Máy tính tiền...
        public int? Tchat { get; set; }
        public int? Ladhddt { get; set; }
        public bool IsUyNhiem { get; set; }

        // Liên kết hóa đơn gốc (Thay thế / Điều chỉnh)
        public string? Khmshdgoc { get; set; }
        public string? Khhdgoc { get; set; }
        public string? Shdgoc { get; set; }
        public string? RelativeGroupId { get; set; }

        // Cờ nghiệp vụ kế toán FDI
        public bool IsNotForDeclaration { get; set; }
        public bool IsTuChoiKeKhai { get; set; }
        public bool IsKhongDuDieuKienKhauTru { get; set; }
        public bool IsErrorInvoice { get; set; }
        public string? TrangThaiHoatDongNNT { get; set; }
        public string? GhiChu { get; set; }

        // Lưu trữ file gốc
        public string? XmlFilePath { get; set; }
        public string? HtmlFilePath { get; set; }
        public string? PdfFilePath { get; set; }
        public string Source { get; set; } = "GDT_PORTAL"; // GDT_PORTAL | XML_IMPORT

        public List<FdiInvoiceLine> Lines { get; set; } = new();

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    public class FdiInvoiceLine
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public int Stt { get; set; } = 1;
        public int Tchat { get; set; } = 1; // 1 HH/DV, 2 KM, 3 CK, 4 Ghi chú
        public string? Mhhdvu { get; set; }
        public string Ten { get; set; } = "";
        public string? Dvtinh { get; set; }
        public decimal Sluong { get; set; }
        public decimal Dgia { get; set; }
        public decimal Tlckhau { get; set; }
        public decimal Stckhau { get; set; }
        public string Ltsuat { get; set; } = "10%";
        public decimal Tsuat { get; set; } = 10m;
        public decimal Thtien { get; set; }
        public decimal Tthue { get; set; }
        public decimal TotalAmount => Thtien + Tthue;
    }

    public class SupplierInfo
    {
        public string CompanyTaxCode { get; set; } = "";
        public string Mst { get; set; } = "";
        public string? NewMst { get; set; }
        public string? Name { get; set; }
        public string? Address { get; set; }
        public string Status { get; set; } = "Chưa kiểm tra";
        public bool StatusChecked { get; set; }
        public bool IsRisky { get; set; }
        public int InvoiceCount { get; set; }
        public decimal TotalAmount { get; set; }
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    public class SyncHistoryRecord
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string CompanyTaxCode { get; set; } = "";
        public string SourceType { get; set; } = "HDDT"; // HDDT | XML_IMPORT
        public string DocumentType { get; set; } = "ALL"; // ALL | SOLD | PURCHASE
        public DateTime? DateFrom { get; set; }
        public DateTime? DateTo { get; set; }
        public int TotalDocument { get; set; }
        public int SyncedDocument { get; set; }
        public string Status { get; set; } = "COMPLETED"; // COMPLETED | ERROR
        public string Description { get; set; } = "";
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    public class InvoiceFilterQuery
    {
        public string CompanyTaxCode { get; set; } = "";
        public string InvoiceType { get; set; } = "SOLD"; // SOLD | PURCHASE
        public string? PartnerMst { get; set; }
        public string? BuyerCccd { get; set; }
        public int? Tthai { get; set; }
        public int? Ttxly { get; set; }
        public string? Khmshdon { get; set; }
        public string? Khhdon { get; set; }
        public string? Shdon { get; set; }
        public bool? OnlyUyNhiem { get; set; }
        public DateTime? DateFrom { get; set; }
        public DateTime? DateTo { get; set; }
        public string? SearchText { get; set; }
    }

    public class GdtCaptchaResponse
    {
        public bool Success { get; set; }
        public string? Key { get; set; }
        public string? SvgContent { get; set; }
        public string? Message { get; set; }
    }

    public class GdtLoginPayload
    {
        public string CompanyTaxCode { get; set; } = "";
        public string Username { get; set; } = "";
        public string Password { get; set; } = "";
        public string CaptchaKey { get; set; } = "";
        public string CaptchaValue { get; set; } = "";
    }

    public class GdtSyncPayload
    {
        public string CompanyTaxCode { get; set; } = "";
        public string Token { get; set; } = "";
        public string InvoiceType { get; set; } = "ALL"; // ALL | SOLD | PURCHASE
        public DateTime DateFrom { get; set; }
        public DateTime DateTo { get; set; }
        public bool IncludeLineDetails { get; set; } = true;
        public bool DownloadXml { get; set; } = true;
    }

    public class ExportPackagePayload
    {
        public string CompanyTaxCode { get; set; } = "";
        public string InvoiceType { get; set; } = "ALL"; // ALL | SOLD | PURCHASE
        public DateTime? DateFrom { get; set; }
        public DateTime? DateTo { get; set; }
        public bool IncludeHtml { get; set; } = true;
        public bool IncludeXml { get; set; } = true;
        public bool IncludePdf { get; set; } = true;
        public string? OutputFolder { get; set; }
    }

    public class UpdateFlagsPayload
    {
        public bool? IsTuChoiKeKhai { get; set; }
        public bool? IsKhongDuDieuKienKhauTru { get; set; }
        public bool? IsNotForDeclaration { get; set; }
        public string? GhiChu { get; set; }
    }
}
