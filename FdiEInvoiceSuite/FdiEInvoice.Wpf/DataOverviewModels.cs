using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;

namespace FdiEInvoice.Wpf
{
    public sealed class WpfCompanyOverviewRow
    {
        public CompanyAccountEntity Company { get; init; } = new();
        public CompanyDataOverviewDto Raw { get; init; } = new();

        public string TaxCode => Company.TaxCode;
        public string CompanyName => Company.DisplayName;
        public string CompanyDisplay => Company.DisplayLabel;

        // Trạng thái tài khoản
        public bool HasGdtAccount { get; init; }
        public bool HasGdtToken { get; init; }
        public bool HasTaxAccount { get; init; }

        public string AccountBadgeText { get; init; } = "";
        public Brush AccountBadgeBg { get; init; } = Brushes.LightGray;
        public Brush AccountBadgeFg { get; init; } = Brushes.Black;

        // Khối lượng Hóa đơn & Thuế
        public int TotalInvoices => Raw.TotalInvoiceCount;
        public string SoldSummaryPrimary { get; init; } = "";
        public string SoldSummarySub { get; init; } = "";
        public string PurchaseSummaryPrimary { get; init; } = "";
        public string PurchaseSummarySub { get; init; } = "";

        public string XmlQualityText { get; init; } = "";
        public Brush XmlQualityBg { get; init; } = Brushes.LightGray;
        public Brush XmlQualityFg { get; init; } = Brushes.Black;

        public string TaxSummaryPrimary { get; init; } = "";
        public string TaxSummarySub { get; init; } = "";

        public string MonthCoverageText { get; init; } = "";
        public double MonthCoveragePercent { get; init; }
        public Brush MonthCoverageBrush { get; init; } = Brushes.DodgerBlue;

        // Chẩn đoán thiếu gì
        public string HealthCategory { get; init; } = "OK"; // OK | MISSING_DATA | MISSING_ACCOUNT
        public int IssueCount { get; init; }
        public string MissingSummaryText { get; init; } = "";
        public Brush MissingSummaryFg { get; init; } = Brushes.Black;
        public string HealthBadgeText { get; init; } = "";
        public Brush HealthBadgeBg { get; init; } = Brushes.LightGray;
        public Brush HealthBadgeFg { get; init; } = Brushes.Black;

        public DateTime? SuggestedSyncFrom { get; init; }
        public DateTime? SuggestedSyncTo { get; init; }
    }

    public sealed class WpfMonthCoverageTile
    {
        public int Year { get; init; }
        public int Month { get; init; }
        public string MonthTitle => $"Tháng {Month:D2}/{Year}";
        public DateTime MonthStart => new(Year, Month, 1);
        public DateTime MonthEnd
        {
            get
            {
                DateTime last = new(Year, Month, DateTime.DaysInMonth(Year, Month));
                return last > DateTime.Today ? DateTime.Today : last;
            }
        }

        public bool IsFutureMonth { get; init; }
        public string StatusBadgeText { get; init; } = "";
        public Brush StatusBadgeBg { get; init; } = Brushes.LightGray;
        public Brush StatusBadgeFg { get; init; } = Brushes.Black;
        public Brush BorderBrush { get; init; } = Brushes.LightGray;
        public Brush TileBackground { get; init; } = Brushes.White;
        public double TileOpacity => IsFutureMonth ? 0.58 : 1.0;

        public string SoldLine { get; init; } = "";
        public string PurchaseLine { get; init; } = "";
        public string TaxAndQualityLine { get; init; } = "";
        public Brush QualityLineFg { get; init; } = Brushes.SlateGray;
        public Visibility SyncButtonVisibility => IsFutureMonth ? Visibility.Collapsed : Visibility.Visible;
    }

