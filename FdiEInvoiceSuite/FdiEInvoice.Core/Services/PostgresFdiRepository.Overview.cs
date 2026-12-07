using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Dapper;
using FdiEInvoice.Core.Models;
using Npgsql;

namespace FdiEInvoice.Core.Services
{
    public partial class PostgresFdiRepository : IDataOverviewRepository
    {
        private sealed class PgInvoiceMonthAggRow
        {
            public string CompanyTaxCode { get; set; } = "";
            public string InvoiceType { get; set; } = "";
            public int Month { get; set; }
            public bool IsSco { get; set; }
            public int InvoiceCount { get; set; }
            public double PreTaxAmount { get; set; }
            public double TaxAmount { get; set; }
            public double TotalAmount { get; set; }
            public int MissingXmlCount { get; set; }
            public int MissingLinesCount { get; set; }
            public DateTime? MinDate { get; set; }
            public DateTime? MaxDate { get; set; }
        }

        private sealed class PgAllYearsInvoiceRow
        {
            public string CompanyTaxCode { get; set; } = "";
            public string InvoiceType { get; set; } = "";
            public int TotalCount { get; set; }
        }

        private sealed class PgLineCountRow
        {
            public string CompanyTaxCode { get; set; } = "";
            public int LineCount { get; set; }
        }

        private sealed class PgTaxMonthAggRow
        {
            public string UserKey { get; set; } = "";
            public string Source { get; set; } = "";
            public int Month { get; set; }
            public int DocCount { get; set; }
            public DateTime? MaxDate { get; set; }
        }

        private sealed class PgTaxAllYearsRow
        {
            public string UserKey { get; set; } = "";
            public int DocCount { get; set; }
        }

        private sealed class PgSupplierAggRow
        {
            public string CompanyTaxCode { get; set; } = "";
            public int TotalSuppliers { get; set; }
            public int ActiveSuppliers { get; set; }
            public int UncheckedSuppliers { get; set; }
            public int RiskySuppliers { get; set; }
        }

        private sealed class PgLatestSyncRow
        {
            public string CompanyTaxCode { get; set; } = "";
            public DateTime? LatestAt { get; set; }
        }

