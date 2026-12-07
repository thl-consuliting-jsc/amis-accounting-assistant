using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services
{
    public partial class LocalJsonFdiRepository : IDataOverviewRepository
    {
        public async Task<List<CompanyDataOverviewDto>> GetCompaniesDataOverviewAsync(int year)
        {
            await _lock.WaitAsync();
            try
            {
                var companies = _db.Companies.OrderBy(c => c.TaxCode).ToList();
                var schedByMst = _db.SyncSchedules
                    .GroupBy(s => s.CompanyTaxCode, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                var supplierMap = _db.Suppliers
                    .GroupBy(s => (s.Mst ?? "").Trim(), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                var map = new Dictionary<string, CompanyDataOverviewDto>(StringComparer.OrdinalIgnoreCase);
                var aliasToTaxCode = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                foreach (var c in companies)
                {
                    map[c.TaxCode] = new CompanyDataOverviewDto
                    {
                        CompanyTaxCode = c.TaxCode,
                        CompanyName = c.CompanyName,
                        Year = year,
                        Schedule = schedByMst.TryGetValue(c.TaxCode, out var s) ? s : null,
                        Months = Enumerable.Range(1, 12).Select(m => new CompanyMonthlyVolumeStat { Month = m }).ToList()
                    };

                    foreach (string alias in BuildTaxUserAliases(c.TaxCode))
                        aliasToTaxCode.TryAdd(alias.Trim().ToLowerInvariant(), c.TaxCode);
                    if (!string.IsNullOrWhiteSpace(c.TdtUsername))
                    {
                        foreach (string alias in BuildTaxUserAliases(c.TdtUsername))
                            aliasToTaxCode.TryAdd(alias.Trim().ToLowerInvariant(), c.TaxCode);
                    }
                }

                var distinctCompanySupMsts = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

                foreach (var inv in _db.Invoices)
                {
                    if (!map.TryGetValue(inv.CompanyTaxCode, out var dto)) continue;
                    bool isSold = inv.InvoiceType.Equals("SOLD", StringComparison.OrdinalIgnoreCase);
                    if (isSold) dto.AllYearsSoldCount++;
                    else dto.AllYearsPurchaseCount++;

                    if (!isSold && !string.IsNullOrWhiteSpace(inv.Nbmst))
                    {
                        if (!distinctCompanySupMsts.TryGetValue(inv.CompanyTaxCode, out var supSet))
                        {
                            supSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            distinctCompanySupMsts[inv.CompanyTaxCode] = supSet;
                        }
                        supSet.Add(inv.Nbmst.Trim());
                    }

                    if (!inv.Tdlap.HasValue || inv.Tdlap.Value.Year != year) continue;

                    DateTime dt = inv.Tdlap.Value;
                    var bucket = dto.Months[Math.Clamp(dt.Month, 1, 12) - 1];
                    bool isSco = inv.Ttxly == 8;

                    if (isSold)
                    {
                        if (isSco) { dto.SoldScoCount++; bucket.SoldScoCount++; }
                        else { dto.SoldRegularCount++; bucket.SoldRegularCount++; }

                        dto.SoldPreTax += inv.Tgtcthue ?? 0;
                        dto.SoldTax += inv.Tgtthue ?? 0;
                        dto.SoldTotalAmount += inv.Tgtttbso ?? 0;
                        bucket.SoldTotalAmount += inv.Tgtttbso ?? 0;
                        if (!dto.LatestSoldDate.HasValue || dt > dto.LatestSoldDate.Value)
                            dto.LatestSoldDate = dt;
                    }
                    else
                    {
                        if (isSco) { dto.PurchaseScoCount++; bucket.PurchaseScoCount++; }
                        else { dto.PurchaseRegularCount++; bucket.PurchaseRegularCount++; }

                        dto.PurchasePreTax += inv.Tgtcthue ?? 0;
                        dto.PurchaseTax += inv.Tgtthue ?? 0;
                        dto.PurchaseTotalAmount += inv.Tgtttbso ?? 0;
                        bucket.PurchaseTotalAmount += inv.Tgtttbso ?? 0;
                        if (!dto.LatestPurchaseDate.HasValue || dt > dto.LatestPurchaseDate.Value)
                            dto.LatestPurchaseDate = dt;
                    }

                    if (!dto.EarliestInvoiceDate.HasValue || dt < dto.EarliestInvoiceDate.Value)
                        dto.EarliestInvoiceDate = dt;

                    int lineCnt = inv.Lines?.Count ?? 0;
                    dto.TotalLineItemsCount += lineCnt;

                    bool missingXml = string.IsNullOrWhiteSpace(inv.FileName) ||
                        (!string.IsNullOrWhiteSpace(inv.FolderUrl) && !File.Exists(Path.Combine(inv.FolderUrl, inv.FileName)));
                    if (missingXml) { dto.MissingXmlCount++; bucket.MissingXmlCount++; }

                    if (inv.Tthai != 6 && lineCnt == 0)
                    {
                        dto.MissingLinesCount++;
                        bucket.MissingLinesCount++;
                    }
                }

                foreach (var (mst, supSet) in distinctCompanySupMsts)
                {
                    if (!map.TryGetValue(mst, out var dto)) continue;
                    dto.TotalSuppliers = supSet.Count;
                    foreach (string supMst in supSet)
                    {
                        if (!supplierMap.TryGetValue(supMst, out var sup) || !sup.StatusChecked)
                            dto.UncheckedSuppliers++;
                        else if (string.Equals((sup.Status ?? "").Trim(), "NNT đang hoạt động", StringComparison.OrdinalIgnoreCase))
                            dto.ActiveSuppliers++;
                        else
                            dto.RiskySuppliers++;
                    }
                }

                foreach (var tk in _db.ToKhaiMains)
                {
                    string key = (tk.UserName ?? "").Trim().ToLowerInvariant();
                    if (!aliasToTaxCode.TryGetValue(key, out string? mst) || !map.TryGetValue(mst, out var dto))
                        continue;
                    dto.AllYearsTaxDocCount++;
                    if (tk.NgayNop.Year != year) continue;

                    int mIdx = Math.Clamp(tk.NgayNop.Month, 1, 12) - 1;
                    if (string.Equals(tk.Source, "THUE_DIEN_TU", StringComparison.OrdinalIgnoreCase))
                    {
                        dto.ToKhaiTdtCount++;
                        dto.Months[mIdx].ToKhaiTdtCount++;
                    }
                    else
                    {
                        dto.ToKhaiDvcCount++;
                        dto.Months[mIdx].ToKhaiDvcCount++;
                    }

                    if (!dto.LatestTaxDocDate.HasValue || tk.NgayNop > dto.LatestTaxDocDate.Value)
                        dto.LatestTaxDocDate = tk.NgayNop;
                }

                foreach (var gnt in _db.GiayNopTiens)
                {
                    string key = (gnt.UserName ?? "").Trim().ToLowerInvariant();
                    if (!aliasToTaxCode.TryGetValue(key, out string? mst) || !map.TryGetValue(mst, out var dto))
                        continue;
                    dto.AllYearsTaxDocCount++;
                    if (gnt.NgayLapGNT.Year != year) continue;

                    int mIdx = Math.Clamp(gnt.NgayLapGNT.Month, 1, 12) - 1;
                    dto.GiayNopTienCount++;
                    dto.Months[mIdx].GiayNopTienCount++;

                    if (!dto.LatestTaxDocDate.HasValue || gnt.NgayLapGNT > dto.LatestTaxDocDate.Value)
                        dto.LatestTaxDocDate = gnt.NgayLapGNT;
                }

                foreach (var cov in _db.SyncCoverages)
                {
                    if (map.TryGetValue(cov.CompanyTaxCode, out var dto))
                        dto.CoverageEntries.Add(cov);
                }

                foreach (var grp in _db.SyncHistories
                    .Where(h => string.Equals(h.Status, "COMPLETED", StringComparison.OrdinalIgnoreCase) && h.CreatedAt.HasValue)
                    .GroupBy(h => h.CompanyTaxCode, StringComparer.OrdinalIgnoreCase))
                {
                    if (map.TryGetValue(grp.Key, out var dto))
                        dto.LatestSyncHistoryAt = grp.Max(x => x.CreatedAt);
                }

                return companies.Select(c => map[c.TaxCode]).ToList();
            }
            finally
            {
                _lock.Release();
            }
        }
    }
}