    public sealed class WpfCompanyGapItem
    {
        public string SeverityBadge { get; init; } = "";
        public Brush SeverityBg { get; init; } = Brushes.LightGray;
        public Brush SeverityFg { get; init; } = Brushes.Black;
        public Brush CardBorder { get; init; } = Brushes.LightGray;
        public string Title { get; init; } = "";
        public string Detail { get; init; } = "";
        public string ActionTag { get; init; } = ""; // NONE | EDIT_ACCOUNT | SYNC_MISSING_INVOICES | SYNC_TAX | CHECK_SUPPLIERS | CONFIG_SCHEDULE
        public string ActionLabel { get; init; } = "";
        public Visibility ActionVisibility => string.IsNullOrEmpty(ActionTag) || ActionTag == "NONE"
            ? Visibility.Collapsed
            : Visibility.Visible;
        public DateTime? SuggestedFrom { get; init; }
        public DateTime? SuggestedTo { get; init; }
    }

    public static class WpfDataOverviewBuilder
    {
        private static SolidColorBrush BrushOf(string hex)
        {
            var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
            b.Freeze();
            return b;
        }

        public static string FormatCompactVnd(double amount)
        {
            double abs = Math.Abs(amount);
            if (abs >= 1_000_000_000) return $"{amount / 1_000_000_000.0:0.##} tỷ";
            if (abs >= 1_000_000) return $"{amount / 1_000_000.0:0.#} tr";
            if (abs > 0) return $"{amount:N0} đ";
            return "0 đ";
        }

        public static int DetermineElapsedMonths(int year, DateTime today)
        {
            if (year < today.Year) return 12;
            if (year > today.Year) return 0;
            return Math.Clamp(today.Month, 1, 12);
        }

        public static bool IsMonthConfirmedCovered(
            IReadOnlyCollection<SyncCoverageEntry> entries,
            int year,
            int month,
            DateTime today)
        {
            if (entries.Count == 0) return false;
            DateTime mStart = new(year, month, 1);
            DateTime mEnd = new(year, month, DateTime.DaysInMonth(year, month));
            if (mEnd > today) mEnd = today;
            if (mStart > mEnd) return false;

            // Kiểm tra ít nhất một luồng hóa đơn chính (Mua thường hoặc Bán thường) đã quét qua cuối tháng (hoặc trong 5 ngày cuối)
            var invStreams = new[] { FdiSyncStreamConstants.PurchaseRegular, FdiSyncStreamConstants.SoldRegular };
            foreach (string st in invStreams)
            {
                var summary = FdiSyncPlanner.ComputeStreamSummary(st, true, mStart, mEnd, 0, FdiSyncDepthConstants.Full, entries);
                if (summary.MissingDaysCount == 0)
                    return true;
            }
            return false;
        }