        public async Task<List<CompanyDataOverviewDto>> GetCompaniesDataOverviewAsync(int year)
        {
            await EnsureSchemaAsync();
            var companies = await GetCompaniesAsync();
            var schedules = await GetSchedulesAsync();
            var schedByMst = schedules
                .GroupBy(s => s.CompanyTaxCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            DateTime yearStart = new(year, 1, 1);
            DateTime yearEnd = new(year + 1, 1, 1);

            var map = new Dictionary<string, CompanyDataOverviewDto>(StringComparer.OrdinalIgnoreCase);
            var aliasToTaxCode = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var c in companies)
            {
                var dto = new CompanyDataOverviewDto
                {
                    CompanyTaxCode = c.TaxCode,
                    CompanyName = c.CompanyName,
                    Year = year,
                    Schedule = schedByMst.TryGetValue(c.TaxCode, out var s) ? s : null,
                    Months = Enumerable.Range(1, 12).Select(m => new CompanyMonthlyVolumeStat { Month = m }).ToList()
                };
                map[c.TaxCode] = dto;

                foreach (string alias in LocalJsonFdiRepository.BuildTaxUserAliases(c.TaxCode))
                    aliasToTaxCode.TryAdd(alias.Trim().ToLowerInvariant(), c.TaxCode);
                if (!string.IsNullOrWhiteSpace(c.TdtUsername))
                {
                    foreach (string alias in LocalJsonFdiRepository.BuildTaxUserAliases(c.TdtUsername))
                        aliasToTaxCode.TryAdd(alias.Trim().ToLowerInvariant(), c.TaxCode);
                }
            }

            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();

            // 1. Khối lượng Hóa đơn gom nhóm theo Tháng + Loại + Thường/MTT + Thiếu XML/Dòng hàng
            var invAgg = await conn.QueryAsync<PgInvoiceMonthAggRow>(@"
                SELECT
                    i.""companyTaxCode"" AS CompanyTaxCode,
                    CAST(i.""invoiceType"" AS TEXT) AS InvoiceType,
                    COALESCE(EXTRACT(MONTH FROM i.""tdlap"")::INT, 1) AS Month,
                    CASE WHEN i.""ttxly"" = 8 THEN TRUE ELSE FALSE END AS IsSco,
                    COUNT(*)::INT AS InvoiceCount,
                    COALESCE(SUM(i.""tgtcthue""), 0) AS PreTaxAmount,
                    COALESCE(SUM(i.""tgtthue""), 0) AS TaxAmount,
                    COALESCE(SUM(i.""tgtttbso""), 0) AS TotalAmount,
                    COUNT(*) FILTER (WHERE COALESCE(TRIM(i.""fileName""), '') = '')::INT AS MissingXmlCount,
                    COUNT(*) FILTER (WHERE i.""tthai"" <> 6 AND NOT EXISTS (
                        SELECT 1 FROM ""HdHhdVu"" l WHERE l.""invoiceId"" = i.""id""
                    ))::INT AS MissingLinesCount,
                    MIN(i.""tdlap"") AS MinDate,
                    MAX(i.""tdlap"") AS MaxDate
                FROM ""Invoice"" i
                WHERE i.""tdlap"" >= @YearStart AND i.""tdlap"" < @YearEnd
                GROUP BY i.""companyTaxCode"", i.""invoiceType"", COALESCE(EXTRACT(MONTH FROM i.""tdlap"")::INT, 1), (i.""ttxly"" = 8);",
                new { YearStart = yearStart, YearEnd = yearEnd });

            foreach (var r in invAgg)
            {
                if (!map.TryGetValue(r.CompanyTaxCode, out var dto)) continue;
                int mIdx = Math.Clamp(r.Month, 1, 12) - 1;
                var bucket = dto.Months[mIdx];
                bool isSold = r.InvoiceType.Equals("SOLD", StringComparison.OrdinalIgnoreCase);

                if (isSold)
                {
                    if (r.IsSco) { dto.SoldScoCount += r.InvoiceCount; bucket.SoldScoCount += r.InvoiceCount; }
                    else { dto.SoldRegularCount += r.InvoiceCount; bucket.SoldRegularCount += r.InvoiceCount; }

                    dto.SoldPreTax += r.PreTaxAmount;
                    dto.SoldTax += r.TaxAmount;
                    dto.SoldTotalAmount += r.TotalAmount;
                    bucket.SoldTotalAmount += r.TotalAmount;
                    if (r.MaxDate.HasValue && (!dto.LatestSoldDate.HasValue || r.MaxDate.Value > dto.LatestSoldDate.Value))
                        dto.LatestSoldDate = r.MaxDate.Value;
                }
                else
                {
                    if (r.IsSco) { dto.PurchaseScoCount += r.InvoiceCount; bucket.PurchaseScoCount += r.InvoiceCount; }
                    else { dto.PurchaseRegularCount += r.InvoiceCount; bucket.PurchaseRegularCount += r.InvoiceCount; }

                    dto.PurchasePreTax += r.PreTaxAmount;
                    dto.PurchaseTax += r.TaxAmount;
                    dto.PurchaseTotalAmount += r.TotalAmount;
                    bucket.PurchaseTotalAmount += r.TotalAmount;
                    if (r.MaxDate.HasValue && (!dto.LatestPurchaseDate.HasValue || r.MaxDate.Value > dto.LatestPurchaseDate.Value))
                        dto.LatestPurchaseDate = r.MaxDate.Value;
                }

                dto.MissingXmlCount += r.MissingXmlCount;
                dto.MissingLinesCount += r.MissingLinesCount;
                bucket.MissingXmlCount += r.MissingXmlCount;
                bucket.MissingLinesCount += r.MissingLinesCount;

                if (r.MinDate.HasValue && (!dto.EarliestInvoiceDate.HasValue || r.MinDate.Value < dto.EarliestInvoiceDate.Value))
                    dto.EarliestInvoiceDate = r.MinDate.Value;
            }

            // 2. Tổng hóa đơn mọi năm + Tổng số dòng hàng hóa chi tiết trong năm
            var allYearsRows = await conn.QueryAsync<PgAllYearsInvoiceRow>(@"
                SELECT ""companyTaxCode"" AS CompanyTaxCode, CAST(""invoiceType"" AS TEXT) AS InvoiceType, COUNT(*)::INT AS TotalCount
                FROM ""Invoice""
                GROUP BY ""companyTaxCode"", ""invoiceType"";");
            foreach (var r in allYearsRows)
            {
                if (!map.TryGetValue(r.CompanyTaxCode, out var dto)) continue;
                if (r.InvoiceType.Equals("SOLD", StringComparison.OrdinalIgnoreCase)) dto.AllYearsSoldCount += r.TotalCount;
                else dto.AllYearsPurchaseCount += r.TotalCount;
            }

            var lineCountRows = await conn.QueryAsync<PgLineCountRow>(@"
                SELECT i.""companyTaxCode"" AS CompanyTaxCode, COUNT(l.""id"")::INT AS LineCount
                FROM ""HdHhdVu"" l
                INNER JOIN ""Invoice"" i ON i.""id"" = l.""invoiceId""
                WHERE i.""tdlap"" >= @YearStart AND i.""tdlap"" < @YearEnd
                GROUP BY i.""companyTaxCode"";",
                new { YearStart = yearStart, YearEnd = yearEnd });
            foreach (var r in lineCountRows)
            {
                if (map.TryGetValue(r.CompanyTaxCode, out var dto))
                    dto.TotalLineItemsCount = r.LineCount;
            }

            // 3. Khối lượng Tờ khai (DVC & TĐT) + Giấy nộp tiền theo tháng
            var tkRows = await conn.QueryAsync<PgTaxMonthAggRow>(@"
                SELECT LOWER(TRIM(""userName"")) AS UserKey,
                       CAST(""source"" AS TEXT) AS Source,
                       COALESCE(EXTRACT(MONTH FROM ""ngayNop"")::INT, 1) AS Month,
                       COUNT(*)::INT AS DocCount,
                       MAX(""ngayNop"") AS MaxDate
                FROM ""ToKhaiMain""
                WHERE ""ngayNop"" >= @YearStart AND ""ngayNop"" < @YearEnd
                GROUP BY LOWER(TRIM(""userName"")), ""source"", COALESCE(EXTRACT(MONTH FROM ""ngayNop"")::INT, 1);",
                new { YearStart = yearStart, YearEnd = yearEnd });

            foreach (var r in tkRows)
            {
                if (!aliasToTaxCode.TryGetValue(r.UserKey, out string? mst) || !map.TryGetValue(mst, out var dto))
                    continue;
                int mIdx = Math.Clamp(r.Month, 1, 12) - 1;
                bool isTdt = r.Source.Equals("THUE_DIEN_TU", StringComparison.OrdinalIgnoreCase);
                if (isTdt) { dto.ToKhaiTdtCount += r.DocCount; dto.Months[mIdx].ToKhaiTdtCount += r.DocCount; }
                else { dto.ToKhaiDvcCount += r.DocCount; dto.Months[mIdx].ToKhaiDvcCount += r.DocCount; }

                if (r.MaxDate.HasValue && (!dto.LatestTaxDocDate.HasValue || r.MaxDate.Value > dto.LatestTaxDocDate.Value))
                    dto.LatestTaxDocDate = r.MaxDate.Value;
            }

            var gntRows = await conn.QueryAsync<PgTaxMonthAggRow>(@"
                SELECT LOWER(TRIM(""userName"")) AS UserKey,
                       'GNT' AS Source,
                       COALESCE(EXTRACT(MONTH FROM ""ngayLapGNT"")::INT, 1) AS Month,
                       COUNT(*)::INT AS DocCount,
                       MAX(""ngayLapGNT"") AS MaxDate
                FROM ""GiayNopTien""
                WHERE ""ngayLapGNT"" >= @YearStart AND ""ngayLapGNT"" < @YearEnd
                GROUP BY LOWER(TRIM(""userName"")), COALESCE(EXTRACT(MONTH FROM ""ngayLapGNT"")::INT, 1);",
                new { YearStart = yearStart, YearEnd = yearEnd });

            foreach (var r in gntRows)
            {
                if (!aliasToTaxCode.TryGetValue(r.UserKey, out string? mst) || !map.TryGetValue(mst, out var dto))
                    continue;
                int mIdx = Math.Clamp(r.Month, 1, 12) - 1;
                dto.GiayNopTienCount += r.DocCount;
                dto.Months[mIdx].GiayNopTienCount += r.DocCount;
                if (r.MaxDate.HasValue && (!dto.LatestTaxDocDate.HasValue || r.MaxDate.Value > dto.LatestTaxDocDate.Value))
                    dto.LatestTaxDocDate = r.MaxDate.Value;
            }

            var allTaxRows = await conn.QueryAsync<PgTaxAllYearsRow>(@"
                SELECT UserKey, SUM(Cnt)::INT AS DocCount FROM (
                    SELECT LOWER(TRIM(""userName"")) AS UserKey, COUNT(*)::INT AS Cnt FROM ""ToKhaiMain"" GROUP BY 1
                    UNION ALL
                    SELECT LOWER(TRIM(""userName"")) AS UserKey, COUNT(*)::INT AS Cnt FROM ""GiayNopTien"" GROUP BY 1
                ) u GROUP BY UserKey;");
            foreach (var r in allTaxRows)
            {
                if (aliasToTaxCode.TryGetValue(r.UserKey, out string? mst) && map.TryGetValue(mst, out var dto))
                    dto.AllYearsTaxDocCount += r.DocCount;
            }

            // 4. Nhà cung cấp đầu vào của từng công ty
            var supRows = await conn.QueryAsync<PgSupplierAggRow>(@"
                WITH DistinctSup AS (
                    SELECT DISTINCT ""companyTaxCode"", TRIM(""nbmst"") AS Mst
                    FROM ""Invoice""
                    WHERE ""invoiceType"" = 'PURCHASE'::""InvoiceType""
                      AND COALESCE(TRIM(""nbmst""), '') <> ''
                )
                SELECT
                    ds.""companyTaxCode"" AS CompanyTaxCode,
                    COUNT(*)::INT AS TotalSuppliers,
                    COUNT(*) FILTER (WHERE COALESCE(n.""statusChecked"", FALSE) = TRUE
                                       AND LOWER(TRIM(COALESCE(n.""status"", ''))) = 'nnt đang hoạt động')::INT AS ActiveSuppliers,
                    COUNT(*) FILTER (WHERE COALESCE(n.""statusChecked"", FALSE) = FALSE)::INT AS UncheckedSuppliers,
                    COUNT(*) FILTER (WHERE COALESCE(n.""statusChecked"", FALSE) = TRUE
                                       AND LOWER(TRIM(COALESCE(n.""status"", ''))) <> 'nnt đang hoạt động')::INT AS RiskySuppliers
                FROM DistinctSup ds
                LEFT JOIN ""NhaCungCap"" n ON n.""mst"" = ds.Mst
                GROUP BY ds.""companyTaxCode"";");
            foreach (var r in supRows)
            {
                if (!map.TryGetValue(r.CompanyTaxCode, out var dto)) continue;
                dto.TotalSuppliers = r.TotalSuppliers;
                dto.ActiveSuppliers = r.ActiveSuppliers;
                dto.UncheckedSuppliers = r.UncheckedSuppliers;
                dto.RiskySuppliers = r.RiskySuppliers;
            }

            // 5. Sổ cái độ phủ SyncCoverageLedger & Lần đồng bộ gần nhất
            var allCoverage = await conn.QueryAsync<SyncCoverageEntry>(@"
                SELECT ""id"" AS Id, ""companyTaxCode"" AS CompanyTaxCode, ""stream"" AS Stream,
                       ""dateFrom"" AS DateFrom, ""dateTo"" AS DateTo, ""syncDepth"" AS SyncDepth,
                       ""status"" AS Status, ""fetchedCount"" AS FetchedCount,
                       ""errorMessage"" AS ErrorMessage, ""updatedAt"" AS UpdatedAt
                FROM ""SyncCoverageLedger"";");
            foreach (var cov in allCoverage)
            {
                if (map.TryGetValue(cov.CompanyTaxCode, out var dto))
                    dto.CoverageEntries.Add(cov);
            }

            var latestSyncRows = await conn.QueryAsync<PgLatestSyncRow>(@"
                SELECT ""companyTaxCode"" AS CompanyTaxCode, MAX(""createdAt"") AS LatestAt
                FROM ""SyncHistory""
                WHERE ""status"" = 'COMPLETED'::""SyncHistoryStatus""
                GROUP BY ""companyTaxCode"";");
            foreach (var r in latestSyncRows)
            {
                if (map.TryGetValue(r.CompanyTaxCode, out var dto))
                    dto.LatestSyncHistoryAt = r.LatestAt;
            }

            return companies.Select(c => map[c.TaxCode]).ToList();
        }
    }
}
