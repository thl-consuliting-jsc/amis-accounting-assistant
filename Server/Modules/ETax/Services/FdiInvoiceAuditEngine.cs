using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services
{
    public static class FdiInvoiceAuditEngine
    {
        private static readonly TimeZoneInfo VietnamTz = ResolveVietnamTimeZone();

        private static TimeZoneInfo ResolveVietnamTimeZone()
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById("SE Asia Standard Time"); }
            catch
            {
                try { return TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh"); }
                catch { return TimeZoneInfo.CreateCustomTimeZone("VN", TimeSpan.FromHours(7), "VN", "VN"); }
            }
        }

        public static string SafeDate(DateTime? dt)
        {
            if (!dt.HasValue) return "";
            var local = dt.Value.Kind == DateTimeKind.Utc
                ? TimeZoneInfo.ConvertTimeFromUtc(dt.Value, VietnamTz)
                : dt.Value;
            return local.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        }

        public static string SafeDate(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt))
                return SafeDate(dt);
            return "";
        }

        public static string GetDvtt(FdiInvoiceDto inv)
        {
            if (!string.IsNullOrWhiteSpace(inv.Dvtte)) return inv.Dvtte;
            var f = inv.Cttkhac.FirstOrDefault(x => x.Ttruong == "CurrencyUnit");
            return f?.Dlieu ?? "";
        }

        public static double GetTgia(FdiInvoiceDto inv)
        {
            if (inv.Tgia.HasValue && inv.Tgia.Value > 0) return inv.Tgia.Value;
            var f = inv.Cttkhac.FirstOrDefault(x => x.Ttruong == "ExchangeRate");
            if (f != null && double.TryParse(f.Dlieu, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed) && parsed > 0)
                return parsed;
            return 1;
        }

        public static string GetSigningTime(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            try
            {
                using var doc = JsonDocument.Parse(raw);
                if (doc.RootElement.TryGetProperty("SigningTime", out var st))
                    return SafeDate(st.GetString());
            }
            catch
            {
                return SafeDate(raw);
            }
            return "";
        }

        public static string GetInvoiceStatusColor(int status) => status switch
        {
            4 => "FFC0C0C0", // REPLACED
            5 => "FFFFF2CC", // ADJUSTED
            6 => "FFFFC7CE", // CANCELED
            2 => "FFC5E0B4", // REPLACEMENT
            3 => "FFBDD7EE", // ADJUSTMENT
            _ => "FFFFFFFF"
        };

        public static string GetInvoiceStatusText(int status) => status switch
        {
            1 => "Hóa đơn mới",
            2 => "Hóa đơn thay thế",
            3 => "Hóa đơn điều chỉnh",
            4 => "Hóa đơn đã bị thay thế",
            5 => "Hóa đơn đã bị điều chỉnh",
            6 => "Hóa đơn đã bị hủy",
            _ => "Không xác định"
        };

        public static string GetInvoiceProcessingStatusText(int status) => status switch
        {
            0 => "Cục Thuế đã nhận",
            1 => "Đang tiến hành kiểm tra điều kiện cấp mã",
            2 => "CQT từ chối hóa đơn theo từng lần phát sinh",
            3 => "Hóa đơn đủ điều kiện cấp mã",
            4 => "Hóa đơn không đủ điều kiện cấp mã",
            5 => "Đã cấp mã hoá đơn",
            6 => "Cục Thuế đã nhận không mã",
            7 => "Đã kiểm tra định kỳ HĐĐT không có mã",
            8 => "Cục Thuế đã nhận hoá đơn có mã khởi tạo từ máy tính tiền",
            _ => "Không xác định"
        };

        public static string GetGoodsNatureText(int? tchat) => tchat switch
        {
            1 => "Hàng hoá/dịch vụ",
            2 => "Hàng khuyến mại, quảng cáo, hàng mẫu",
            3 => "Chiết khấu thương mại",
            4 => "Hàng hoá/dịch vụ không tính tiền",
            5 => "Hàng hoá đặc trưng",
            _ => ""
        };

        public static string NormalizeVietnamese(string? str)
        {
            if (string.IsNullOrWhiteSpace(str)) return "";
            string formD = str.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(formD.Length);
            foreach (char ch in formD)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                    sb.Append(ch);
            }
            string clean = sb.ToString()
                .Normalize(NormalizationForm.FormC)
                .Replace('đ', 'd')
                .Replace('Đ', 'd')
                .Trim();
            clean = Regex.Replace(clean, @"\s+", " ").ToUpperInvariant();
            return clean.EndsWith('.') ? clean[..^1] : clean;
        }

        public static bool CompareNames(string? name1, string? name2)
        {
            if (string.IsNullOrWhiteSpace(name1) || string.IsNullOrWhiteSpace(name2))
                return string.IsNullOrWhiteSpace(name1) && string.IsNullOrWhiteSpace(name2);
            return NormalizeVietnamese(name1) == NormalizeVietnamese(name2);
        }

        public static string GetMostCommonName(List<FdiInvoiceDto> invoices, string invoiceType)
        {
            if (invoices.Count == 0) return "";
            bool isSold = invoiceType.Equals("SOLD", StringComparison.OrdinalIgnoreCase);
            return invoices.Take(50)
                .Select(x => isSold ? x.Nbten : x.Nmten)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .GroupBy(x => x!)
                .OrderByDescending(g => g.Count())
                .Select(g => g.Key)
                .FirstOrDefault() ?? "";
        }

        public static List<InvoiceDetailLineViewDto> ConvertInvoicesToDetailRows(
            List<FdiInvoiceDto> listInvoiceDetail,
            string invoiceType,
            DateTime dateFrom,
            DateTime dateTo)
        {
            string normType = invoiceType.Trim().ToUpperInvariant();
            string mostCommonTen = GetMostCommonName(listInvoiceDetail, normType);
            var vnStartOfDay = dateFrom.Date;
            var vnEndOfDay = dateTo.Date.AddDays(1).AddMilliseconds(-1);

            var allRows = new List<InvoiceDetailLineViewDto>();

            foreach (var inv in listInvoiceDetail)
            {
                if (inv.Hdhhdvu.Count == 0) continue;

                double invTongTienThue = inv.Tgtthue ?? 0;
                double invTongThanhTienBangSo = inv.Tgtttbso ?? 0;

                bool isLechKy = false;
                bool isAutoFixVat = false;
                bool isErrorInvoice = false;
                bool isTaxReduction43 = false;
                bool isSkipCalculateTax = false;
                double tienPhiVND = 0;
                double checkTgtttbsoVND = 0;
                double checkSumTienThueVND = 0;
                double checkSumThanhTienVND = 0;
                var checkErrorMessage = new List<string>();

                var red43 = inv.Cttkhac.FirstOrDefault(x => x.Ttruong == "IsTaxReduction43");
                if (red43 != null && string.Equals(red43.Dlieu, "true", StringComparison.OrdinalIgnoreCase))
                    isTaxReduction43 = true;

                if (normType == "PURCHASE")
                {
                    if (string.IsNullOrWhiteSpace(inv.Nmdchi))
                    {
                        checkErrorMessage.Add("Thiếu địa chỉ người mua");
                        isErrorInvoice = true;
                    }
                    if (!string.IsNullOrWhiteSpace(mostCommonTen) && !CompareNames(inv.Nmten, mostCommonTen))
                    {
                        checkErrorMessage.Add("Sai tên người mua");
                        isErrorInvoice = true;
                    }
                }

                bool isAddToSumary = inv.Tthai is not (6 or 4);
                if (inv.Khmshdon == 6) isAddToSumary = false;

                if (isAddToSumary)
                {
                    if (inv.Tthai is 2 or 3)
                    {
                        var originalInvoice = OriginalRef(inv);
                        if (originalInvoice != null)
                        {
                            if (originalInvoice.Tdlap.HasValue && ToVnDate(originalInvoice.Tdlap.Value) < vnStartOfDay)
                            {
                                isAddToSumary = false;
                            }
                            else if (normType == "PURCHASE")
                            {
                                var origDetail = listInvoiceDetail.FirstOrDefault(x => x.Id == originalInvoice.Id);
                                if (origDetail != null && TryParseDate(origDetail.Nky, out var origNky) && ToVnDate(origNky) > vnEndOfDay)
                                {
                                    isAddToSumary = false;
                                    isLechKy = true;
                                }
                            }
                        }
                    }
                    else if (normType == "PURCHASE" && TryParseDate(inv.Nky, out var invNky) && ToVnDate(invNky) > vnEndOfDay)
                    {
                        isAddToSumary = false;
                        isLechKy = true;
                    }
                }

                if (inv.IsTuChoiKeKhai) isAddToSumary = false;

                bool isHadAnotherThue = inv.Hdhhdvu.All(xx => xx.Ttkhac.Any(x =>
                    x.Ttruong is "VATAmount" or "Vat amount" or "Tiền thuế dòng (Tiền thuế GTGT)" or "Tiền thuế"));

                var rowsForInv = new List<InvoiceDetailLineViewDto>();
                double fixVatTienThue = 0;
                double fixVatTienThueVND = 0;

                for (int index = 0; index < inv.Hdhhdvu.Count; index++)
                {
                    var item = inv.Hdhhdvu[index];
                    string ghiChu3 = "";

                    if (inv.Khmshdon == 2 && normType == "SOLD")
                        ghiChu3 = "Hóa đơn này được kê khai ở tờ khai hộ kinh doanh";
                    else if (inv.Khmshdon == 6)
                        ghiChu3 = "Đây là phiếu xuất kho kiêm vận chuyển nội bộ không phải hóa đơn";

                    object? tsuatObj = item.Tsuat;
                    double? numericRate = item.Tsuat;
                    if (!string.IsNullOrWhiteSpace(item.Ltsuat))
                    {
                        switch (item.Ltsuat.Trim().ToUpperInvariant())
                        {
                            case "0%": numericRate = 0; tsuatObj = 0.0; break;
                            case "5%": numericRate = 0.05; tsuatObj = 0.05; break;
                            case "8%": numericRate = 0.08; tsuatObj = 0.08; break;
                            case "10%": numericRate = 0.1; tsuatObj = 0.1; break;
                            case "KCT": tsuatObj = "KCT"; break;
                            case "KKKNT": tsuatObj = "KKKNT"; break;
                            case "KHAC": tsuatObj = "KHAC"; break;
                        }
                    }
                    else if (numericRate > 1)
                    {
                        numericRate /= 100;
                        tsuatObj = numericRate.Value;
                    }

                    double tienThue = 0;
                    if (inv.Hdhhdvu.Count == 1)
                    {
                        tienThue = item.Tchat == 3 ? -Math.Abs(invTongTienThue) : invTongTienThue;
                    }
                    else
                    {
                        if (isHadAnotherThue)
                        {
                            var oc = item.Ttkhac.FirstOrDefault(x => x.Ttruong == "VATAmountOC");
                            if (oc != null && double.TryParse(oc.Dlieu, NumberStyles.Any, CultureInfo.InvariantCulture, out double ocVal))
                            {
                                tienThue = ocVal;
                            }
                            else
                            {
                                var tt = item.Ttkhac.FirstOrDefault(x =>
                                    x.Ttruong is "VATAmount" or "Vat amount" or "Tiền thuế dòng (Tiền thuế GTGT)" or "Tiền thuế");
                                if (tt != null && double.TryParse(tt.Dlieu, NumberStyles.Any, CultureInfo.InvariantCulture, out double ttVal))
                                    tienThue = ttVal;
                            }
                        }

                        if (!isSkipCalculateTax && tienThue == 0)
                        {
                            tienThue = item.Tthue ?? 0;
                            if (tienThue == 0 && numericRate.HasValue)
                                tienThue = numericRate.Value * (item.Thtien - (item.Tlckhau ?? 0));
                        }

                        if (item.Tchat == 3) tienThue = -Math.Abs(tienThue);
                    }

                    if (index == 0 && Math.Abs(tienThue - invTongTienThue) < 0.0001)
                        isSkipCalculateTax = true;

                    string ghiChu = BuildRelativeRemark(inv, listInvoiceDetail, ref isErrorInvoice);

                    double thanhTien = item.Thtien;
                    if (item.Tchat == 3) thanhTien = -Math.Abs(item.Thtien);

                    double tgia = GetTgia(inv);
                    if (tgia <= 0) tgia = item.Tgia ?? 1;
                    if (tgia <= 0) tgia = 1;

                    double thanhTienVND;
                    if (inv.Khmshdon == 2 && isTaxReduction43)
                    {
                        var isDetail43 = item.Ttkhac.FirstOrDefault(x => x.Ttruong == "IsTaxReduction43Detail");
                        if (isDetail43 != null && string.Equals(isDetail43.Dlieu, "true", StringComparison.OrdinalIgnoreCase))
                        {
                            var amt43 = item.Ttkhac.FirstOrDefault(x => x.Ttruong == "TaxReduction43AmountOC");
                            if (amt43 != null && double.TryParse(amt43.Dlieu, NumberStyles.Any, CultureInfo.InvariantCulture, out double v43))
                                thanhTien = -v43;
                            else
                                thanhTien = 0;
                        }
                        else
                        {
                            var vatRed = item.Ttkhac.FirstOrDefault(x => x.Ttruong == "Tiền VAT được giảm");
                            if (vatRed != null)
                            {
                                double.TryParse(vatRed.Dlieu, NumberStyles.Any, CultureInfo.InvariantCulture, out double vr);
                                thanhTien -= Math.Abs(vr);
                                ghiChu3 = $"Tiền VAT được giảm: {vatRed.Dlieu}";
                            }
                        }
                    }

                    object tgtttbsoCell = "";
                    if (index == 0)
                    {
                        double totalVnd = Math.Round(invTongThanhTienBangSo * tgia);
                        tgtttbsoCell = totalVnd;
                        tienPhiVND = Math.Round((inv.Tgtphi ?? 0) * tgia);
                        var sct = inv.Ttttkhac.FirstOrDefault(x => x.Ttruong == "SCTAmount");
                        if (sct != null && double.TryParse(sct.Dlieu, NumberStyles.Any, CultureInfo.InvariantCulture, out double sctVal))
                            tienPhiVND += Math.Round(sctVal * tgia);
                        checkTgtttbsoVND = totalVnd;
                    }

                    double tienThueVND = Math.Round(tienThue * tgia);
                    thanhTienVND = Math.Round(thanhTien * tgia);

                    if (isLechKy || !isAddToSumary)
                    {
                        const string notDecl = "Hóa đơn này không được kê khai";
                        ghiChu3 = string.IsNullOrEmpty(ghiChu3) ? notDecl : $"{ghiChu3}\n{notDecl}";
                        if (!checkErrorMessage.Contains(notDecl))
                            checkErrorMessage.Add(ghiChu3);
                    }

                    checkSumThanhTienVND += tienThueVND + thanhTienVND;
                    if (index == inv.Hdhhdvu.Count - 1 && inv.Khmshdon != 6)
                    {
                        double actual = Math.Round(checkSumThanhTienVND + tienPhiVND);
                        double expected = Math.Round(checkTgtttbsoVND);
                        if (Math.Abs(actual - expected) > 100)
                        {
                            isErrorInvoice = true;
                            checkErrorMessage.Add("Tổng thành tiền không khớp với chi tiết");
                        }
                    }

                    checkSumTienThueVND += tienThueVND;

                    string bienSoXe =
                        item.Tthhdtrung.FirstOrDefault(x => x.Ttruong == "BKSPTVChuyen")?.Dlieu
                        ?? item.Tthhdtrung.FirstOrDefault(x => x.Ttruong == "bsoxe")?.Dlieu
                        ?? item.Ttkhac.FirstOrDefault(x => x.Ttruong == "bsoxe")?.Dlieu
                        ?? inv.Nbttkhac.FirstOrDefault(x => x.Ttruong == "SoPhuongTien")?.Dlieu
                        ?? "";

                    var rowDto = new InvoiceDetailLineViewDto
                    {
                        Id = item.Id,
                        InvoiceId = inv.Id,
                        Khmshdon = inv.Khmshdon,
                        Khhdon = inv.Khhdon,
                        Shdon = inv.Shdon,
                        Tdlap = SafeDate(inv.Tdlap),
                        Nky = SafeDate(inv.Nky),
                        Nbten = inv.Nbten ?? "",
                        Nbmst = inv.Nbmst ?? "",
                        Nbdchi = inv.Nbdchi ?? "",
                        Nmten = !string.IsNullOrWhiteSpace(inv.Nmten) ? inv.Nmten! : (inv.Nmtnmua ?? ""),
                        Nmmst = inv.Nmmst ?? "",
                        Nmcmnd = inv.Nmcmnd ?? "",
                        Nmdchi = inv.Nmdchi ?? "",
                        TenHangHoa = item.Ten ?? "",
                        Mhhdvu = item.Mhhdvu ?? "",
                        Dvtinh = item.Dvtinh ?? "",
                        Sluong = item.Sluong,
                        Dgia = item.Dgia,
                        Tlckhau = item.Tlckhau,
                        Tsuat = tsuatObj,
                        Ltsuat = item.Ltsuat,
                        ThanhTien = thanhTien,
                        TienThue = tienThue,
                        ThanhTienVND = thanhTienVND,
                        TienThueVND = tienThueVND,
                        Stckhau = item.Stckhau,
                        Ttcktmai = index == 0 ? (inv.Ttcktmai.HasValue ? inv.Ttcktmai.Value : "") : "",
                        TongTienPhi = index == 0 ? (tienPhiVND > 0 ? tienPhiVND : (inv.Tgtphi.HasValue ? inv.Tgtphi.Value : "")) : "",
                        Tgtttbso = index == 0 ? invTongThanhTienBangSo : "",
                        TgtttbsoVND = tgtttbsoCell,
                        ExportXmlStatus = inv.FileName ?? "",
                        GhiChu = ghiChu,
                        GhiChu3 = ghiChu3,
                        Gchu = inv.Gchu ?? "",
                        Thtttoan = inv.Thtttoan ?? "",
                        Tchat = item.Tchat,
                        TchatText = GetGoodsNatureText(item.Tchat),
                        Tthai = inv.Tthai,
                        TthaiText = GetInvoiceStatusText(inv.Tthai),
                        Ttxly = inv.Ttxly,
                        TtxlyText = GetInvoiceProcessingStatusText(inv.Ttxly),
                        BienSoXe = bienSoXe,
                        Nbwebsite = inv.Nbwebsite ?? "",
                        OriginalInvoiceUrl = inv.TraCuuUrl ?? "",
                        OriginalInvoiceSearchKey = inv.TraCuuKey ?? "",
                        Ngcnhat = inv.Ngcnhat ?? "",
                        Dvtt = GetDvtt(inv),
                        Tgia = tgia,
                        Mhdon = inv.Mhdon ?? "",
                        SignTime = GetSigningTime(inv.Cqtcks),
                        FileName = inv.FileName ?? "",
                        FolderUrl = inv.FolderUrl ?? "",
                        TrangThaiHoatDongNNT = inv.TrangThaiHoatDongNNT,
                        IsLechKy = isLechKy,
                        IsAddToSumary = isAddToSumary,
                        IsTuChoiKeKhai = inv.IsTuChoiKeKhai,
                        IsKhongDuDieuKienKhauTru = inv.IsKhongDuDieuKienKhauTru,
                        IsErrorInvoice = isErrorInvoice
                    };

                    if (isErrorInvoice && inv.Hdhhdvu.Count == index + 1)
                    {
                        isAutoFixVat = checkSumTienThueVND == 0 && invTongTienThue != 0;
                        double additionalTgtthue = Math.Round(invTongTienThue * tgia);
                        if (isAddToSumary && isAutoFixVat)
                        {
                            if (!(Math.Abs(Math.Round(checkSumThanhTienVND + tienPhiVND + additionalTgtthue) - Math.Round(checkTgtttbsoVND)) > 100))
                            {
                                checkErrorMessage = checkErrorMessage.Distinct()
                                    .Where(m => m != "Tổng thành tiền không khớp với chi tiết")
                                    .ToList();
                            }
                        }
                        if (isAutoFixVat)
                        {
                            fixVatTienThue = invTongTienThue;
                            fixVatTienThueVND = additionalTgtthue;
                        }
                    }

                    rowsForInv.Add(rowDto);
                }

                if (isAutoFixVat && rowsForInv.Count > 0)
                {
                    rowsForInv[0].TienThue = fixVatTienThue;
                    rowsForInv[0].TienThueVND = fixVatTienThueVND;
                }

                foreach (var r in rowsForInv)
                {
                    r.IsAutoFixVat = isAutoFixVat;
                    r.CheckErrorMessage = checkErrorMessage.Distinct().ToList();
                    var mergedNotes = new List<string>(checkErrorMessage);
                    if (!string.IsNullOrWhiteSpace(r.GhiChu3)) mergedNotes.Add(r.GhiChu3);
                    r.GhiChu3 = string.Join("\n", mergedNotes.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct());
                }

                allRows.AddRange(rowsForInv);
            }

            return allRows;
        }

        private static FdiRelativeInvoiceRefDto? OriginalRef(FdiInvoiceDto inv) => inv.Shdgoc.HasValue
            ? inv.RelativeInvoices.FirstOrDefault(x => x.Shdon == inv.Shdgoc.Value)
            : inv.RelativeInvoices.FirstOrDefault(x => x.Shdgoc == null);

        private static string BuildRelativeRemark(FdiInvoiceDto inv, List<FdiInvoiceDto> all, ref bool isErrorInvoice)
        {
            if (inv.RelativeInvoices.Count > 0)
            {
                var orig = OriginalRef(inv);
                switch (inv.Tthai)
                {
                    case 2:
                        if (orig == null || orig.Shdon == 0) { isErrorInvoice = true; return "Thay thế cho hóa đơn không tồn tại trên hệ thống"; }
                        return $"Thay thế cho hóa đơn {orig.Shdon} ngày {SafeDate(orig.Tdlap).Replace("/", "-")}";
                    case 3:
                        if (orig == null || orig.Shdon == 0) { isErrorInvoice = true; return "Điều chỉnh cho hóa đơn không tồn tại trên hệ thống"; }
                        return $"Điều chỉnh cho hóa đơn {orig.Shdon} ngày {SafeDate(orig.Tdlap).Replace("/", "-")}";
                    case 5:
                        var adjs = inv.RelativeInvoices.Where(x => x.Tthai == 3).ToList();
                        string label = adjs.Count > 1 ? "các hóa đơn" : "hóa đơn";
                        return $"Bị điều chỉnh bởi {label} {string.Join(", ", adjs.Select(x => $"{x.Shdon} ngày {SafeDate(x.Tdlap).Replace("/", "-")}"))}";
                    case 4:
                        var rep = inv.RelativeInvoices.FirstOrDefault(x => x.Tthai == 2);
                        if (rep == null || rep.Shdon == 0) { isErrorInvoice = true; return "Bị thay thế bởi hóa đơn không tồn tại trên hệ thống"; }
                        return $"Bị thay thế bởi hóa đơn {rep.Shdon} ngày {SafeDate(rep.Tdlap).Replace("/", "-")}";
                }
            }
            else if (inv.Shdgoc.HasValue)
            {
                var orig = all.FirstOrDefault(x => x != inv && FdiExportPreparation.RefersTo(inv, x));
                if (orig != null)
                {
                    if (inv.Tthai == 2) return $"Thay thế cho hóa đơn {orig.Shdon} ngày {SafeDate(orig.Tdlap).Replace("/", "-")}";
                    if (inv.Tthai == 3) return $"Điều chỉnh cho hóa đơn {orig.Shdon} ngày {SafeDate(orig.Tdlap).Replace("/", "-")}";
                }
            }
            return "";
        }

        private static DateTime ToVnDate(DateTime dt)
        {
            return dt.Kind == DateTimeKind.Utc
                ? TimeZoneInfo.ConvertTimeFromUtc(dt, VietnamTz)
                : dt;
        }

        private static bool TryParseDate(string? raw, out DateTime dt)
        {
            dt = default;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            return DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out dt);
        }
    }
}