        public static WpfCompanyOverviewRow BuildCompanyRow(
            CompanyAccountEntity company,
            CompanyDataOverviewDto dto,
            DateTime today)
        {
            bool hasGdtAcc = CompanyCredentialStore.HasEInvoiceAccount(company);
            bool hasGdtToken = !string.IsNullOrWhiteSpace(company.SavedToken);
            bool hasTaxAcc = CompanyCredentialStore.HasTaxPortalAccount(company);
            bool needReauth = dto.Schedule != null &&
                string.Equals(dto.Schedule.ConnectionState, "NEED_REAUTH", StringComparison.OrdinalIgnoreCase);

            string accText;
            string accBg;
            string accFg;
            if (hasGdtAcc && hasGdtToken && hasTaxAcc && !needReauth)
            {
                accText = "Đủ TK HĐ & Thuế";
                accBg = "#DCFCE7"; accFg = "#166534";
            }
            else if (!hasGdtAcc && !hasTaxAcc)
            {
                accText = "Chưa cài TK";
                accBg = "#FEE2E2"; accFg = "#B91C1C";
            }
            else if (needReauth || (hasGdtAcc && !hasGdtToken))
            {
                accText = hasTaxAcc ? "Thiếu/Hết hạn Token HĐ" : "Chưa Token HĐ · Thiếu TK Thuế";
                accBg = "#FFEDD5"; accFg = "#C2410C";
            }
            else if (hasGdtAcc && !hasTaxAcc)
            {
                accText = "Có TK HĐ · Thiếu TK Thuế";
                accBg = "#FEF3C7"; accFg = "#92400E";
            }
            else
            {
                accText = "Có TK Thuế · Thiếu TK HĐ";
                accBg = "#FEF3C7"; accFg = "#92400E";
            }

            // Độ phủ tháng trong năm
            int elapsedMonths = DetermineElapsedMonths(dto.Year, today);
            var missingMonths = new List<int>();
            int coveredOrActiveMonths = 0;
            for (int m = 1; m <= elapsedMonths; m++)
            {
                var bucket = dto.Months[m - 1];
                bool confirmed = IsMonthConfirmedCovered(dto.CoverageEntries, dto.Year, m, today);
                if (confirmed || bucket.TotalInvoiceCount > 0 || bucket.TotalTaxDocCount > 0)
                    coveredOrActiveMonths++;
                else
                    missingMonths.Add(m);
            }

            double covPct = elapsedMonths > 0 ? coveredOrActiveMonths * 100.0 / elapsedMonths : 100.0;

            // XML & Dòng hàng
            int badInv = Math.Max(dto.MissingXmlCount, dto.MissingLinesCount);
            string xmlText;
            string xmlBg;
            string xmlFg;
            if (dto.TotalInvoiceCount == 0)
            {
                xmlText = "Chưa có HĐ";
                xmlBg = "#F1F5F9"; xmlFg = "#64748B";
            }
            else if (dto.MissingXmlCount == 0 && dto.MissingLinesCount == 0)
            {
                xmlText = $"Đủ 100% ({dto.TotalLineItemsCount:N0} dòng)";
                xmlBg = "#DCFCE7"; xmlFg = "#166534";
            }
            else
            {
                var parts = new List<string>(2);
                if (dto.MissingXmlCount > 0) parts.Add($"thiếu {dto.MissingXmlCount} XML");
                if (dto.MissingLinesCount > 0) parts.Add($"thiếu {dto.MissingLinesCount} chi tiết");
                xmlText = "⚠ " + string.Join(", ", parts);
                xmlBg = "#FEF3C7"; xmlFg = "#B45309";
            }

            // Tổng hợp danh sách thiếu ngắn gọn trên dòng
            var issues = new List<string>();
            if (!hasGdtAcc) issues.Add("Chưa khai báo TK HĐĐT");
            else if (!hasGdtToken || needReauth) issues.Add("Chưa có / hết hạn Token GDT");

            if (!hasTaxAcc) issues.Add("Chưa có TK Thuế điện tử");

            if (elapsedMonths > 0)
            {
                if (dto.TotalInvoiceCount == 0 && coveredOrActiveMonths == 0)
                {
                    int otherYears = (dto.AllYearsSoldCount + dto.AllYearsPurchaseCount) - dto.TotalInvoiceCount;
                    issues.Add(otherYears > 0
                        ? $"Chưa đồng bộ HĐ năm {dto.Year} (có {otherYears:N0} HĐ năm khác)"
                        : $"Chưa có dữ liệu HĐ năm {dto.Year}");
                }
                else if (missingMonths.Count > 0)
                {
                    string mList = missingMonths.Count <= 4
                        ? string.Join(", ", missingMonths.Select(m => $"T{m:D2}"))
                        : $"T{missingMonths.First():D2}..T{missingMonths.Last():D2} ({missingMonths.Count} tháng)";
                    issues.Add($"Chưa đồng bộ/trống {mList}");
                }
            }

            if (badInv > 0)
                issues.Add($"Thiếu XML/dòng hàng ({badInv} HĐ)");

            if (hasTaxAcc && dto.TotalTaxDocCount == 0 && elapsedMonths > 0)
                issues.Add($"Chưa đồng bộ Tờ khai/GNT {dto.Year}");

            if (dto.RiskySuppliers > 0)
                issues.Add($"{dto.RiskySuppliers} NCC rủi ro");
            else if (dto.UncheckedSuppliers > 0)
                issues.Add($"{dto.UncheckedSuppliers} NCC chưa kiểm tra");

            string healthCat;
            string healthBadge;
            string hBg;
            string hFg;

            if (!hasGdtAcc || (!hasGdtToken && dto.TotalInvoiceCount == 0) || needReauth)
            {
                healthCat = "MISSING_ACCOUNT";
                healthBadge = !hasGdtAcc ? "Thiếu tài khoản" : "Cần đăng nhập Token";
                hBg = "#FFEDD5"; hFg = "#C2410C";
            }
            else if (missingMonths.Count > 0 || badInv > 0 || (dto.TotalInvoiceCount == 0 && coveredOrActiveMonths == 0))
            {
                healthCat = "MISSING_DATA";
                healthBadge = $"Cần bổ sung ({issues.Count})";
                hBg = "#FEF3C7"; hFg = "#92400E";
            }
            else
            {
                healthCat = "OK";
                healthBadge = issues.Count == 0 ? "Đầy đủ 100%" : "Đã có dữ liệu";
                hBg = "#DCFCE7"; hFg = "#166534";
            }

            DateTime? sugFrom = null;
            DateTime? sugTo = null;
            if (elapsedMonths > 0)
            {
                if (missingMonths.Count > 0)
                {
                    int firstM = missingMonths.Min();
                    int lastM = missingMonths.Max();
                    sugFrom = new DateTime(dto.Year, firstM, 1);
                    DateTime rawEnd = new(dto.Year, lastM, DateTime.DaysInMonth(dto.Year, lastM));
                    sugTo = rawEnd > today ? today : rawEnd;
                }
                else
                {
                    sugFrom = new DateTime(dto.Year, 1, 1);
                    DateTime yEnd = new(dto.Year, 12, 31);
                    sugTo = yEnd > today ? today : yEnd;
                }
            }

            return new WpfCompanyOverviewRow
            {
                Company = company,
                Raw = dto,
                HasGdtAccount = hasGdtAcc,
                HasGdtToken = hasGdtToken && !needReauth,
                HasTaxAccount = hasTaxAcc,
                AccountBadgeText = accText,
                AccountBadgeBg = BrushOf(accBg),
                AccountBadgeFg = BrushOf(accFg),

                SoldSummaryPrimary = $"{dto.TotalSoldCount:N0} HĐ · {FormatCompactVnd(dto.SoldTotalAmount)}",
                SoldSummarySub = dto.SoldScoCount > 0
                    ? $"Thường: {dto.SoldRegularCount:N0} · MTT: {dto.SoldScoCount:N0}"
                    : (dto.LatestSoldDate.HasValue ? $"Mới nhất: {dto.LatestSoldDate.Value:dd/MM/yyyy}" : "Chưa phát sinh"),

                PurchaseSummaryPrimary = $"{dto.TotalPurchaseCount:N0} HĐ · {FormatCompactVnd(dto.PurchaseTotalAmount)}",
                PurchaseSummarySub = dto.PurchaseScoCount > 0
                    ? $"Thường: {dto.PurchaseRegularCount:N0} · MTT: {dto.PurchaseScoCount:N0}"
                    : (dto.LatestPurchaseDate.HasValue ? $"Mới nhất: {dto.LatestPurchaseDate.Value:dd/MM/yyyy}" : "Chưa phát sinh"),

                XmlQualityText = xmlText,
                XmlQualityBg = BrushOf(xmlBg),
                XmlQualityFg = BrushOf(xmlFg),

                TaxSummaryPrimary = $"TK: {dto.ToKhaiDvcCount + dto.ToKhaiTdtCount:N0} · GNT: {dto.GiayNopTienCount:N0}",
                TaxSummarySub = $"DVC: {dto.ToKhaiDvcCount} · TĐT: {dto.ToKhaiTdtCount}",

                MonthCoverageText = elapsedMonths > 0 ? $"{coveredOrActiveMonths}/{elapsedMonths} tháng" : $"Năm {dto.Year}",
                MonthCoveragePercent = covPct,
                MonthCoverageBrush = BrushOf(covPct >= 99.9 ? "#10B981" : (covPct >= 50 ? "#3B82F6" : "#F59E0B")),

                HealthCategory = healthCat,
                IssueCount = issues.Count,
                MissingSummaryText = issues.Count == 0
                    ? "✓ Đủ tài khoản, đủ XML gốc & đã phủ kín các tháng"
                    : string.Join(" · ", issues),
                MissingSummaryFg = BrushOf(issues.Count == 0 ? "#047857" : "#B45309"),
                HealthBadgeText = healthBadge,
                HealthBadgeBg = BrushOf(hBg),
                HealthBadgeFg = BrushOf(hFg),
                SuggestedSyncFrom = sugFrom,
                SuggestedSyncTo = sugTo
            };
        }

