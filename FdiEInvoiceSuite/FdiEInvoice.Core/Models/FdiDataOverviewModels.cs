using System;
using System.Collections.Generic;

namespace FdiEInvoice.Core.Models
{
    public sealed class CompanyMonthlyVolumeStat
    {
        public int Month { get; set; }
        public int SoldRegularCount { get; set; }
        public int SoldScoCount { get; set; }
        public double SoldTotalAmount { get; set; }

        public int PurchaseRegularCount { get; set; }
        public int PurchaseScoCount { get; set; }
        public double PurchaseTotalAmount { get; set; }

        public int MissingXmlCount { get; set; }
        public int MissingLinesCount { get; set; }

        public int ToKhaiDvcCount { get; set; }
        public int ToKhaiTdtCount { get; set; }
        public int GiayNopTienCount { get; set; }

        public int TotalSoldCount => SoldRegularCount + SoldScoCount;
        public int TotalPurchaseCount => PurchaseRegularCount + PurchaseScoCount;
        public int TotalInvoiceCount => TotalSoldCount + TotalPurchaseCount;
        public int TotalTaxDocCount => ToKhaiDvcCount + ToKhaiTdtCount + GiayNopTienCount;
    }

    public sealed class CompanyDataOverviewDto
    {
        public string CompanyTaxCode { get; set; } = "";
        public string CompanyName { get; set; } = "";
        public int Year { get; set; }

        // Khối lượng Hóa đơn trong năm đang xem
        public int SoldRegularCount { get; set; }
        public int SoldScoCount { get; set; }
        public double SoldPreTax { get; set; }
        public double SoldTax { get; set; }
        public double SoldTotalAmount { get; set; }

        public int PurchaseRegularCount { get; set; }
        public int PurchaseScoCount { get; set; }
        public double PurchasePreTax { get; set; }
        public double PurchaseTax { get; set; }
        public double PurchaseTotalAmount { get; set; }

        public int TotalLineItemsCount { get; set; }
        public int MissingXmlCount { get; set; }
        public int MissingLinesCount { get; set; }

        public DateTime? EarliestInvoiceDate { get; set; }
        public DateTime? LatestSoldDate { get; set; }
        public DateTime? LatestPurchaseDate { get; set; }

        // Tổng tất cả các năm (giúp nhận biết dữ liệu nằm ở năm khác)
        public int AllYearsSoldCount { get; set; }
        public int AllYearsPurchaseCount { get; set; }

        // Tờ khai & Giấy nộp tiền trong năm đang xem
        public int ToKhaiDvcCount { get; set; }
        public int ToKhaiTdtCount { get; set; }
        public int GiayNopTienCount { get; set; }
        public int AllYearsTaxDocCount { get; set; }
        public DateTime? LatestTaxDocDate { get; set; }

        // Nhà cung cấp đầu vào
        public int TotalSuppliers { get; set; }
        public int ActiveSuppliers { get; set; }
        public int UncheckedSuppliers { get; set; }
        public int RiskySuppliers { get; set; }

        // Lịch đồng bộ & Sổ cái độ phủ
        public SyncScheduleEntity? Schedule { get; set; }
        public List<SyncCoverageEntry> CoverageEntries { get; set; } = new();
        public DateTime? LatestSyncHistoryAt { get; set; }

        // Phân bổ 12 tháng (1..12)
        public List<CompanyMonthlyVolumeStat> Months { get; set; } = new();

        public int TotalSoldCount => SoldRegularCount + SoldScoCount;
        public int TotalPurchaseCount => PurchaseRegularCount + PurchaseScoCount;
        public int TotalInvoiceCount => TotalSoldCount + TotalPurchaseCount;
        public int TotalTaxDocCount => ToKhaiDvcCount + ToKhaiTdtCount + GiayNopTienCount;
    }
}
