using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services
{
    public class TaxXmlParserService
    {
        public GiayNopTienXmlData? ParseGiayNopTienXml(string xml)
        {
            var doc = TryParseXml(xml);
            if (doc?.Root == null) return null;

            var ndungCtuNh = FindDescendant(doc.Root, "NDUNG_CTU_NH");
            if (ndungCtuNh == null) return null;

            var ndungCtu = FindChild(ndungCtuNh, "NDUNG_CTU");
            var hdr = FindChild(ndungCtu, "CHUNGTU_HDR");
            var ctiet = FindChild(ndungCtu, "CHUNGTU_CTIET");

            var result = new GiayNopTienXmlData
            {
                MaHieuCtu = Val(ndungCtuNh, "MAHIEU_CTU"),
                SoCtu = Val(ndungCtuNh, "SO_CTU"),
                ChungTuHdr = new GiayNopTienHeaderXml
                {
                    PbanTlieuXml = Val(hdr, "PBAN_TLIEU_XML"),
                    IdCtu = Val(hdr, "ID_CTU"),
                    SoGnt = Val(hdr, "SO_GNT"),
                    MaCtu = Val(hdr, "MA_CTU"),
                    HthucNop = Val(hdr, "HTHUC_NOP"),
                    MstNnop = Val(hdr, "MST_NNOP"),
                    TenNnop = Val(hdr, "TEN_NNOP"),
                    DiachiNnop = Val(hdr, "DIACHI_NNOP"),
                    MaCqt = Val(hdr, "MA_CQT"),
                    TenCqt = Val(hdr, "TEN_CQT"),
                    MaNhangNop = Val(hdr, "MA_NHANG_NOP"),
                    TenNhangNop = Val(hdr, "TEN_NHANG_NOP"),
                    StkNhangNop = Val(hdr, "STK_NHANG_NOP"),
                    MaCqthu = Val(hdr, "MA_CQTHU"),
                    TenCqthu = Val(hdr, "TEN_CQTHU"),
                    NgayLap = Val(hdr, "NGAY_LAP"),
                    TongTien = ParseDecimal(Val(hdr, "TONG_TIEN")),
                    MaNguyente = Val(hdr, "MA_NGUYENTE"),
                    MaThamchieu = Val(hdr, "MA_THAMCHIEU")
                }
            };

            if (ctiet != null)
            {
                foreach (var row in ctiet.Elements().Where(e => e.Name.LocalName.Equals("ROW_CTIET", StringComparison.OrdinalIgnoreCase)))
                {
                    result.RowCtiet.Add(new GiayNopTienDetailRowXml
                    {
                        IdCtuCtiet = Val(row, "ID_CTU_CTIET"),
                        IdCtu = Val(row, "ID_CTU"),
                        SoTkTbQd = Val(row, "SO_TK_TB_QD"),
                        NdungNop = Val(row, "NDUNG_NOP"),
                        MaTieuMuc = Val(row, "MA_NDKT"),
                        MaChuong = Val(row, "MA_CHUONG"),
                        KyThue = Val(row, "KY_THUE"),
                        TienPnop = ParseDecimal(Val(row, "TIEN_PNOP")),
                        GhiChu = Val(row, "GHI_CHU")
                    });
                }
            }

            return result;
        }

        public ToKhai01GtgtXmlData? Parse01GtgtXml(string xml, string? trangThai = null)
        {
            if (!TryExtractDeclarationCore(xml, trangThai, out var header, out var ctieu)) return null;

            var hdrNode = FindChild(ctieu, "Header");
            var muaVao = FindChild(ctieu, "GiaTriVaThueGTGTHHDVMuaVao");
            var nhapKhau = FindChild(ctieu, "HangHoaDichVuNhapKhau");
            var banRa = FindChild(ctieu, "HHDVBRaChiuThueGTGT");
            var ts5 = FindChild(ctieu, "HHDVBRaChiuTSuat5");
            var ts10 = FindChild(ctieu, "HHDVBRaChiuTSuat10");
            var tongBr = FindChild(ctieu, "TongDThuVaThueGTGTHHDVBRa");

            header.KyTinhThue = header.KieuKy + header.KyKKhai;

            var data = new ToKhai01GtgtXmlData
            {
                Header = header,
                TieuMucHachToan = Val(ctieu, "tieuMucHachToan")
            };

            data.ChiTieu["ct09"] = Val(hdrNode, "ct09");
            data.ChiTieu["ct10"] = Val(hdrNode, "ct10");
            data.ChiTieu["ct21"] = Val(ctieu, "ct21");
            data.ChiTieu["ct22"] = Val(ctieu, "ct22");
            data.ChiTieu["ct23"] = Val(muaVao, "ct23");
            data.ChiTieu["ct23a"] = Val(nhapKhau, "ct23a");
            data.ChiTieu["ct24"] = Val(muaVao, "ct24");
            data.ChiTieu["ct24a"] = Val(nhapKhau, "ct24a");
            data.ChiTieu["ct25"] = Val(ctieu, "ct25");
            data.ChiTieu["ct26"] = Val(ctieu, "ct26");
            data.ChiTieu["ct27"] = Val(banRa, "ct27");
            data.ChiTieu["ct28"] = Val(banRa, "ct28");
            data.ChiTieu["ct29"] = Val(ctieu, "ct29");
            data.ChiTieu["ct30"] = Val(ts5, "ct30");
            data.ChiTieu["ct31"] = Val(ts5, "ct31");
            data.ChiTieu["ct32"] = Val(ts10, "ct32");
            data.ChiTieu["ct32a"] = Val(ctieu, "ct32a");
            data.ChiTieu["ct33"] = Val(ts10, "ct33");
            data.ChiTieu["ct34"] = Val(tongBr, "ct34");
            data.ChiTieu["ct35"] = Val(tongBr, "ct35");
            data.ChiTieu["ct36"] = Val(ctieu, "ct36");
            data.ChiTieu["ct37"] = Val(ctieu, "ct37");
            data.ChiTieu["ct38"] = Val(ctieu, "ct38");
            data.ChiTieu["ct39a"] = Val(ctieu, "ct39a");
            data.ChiTieu["ct40"] = Val(ctieu, "ct40");
            data.ChiTieu["ct40a"] = Val(ctieu, "ct40a");
            data.ChiTieu["ct40b"] = Val(ctieu, "ct40b");
            data.ChiTieu["ct41"] = Val(ctieu, "ct41");
            data.ChiTieu["ct42"] = Val(ctieu, "ct42");
            data.ChiTieu["ct43"] = Val(ctieu, "ct43");

            return data;
        }

        public ToKhai03TndnXmlData? Parse03TndnXml(string xml, string? trangThai = null)
        {
            if (!TryExtractDeclarationCore(xml, trangThai, out var header, out var ctieu)) return null;
            header.KyTinhThue = header.KyKKhai;

            var keys = new[]
            {
                "ctA1", "ctB1", "ctB2", "ctB3", "ctB4", "ctB5", "ctB6", "ctB7", "ctB8", "ctB9", "ctB10", "ctB11", "ctB12",
                "ctB13", "ctB14", "ctB15", "ctC1", "ctC2", "ctC3", "ctC3a", "ctC3b", "ctC4", "ctC5", "ctC6", "ctC7", "ctC8",
                "ctC8a", "ctC9", "ctC10", "ctC11", "ctC12", "ctC13", "ctC14", "ctC15", "ctC16", "ctC17",
                "ctD1", "ctD2", "ctD3", "ctD4", "ctD5", "ctD6", "ctD7", "ctD8",
                "ctE", "ctE1", "ctE2", "ctE3", "ctE4", "ctE5", "ctE6",
                "ctG", "ctG1", "ctG2", "ctG3", "ctG4", "ctG5",
                "ctH1", "ctH2", "ctH3", "ctI", "ctI1", "ctI2"
            };

            var data = new ToKhai03TndnXmlData { Header = header };
            foreach (var k in keys) data.ChiTieu[k] = Val(ctieu, k);
            return data;
        }

        public ToKhai05KkTncnXmlData? Parse05KkTncnXml(string xml, string? trangThai = null)
        {
            if (!TryExtractDeclarationCore(xml, trangThai, out var header, out var ctieu)) return null;
            header.KyTinhThue = header.KieuKy + header.KyKKhai;

            var data = new ToKhai05KkTncnXmlData { Header = header };
            for (int i = 15; i <= 32; i++)
            {
                string key = $"ct{i}";
                data.ChiTieu[key] = Val(ctieu, key);
            }
            return data;
        }

        public ToKhai05QttTncnXmlData? Parse05QttTncnXml(string xml, string? trangThai = null, string? ngayLapFallback = null)
        {
            if (!TryExtractDeclarationCore(xml, trangThai, out var header, out var ctieu)) return null;
            header.KyTinhThue = header.KyKKhai;

            var nvuKt = FindChild(ctieu, "NVuKhauTruThue");
            var nvuQt = FindChild(ctieu, "NVuQToanThay");

            var data = new ToKhai05QttTncnXmlData
            {
                Header = header,
                NgayLapDisplay = !string.IsNullOrWhiteSpace(ngayLapFallback) ? ngayLapFallback : header.NgayLapTKhai
            };

            for (int i = 16; i <= 34; i++)
            {
                string k = $"ct{i}";
                data.NVuKhauTruThue[k] = Val(nvuKt, k);
            }
            for (int i = 35; i <= 41; i++)
            {
                string k = $"ct{i}";
                data.NVuQToanThay[k] = Val(nvuQt, k);
            }
            return data;
        }

        public static decimal ParseDecimal(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return 0m;
            string s = raw.Trim();
            if (decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var d)) return d;
            // Fallback for comma-separated Vietnamese numbers like "1,234,567" or "1.234.567"
            s = s.Replace(",", "");
            return decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out d) ? d : 0m;
        }

        private static bool TryExtractDeclarationCore(string xml, string? trangThai, out TaxDeclarationHeaderXml header, out XElement ctieu)
        {
            header = new TaxDeclarationHeaderXml();
            ctieu = new XElement("Empty");

            var doc = TryParseXml(xml);
            if (doc?.Root == null) return false;

            var hsKhaiThue = FindDescendant(doc.Root, "HSoKhaiThue");
            if (hsKhaiThue == null) return false;

            var ttinChung = FindChild(hsKhaiThue, "TTinChung");
            var ttinTk = FindChild(ttinChung, "TTinTKhaiThue");
            var tkhaiThue = FindChild(ttinTk, "TKhaiThue");
            var kyKk = FindChild(tkhaiThue, "KyKKhaiThue");
            var nnt = FindChild(ttinTk, "NNT");
            var ctNode = FindChild(hsKhaiThue, "CTieuTKhaiChinh");
            if (ctNode == null) return false;

            int.TryParse(Val(tkhaiThue, "soLan"), out int soLan);
            header = new TaxDeclarationHeaderXml
            {
                TenTKhai = Val(tkhaiThue, "tenTKhai"),
                MaTKhai = Val(tkhaiThue, "maTKhai"),
                KieuKy = Val(kyKk, "kieuKy"),
                KyKKhai = Val(kyKk, "kyKKhai"),
                SoLan = soLan,
                LanNop = soLan + 1,
                NgayLapTKhai = Val(tkhaiThue, "ngayLapTKhai"),
                NgayKy = Val(tkhaiThue, "ngayKy"),
                LoaiTKhai = Val(tkhaiThue, "loaiTKhai"),
                MstNnt = Val(nnt, "mst"),
                TenNnt = Val(nnt, "tenNNT"),
                TrangThai = trangThai ?? ""
            };
            ctieu = ctNode;
            return true;
        }

        private static XDocument? TryParseXml(string? xml)
        {
            if (string.IsNullOrWhiteSpace(xml)) return null;
            try
            {
                string trimmed = xml.TrimStart('\uFEFF', '\u200B', ' ', '\t', '\r', '\n');
                if (!trimmed.StartsWith("<", StringComparison.Ordinal)) return null;
                return XDocument.Parse(trimmed, LoadOptions.PreserveWhitespace);
            }
            catch
            {
                return null;
            }
        }

        private static XElement? FindDescendant(XElement? root, string localName) =>
            root?.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase));

        private static XElement? FindChild(XElement? parent, string localName) =>
            parent?.Elements().FirstOrDefault(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase));

        private static string Val(XElement? parent, string localName) =>
            FindChild(parent, localName)?.Value.Trim() ?? "";
    }
}