        public static List<WpfMonthCoverageTile> BuildMonthlyTiles(CompanyDataOverviewDto dto, DateTime today)
        {
            int elapsed = DetermineElapsedMonths(dto.Year, today);
            var tiles = new List<WpfMonthCoverageTile>(12);

            for (int m = 1; m <= 12; m++)
            {
                var b = dto.Months[m - 1];
                bool isFuture = m > elapsed;
                bool confirmed = !isFuture && IsMonthConfirmedCovered(dto.CoverageEntries, dto.Year, m, today);
                bool hasData = b.TotalInvoiceCount > 0 || b.TotalTaxDocCount > 0;
                bool hasXmlGap = b.MissingXmlCount > 0 || b.MissingLinesCount > 0;

                string badge;
                string bg;
                string fg;
                string border;
                string tileBg;

                if (isFuture)
                {
                    badge = "Chưa tới kỳ";
                    bg = "#F1F5F9"; fg = "#64748B"; border = "#E2E8F0"; tileBg = "#F8FAFC";
                }
                else if (hasXmlGap)
                {
                    badge = "Thiếu XML / Dòng";
                    bg = "#FEF3C7"; fg = "#B45309"; border = "#FCD34D"; tileBg = "#FFFBEB";
                }
                else if (confirmed)
                {
                    badge = hasData ? "Đã chốt đủ" : "Đã quét (0 PS)";
                    bg = "#DCFCE7"; fg = "#166534"; border = "#BBF7D0"; tileBg = "#FFFFFF";
                }
                else if (hasData)
                {
                    badge = "Có dữ liệu";
                    bg = "#DBEAFE"; fg = "#1D4ED8"; border = "#BFDBFE"; tileBg = "#FFFFFF";
                }
                else
                {
                    badge = "Chưa đồng bộ";
                    bg = "#FFEDD5"; fg = "#C2410C"; border = "#FED7AA"; tileBg = "#FFF7ED";
                }

                string taxQuality = hasXmlGap
                    ? $"⚠ Thiếu {Math.Max(b.MissingXmlCount, b.MissingLinesCount)} XML/chi tiết"
                    : $"Tờ khai: {b.ToKhaiDvcCount + b.ToKhaiTdtCount} · GNT: {b.GiayNopTienCount}";

                tiles.Add(new WpfMonthCoverageTile
                {
                    Year = dto.Year,
                    Month = m,
                    IsFutureMonth = isFuture,
                    StatusBadgeText = badge,
                    StatusBadgeBg = BrushOf(bg),
                    StatusBadgeFg = BrushOf(fg),
                    BorderBrush = BrushOf(border),
                    TileBackground = BrushOf(tileBg),
                    SoldLine = $"Bán ra: {b.TotalSoldCount:N0} HĐ ({FormatCompactVnd(b.SoldTotalAmount)})",
                    PurchaseLine = $"Mua vào: {b.TotalPurchaseCount:N0} HĐ ({FormatCompactVnd(b.PurchaseTotalAmount)})",
                    TaxAndQualityLine = taxQuality,
                    QualityLineFg = BrushOf(hasXmlGap ? "#B45309" : "#64748B")
                });
            }

            return tiles;
        }

