using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace FdiEInvoice.Core.Models
{
    public class FdiOtherFieldDto
    {
        [JsonPropertyName("ttruong")]
        public string? Ttruong { get; set; }

        [JsonPropertyName("kdlieu")]
        public string? Kdlieu { get; set; }

        [JsonPropertyName("dlieu")]
        public string? Dlieu { get; set; }
    }

    public class FdiRelativeInvoiceRefDto
    {
        public string Id { get; set; } = "";
        public int Shdon { get; set; }
        public int? Shdgoc { get; set; }
        public DateTime? Tdlap { get; set; }
        public int Tthai { get; set; }
    }

    public class FdiInvoiceItemDto
    {
        public string Id { get; set; } = "";
        public string InvoiceId { get; set; } = "";
        public int? Stt { get; set; }
        public int? Sxep { get; set; }
        public int? Tchat { get; set; } = 1; // 1: HH/DV, 2: KM, 3: CKTM, 4: Khong tinh tien, 5: Dac trung
        public string? Mhhdvu { get; set; }
        public string? Ten { get; set; }
        public string? Dvtinh { get; set; }
        public double? Sluong { get; set; }
        public double? Dgia { get; set; }
        public double? Tlckhau { get; set; }
        public double? Stckhau { get; set; }
        public double? Tsuat { get; set; }
        public string? Ltsuat { get; set; }
        public double Thtien { get; set; }
        public double? Tthue { get; set; }
        public double? Tgia { get; set; }
        public string? Dvtte { get; set; }
        public List<FdiOtherFieldDto> Ttkhac { get; set; } = new();
        public List<FdiOtherFieldDto> Tthhdtrung { get; set; } = new();
    }

    public class FdiInvoiceDto
    {
        public string Id { get; set; } = "";
        public string CompanyTaxCode { get; set; } = "";
        public string InvoiceType { get; set; } = "PURCHASE"; // PURCHASE | SOLD
        public int Khmshdon { get; set; } = 1;
        public string Khhdon { get; set; } = "";
        public int Shdon { get; set; }
        public DateTime? Tdlap { get; set; }
        public DateTime? CreatedAt { get; set; }
        public string? Nky { get; set; }
        public string? Mhdon { get; set; }
        public string? Cqtcks { get; set; }
        public string? Dvtte { get; set; }
        public double? Tgia { get; set; }

        public string? Nbten { get; set; }
        public string? Nbmst { get; set; }
        public string? Nbdchi { get; set; }
        public string? Nbwebsite { get; set; }
        public string? Nbsdthoai { get; set; }
        public string? Nbstkhoan { get; set; }
        public string? Nbtnhang { get; set; }

        public string? Nmten { get; set; }
        public string? Nmtnmua { get; set; }
        public string? Nmmst { get; set; }
        public string? Nmdchi { get; set; }
        public string? Nmcmnd { get; set; }
        public string? Nmstkhoan { get; set; }

        public int Tthai { get; set; } = 1; // 1: Moi, 2: Thay the, 3: Dieu chinh, 4: Bi thay the, 5: Bi dieu chinh, 6: Bi huy
        public int Ttxly { get; set; } = 5;
        public string? TraCuuUrl { get; set; }
        public string? TraCuuKey { get; set; }
        public string? Ngcnhat { get; set; }
        public string? Gchu { get; set; }
        public string? Thtttoan { get; set; }

        public double? Tgtcthue { get; set; }
        public double? Tgtthue { get; set; }
        public double? Ttcktmai { get; set; }
        public double? Tgtphi { get; set; }
        public double? Tgtttbso { get; set; }
        public string? Tgtttbchu { get; set; }

        public int? Shdgoc { get; set; }
        public string? Khmshdgoc { get; set; }
        public string? Khhdgoc { get; set; }
        public string? RelativeInvoiceGroupId { get; set; }

        public string? FileName { get; set; }
        public string? FolderUrl { get; set; }
        public string? SourceXmlPath { get; set; }
        public string? TrangThaiHoatDongNNT { get; set; }

        public bool IsTuChoiKeKhai { get; set; }
        public bool IsKhongDuDieuKienKhauTru { get; set; }
        public bool IsNotForDeclaration { get; set; }
        public bool IsErrorInvoice { get; set; }

        public List<FdiInvoiceItemDto> Hdhhdvu { get; set; } = new();
        public List<FdiRelativeInvoiceRefDto> RelativeInvoices { get; set; } = new();
        public List<FdiOtherFieldDto> Cttkhac { get; set; } = new();
        public List<FdiOtherFieldDto> Ttttkhac { get; set; } = new();
        public List<FdiOtherFieldDto> Nbttkhac { get; set; } = new();
    }

    public class InvoiceDetailLineViewDto
    {
        public string Id { get; set; } = "";
        public string InvoiceId { get; set; } = "";
        public int Khmshdon { get; set; }
        public string Khhdon { get; set; } = "";
        public int Shdon { get; set; }
        public string Tdlap { get; set; } = "";
        public string Nky { get; set; } = "";
        public string Nbten { get; set; } = "";
        public string Nbmst { get; set; } = "";
        public string Nbdchi { get; set; } = "";
        public string Nmten { get; set; } = "";
        public string Nmmst { get; set; } = "";
        public string Nmcmnd { get; set; } = "";
        public string Nmdchi { get; set; } = "";
        public string TenHangHoa { get; set; } = "";
        public string Mhhdvu { get; set; } = "";
        public string Dvtinh { get; set; } = "";
        public double? Sluong { get; set; }
        public double? Dgia { get; set; }
        public double? Tlckhau { get; set; }
        public object? Tsuat { get; set; }
        public string? Ltsuat { get; set; }
        public double ThanhTien { get; set; }
        public double TienThue { get; set; }
        public double ThanhTienVND { get; set; }
        public double TienThueVND { get; set; }
        public double? Stckhau { get; set; }
        public object? Ttcktmai { get; set; }
        public object? TongTienPhi { get; set; }
        public object? Tgtttbso { get; set; }
        public object? TgtttbsoVND { get; set; }
        public string ExportXmlStatus { get; set; } = "";
        public string GhiChu { get; set; } = "";
        public string GhiChu3 { get; set; } = "";
        public string Gchu { get; set; } = "";
        public string Thtttoan { get; set; } = "";
        public int? Tchat { get; set; }
        public string TchatText { get; set; } = "";
        public int Tthai { get; set; }
        public string TthaiText { get; set; } = "";
        public int Ttxly { get; set; }
        public string TtxlyText { get; set; } = "";
        public string BienSoXe { get; set; } = "";
        public string Nbwebsite { get; set; } = "";
        public string OriginalInvoiceUrl { get; set; } = "";
        public string OriginalInvoiceSearchKey { get; set; } = "";
        public string Ngcnhat { get; set; } = "";
        public string Dvtt { get; set; } = "";
        public double Tgia { get; set; }
        public string Mhdon { get; set; } = "";
        public string SignTime { get; set; } = "";
        public string FileName { get; set; } = "";
        public string FolderUrl { get; set; } = "";
        public string? TrangThaiHoatDongNNT { get; set; }
        public bool IsLechKy { get; set; }
        public bool IsAddToSumary { get; set; }
        public bool IsTuChoiKeKhai { get; set; }
        public bool IsKhongDuDieuKienKhauTru { get; set; }
        public bool IsErrorInvoice { get; set; }
        public List<string> CheckErrorMessage { get; set; } = new();
        public bool IsAutoFixVat { get; set; }
    }

    public sealed record InvoiceAssetSummary(string Format, int Expected, int Included)
    {
        public int Missing => Math.Max(0, Expected - Included);
    }

    public class ExportPipelineResult
    {
        public string CompanyDir { get; set; } = "";
        public List<string> ExcelFiles { get; set; } = new();
        public int CopiedAssetCount { get; set; }
        public int PdfCount { get; set; }
        public List<string> MergedPdfs { get; set; } = new();
        public List<InvoiceAssetSummary> Assets { get; } = new();
        public List<string> Warnings { get; set; } = new();
    }

    public static class FdiInvoiceMappingExtensions
    {
        public static FdiInvoiceDto ToDto(this FdiInvoiceEntity e)
        {
            return new FdiInvoiceDto
            {
                Id = e.Id,
                CompanyTaxCode = e.CompanyTaxCode,
                InvoiceType = e.InvoiceType,
                Khmshdon = e.Khmshdon,
                Khhdon = e.Khhdon,
                Shdon = e.Shdon,
                Tdlap = e.Tdlap,
                CreatedAt = e.CreatedAt,
                Nky = e.Nky,
                Mhdon = e.Mhdon,
                Dvtte = e.Dvtte,
                Tgia = e.Tgia,
                Nbten = e.Nbten,
                Nbmst = e.Nbmst,
                Nbdchi = e.Nbdchi,
                Nbwebsite = e.Nbwebsite,
                Nbsdthoai = e.Nbsdthoai,
                Nbstkhoan = e.Nbstkhoan,
                Nbtnhang = e.Nbtnhang,
                Nmten = e.Nmten,
                Nmtnmua = e.Nmtnmua,
                Nmmst = e.Nmmst,
                Nmdchi = e.Nmdchi,
                Nmcmnd = e.Nmcmnd,
                Nmstkhoan = e.Nmstkhoan,
                Tthai = e.Tthai,
                Ttxly = e.Ttxly,
                Tgtcthue = e.Tgtcthue,
                Tgtthue = e.Tgtthue,
                Ttcktmai = e.Ttcktmai,
                Tgtphi = e.Tgtphi,
                Tgtttbso = e.Tgtttbso,
                Tgtttbchu = e.Tgtttbchu,
                Shdgoc = e.Shdgoc,
                Khmshdgoc = e.Khmshdgoc,
                Khhdgoc = e.Khhdgoc,
                RelativeInvoiceGroupId = e.RelativeInvoiceGroupId,
                TraCuuUrl = e.TraCuuUrl,
                TraCuuKey = e.TraCuuKey,
                Ngcnhat = e.Ngcnhat,
                Cqtcks = e.Cqtcks,
                Thtttoan = e.Thttoan,
                FileName = e.FileName,
                FolderUrl = e.FolderUrl,
                TrangThaiHoatDongNNT = e.TrangThaiHoatDongNNT,
                IsTuChoiKeKhai = e.IsTuChoiKeKhai,
                IsKhongDuDieuKienKhauTru = e.IsKhongDuDieuKienKhauTru,
                IsNotForDeclaration = e.IsNotForDeclaration,
                IsErrorInvoice = e.IsErrorInvoice,
                RelativeInvoices = e.RelativeInvoices ?? new(),
                Hdhhdvu = (e.Lines ?? new()).Select(l => new FdiInvoiceItemDto
                {
                    Id = l.Id,
                    InvoiceId = l.InvoiceId,
                    Stt = l.Stt,
                    Sxep = l.Sxep,
                    Tchat = l.Tchat ?? 1,
                    Mhhdvu = l.Mhhdvu,
                    Ten = l.Ten,
                    Dvtinh = l.Dvtinh,
                    Sluong = l.Sluong,
                    Dgia = l.Dgia,
                    Tlckhau = l.Tlckhau,
                    Stckhau = l.Stckhau,
                    Tsuat = l.Tsuat,
                    Ltsuat = l.Ltsuat,
                    Thtien = l.Thtien ?? 0,
                    Tthue = l.Tthue,
                    Tgia = l.Tgia,
                    Dvtte = l.Dvtte,
                    Ttkhac = l.Ttkhac ?? new(),
                    Tthhdtrung = l.Tthhdtrung ?? new()
                }).ToList()
            };
        }
    }
}