        public static List<WpfCompanyGapItem> BuildGapChecklist(WpfCompanyOverviewRow row, DateTime today)
        {
            var dto = row.Raw;
            var list = new List<WpfCompanyGapItem>();
            int elapsed = DetermineElapsedMonths(dto.Year, today);

            if (!row.HasGdtAccount)
            {
                list.Add(new WpfCompanyGapItem
                {
                    SeverityBadge = "THIẾU TÀI KHOẢN",
                    SeverityBg = BrushOf("#FEE2E2"),
                    SeverityFg = BrushOf("#B91C1C"),
                    CardBorder = BrushOf("#FECACA"),
                    Title = "Chưa khai báo tài khoản Cổng Hóa đơn điện tử (hoadondientu.gdt.gov.vn)",
                    Detail = "Cần nhập Tên đăng nhập & Mật khẩu HĐĐT để hệ thống tự động tải hóa đơn mua vào / bán ra.",
                    ActionTag = "EDIT_ACCOUNT",
                    ActionLabel = "Cài đặt TK ngay"
                });
            }
            else if (!row.HasGdtToken)
            {
                list.Add(new WpfCompanyGapItem
                {
                    SeverityBadge = "CẦN KẾT NỐI LẠI",
                    SeverityBg = BrushOf("#FFEDD5"),
                    SeverityFg = BrushOf("#C2410C"),
                    CardBorder = BrushOf("#FED7AA"),
                    Title = "Chưa có phiên Token GDT hoặc Token cũ đã hết hạn",
                    Detail = "Bấm mở cửa sổ Đồng bộ để đăng nhập Captcha 1 lần hoặc dán JWT Token mới.",
                    ActionTag = "SYNC_MISSING_INVOICES",
                    ActionLabel = "Đăng nhập & Đồng bộ",
                    SuggestedFrom = row.SuggestedSyncFrom,
                    SuggestedTo = row.SuggestedSyncTo
                });
            }

            if (!row.HasTaxAccount)
            {
                list.Add(new WpfCompanyGapItem
                {
                    SeverityBadge = "THIẾU TK THUẾ",
                    SeverityBg = BrushOf("#FEF3C7"),
                    SeverityFg = BrushOf("#92400E"),
                    CardBorder = BrushOf("#FDE68A"),
                    Title = "Chưa khai báo tài khoản Thuế điện tử / Dịch vụ công",
                    Detail = "Doanh nghiệp chưa có tài khoản thuế sẽ không lấy được Tờ khai & Giấy nộp tiền (lịch tự động sẽ bỏ qua).",
                    ActionTag = "EDIT_ACCOUNT",
                    ActionLabel = "Bổ sung TK Thuế"
                });
            }

            var emptyMonths = new List<int>();
            for (int m = 1; m <= elapsed; m++)
            {
                var b = dto.Months[m - 1];
                if (!IsMonthConfirmedCovered(dto.CoverageEntries, dto.Year, m, today) &&
                    b.TotalInvoiceCount == 0 && b.TotalTaxDocCount == 0)
                {
                    emptyMonths.Add(m);
                }
            }

            if (emptyMonths.Count > 0)
            {
                DateTime mFrom = new(dto.Year, emptyMonths.Min(), 1);
                DateTime mToRaw = new(dto.Year, emptyMonths.Max(), DateTime.DaysInMonth(dto.Year, emptyMonths.Max()));
                DateTime mTo = mToRaw > today ? today : mToRaw;
                string monthsStr = string.Join(", ", emptyMonths.Select(m => $"T{m:D2}"));

                list.Add(new WpfCompanyGapItem
                {
                    SeverityBadge = $"THIẾU {emptyMonths.Count} THÁNG",
                    SeverityBg = BrushOf("#FFEDD5"),
                    SeverityFg = BrushOf("#C2410C"),
                    CardBorder = BrushOf("#FED7AA"),
                    Title = $"Các kỳ tháng ({monthsStr}/{dto.Year}) chưa được đồng bộ hoặc đang trống dữ liệu",
                    Detail = $"Khoảng đề xuất đồng bộ bù: {mFrom:dd/MM/yyyy} → {mTo:dd/MM/yyyy}.",
                    ActionTag = "SYNC_MISSING_INVOICES",
                    ActionLabel = "Đồng bộ bù ngay",
                    SuggestedFrom = mFrom,
                    SuggestedTo = mTo
                });
            }

            if (dto.MissingXmlCount > 0 || dto.MissingLinesCount > 0)
            {
                list.Add(new WpfCompanyGapItem
                {
                    SeverityBadge = "THIẾU HỒ SƠ GỐC",
                    SeverityBg = BrushOf("#FEF3C7"),
                    SeverityFg = BrushOf("#B45309"),
                    CardBorder = BrushOf("#FDE68A"),
                    Title = $"Có {dto.MissingXmlCount:N0} hóa đơn thiếu tệp XML gốc và {dto.MissingLinesCount:N0} hóa đơn thiếu dòng hàng chi tiết",
                    Detail = "Chạy đồng bộ lại kỳ tương ứng để tải đầy đủ tệp XML gốc NĐ123 và bóc tách chi tiết hàng hóa.",
                    ActionTag = "SYNC_MISSING_INVOICES",
                    ActionLabel = "Tải bù XML & Chi tiết",
                    SuggestedFrom = dto.EarliestInvoiceDate ?? new DateTime(dto.Year, 1, 1),
                    SuggestedTo = today
                });
            }

            if (row.HasTaxAccount && dto.TotalTaxDocCount == 0 && elapsed > 0)
            {
                list.Add(new WpfCompanyGapItem
                {
                    SeverityBadge = "CHƯA CÓ TỜ KHAI",
                    SeverityBg = BrushOf("#E0F2FE"),
                    SeverityFg = BrushOf("#0369A1"),
                    CardBorder = BrushOf("#BAE6FD"),
                    Title = $"Chưa có Tờ khai thuế hoặc Giấy nộp tiền nào trong năm {dto.Year}",
                    Detail = "Đã có tài khoản Thuế điện tử — bạn có thể chuyển sang tab Tờ khai để đồng bộ hồ sơ khai thuế.",
                    ActionTag = "SYNC_TAX",
                    ActionLabel = "Mở Tờ khai & GNT"
                });
            }

            if (dto.RiskySuppliers > 0 || dto.UncheckedSuppliers > 0)
            {
                list.Add(new WpfCompanyGapItem
                {
                    SeverityBadge = dto.RiskySuppliers > 0 ? "CẢNH BÁO NCC" : "TRA CỨU NCC",
                    SeverityBg = BrushOf(dto.RiskySuppliers > 0 ? "#FEE2E2" : "#F1F5F9"),
                    SeverityFg = BrushOf(dto.RiskySuppliers > 0 ? "#B91C1C" : "#334155"),
                    CardBorder = BrushOf(dto.RiskySuppliers > 0 ? "#FECACA" : "#CBD5E1"),
                    Title = dto.RiskySuppliers > 0
                        ? $"Phát hiện {dto.RiskySuppliers:N0} nhà cung cấp ngừng hoạt động/rủi ro ({dto.UncheckedSuppliers:N0} NCC chưa kiểm tra)"
                        : $"Còn {dto.UncheckedSuppliers:N0}/{dto.TotalSuppliers:N0} nhà cung cấp đầu vào chưa kiểm tra trạng thái MST",
                    Detail = "Kiểm tra định kỳ trạng thái hoạt động NNT để phòng ngừa rủi ro hóa đơn đầu vào.",
                    ActionTag = "CHECK_SUPPLIERS",
                    ActionLabel = "Mở Kiểm tra NCC"
                });
            }

            if (dto.Schedule == null || !dto.Schedule.Enabled)
            {
                list.Add(new WpfCompanyGapItem
                {
                    SeverityBadge = "LỊCH TỰ ĐỘNG",
                    SeverityBg = BrushOf("#F1F5F9"),
                    SeverityFg = BrushOf("#475569"),
                    CardBorder = BrushOf("#E2E8F0"),
                    Title = dto.Schedule == null
                        ? "Doanh nghiệp chưa được gắn lịch đồng bộ tự động hàng ngày"
                        : "Lịch đồng bộ tự động của doanh nghiệp đang tạm dừng",
                    Detail = "Bật lịch tự động để phần mềm tự lấy hóa đơn & tờ khai mới mỗi ngày mà không cần thao tác tay.",
                    ActionTag = "CONFIG_SCHEDULE",
                    ActionLabel = "Cài lịch tự động"
                });
            }

            if (list.Count == 0)
            {
                list.Add(new WpfCompanyGapItem
                {
                    SeverityBadge = "HOÀN TẤT 100%",
                    SeverityBg = BrushOf("#DCFCE7"),
                    SeverityFg = BrushOf("#166534"),
                    CardBorder = BrushOf("#BBF7D0"),
                    Title = $"Dữ liệu năm {dto.Year} của doanh nghiệp đã đầy đủ và sẵn sàng!",
                    Detail = $"Đã đồng bộ {dto.TotalInvoiceCount:N0} hóa đơn ({dto.TotalLineItemsCount:N0} dòng hàng), {dto.TotalTaxDocCount:N0} hồ sơ thuế, đủ XML gốc và đã kiểm tra nhà cung cấp.",
                    ActionTag = "NONE"
                });
            }

            return list;
        }
    }
}
