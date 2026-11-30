using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FdiEInvoiceStandalone.Models;

namespace FdiEInvoiceStandalone.Services
{
    public class LocalStoreService
    {
        private readonly string _dataDir;
        private readonly string _storePath;
        private readonly string _filesDir;
        private readonly SemaphoreSlim _lock = new(1, 1);
        private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

        private AppStoreData _cache;

        public LocalStoreService()
        {
            _dataDir = Path.Combine(AppContext.BaseDirectory, "Data");
            Directory.CreateDirectory(_dataDir);
            _storePath = Path.Combine(_dataDir, "einvoice_store.json");
            _filesDir = Path.Combine(_dataDir, "Invoices");
            Directory.CreateDirectory(_filesDir);
            _cache = LoadFromDisk();
            EnsureDefaultCompany();
        }

        public string FilesRootDir => _filesDir;

        public string GetCompanyStorageDir(string companyTaxCode)
        {
            string safe = SanitizeSegment(string.IsNullOrWhiteSpace(companyTaxCode) ? "DEFAULT" : companyTaxCode);
            string dir = Path.Combine(_filesDir, safe);
            Directory.CreateDirectory(dir);
            return dir;
        }

        private AppStoreData LoadFromDisk()
        {
            if (!File.Exists(_storePath))
                return new AppStoreData();

            try
            {
                string json = File.ReadAllText(_storePath);
                return JsonSerializer.Deserialize<AppStoreData>(json) ?? new AppStoreData();
            }
            catch
            {
                return new AppStoreData();
            }
        }

        private void SaveToDisk()
        {
            string tmp = _storePath + ".tmp";
            string json = JsonSerializer.Serialize(_cache, JsonOpts);
            File.WriteAllText(tmp, json);
            File.Move(tmp, _storePath, overwrite: true);
        }

        private void EnsureDefaultCompany()
        {
            if (_cache.Companies.Count == 0)
            {
                _cache.Companies.Add(new CompanyAccount
                {
                    TaxCode = "0111154196",
                    CompanyName = "CÔNG TY CỔ PHẦN ZFUND",
                    GdtUsername = "0111154196",
                    DefaultExportFolder = Path.Combine(_dataDir, "Exports", "0111154196")
                });
                SaveToDisk();
            }
        }

        public static string NormalizeInvoiceNumber(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string trimmed = raw.Trim();
            string noZero = trimmed.TrimStart('0');
            return noZero.Length == 0 ? "0" : noZero;
        }

        private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

        private static string SanitizeSegment(string input)
        {
            foreach (var c in Path.GetInvalidFileNameChars())
                input = input.Replace(c, '_');
            return input;
        }

        public async Task<List<CompanyAccount>> GetCompaniesAsync()
        {
            await _lock.WaitAsync();
            try
            {
                return _cache.Companies.Select(c => new CompanyAccount
                {
                    Id = c.Id,
                    TaxCode = c.TaxCode,
                    CompanyName = c.CompanyName,
                    GdtUsername = c.GdtUsername,
                    GdtPassword = null,
                    SavedToken = c.SavedToken,
                    TokenUpdatedAt = c.TokenUpdatedAt,
                    DefaultExportFolder = c.DefaultExportFolder,
                    CreatedAt = c.CreatedAt
                }).ToList();
            }
            finally { _lock.Release(); }
        }

        public async Task<List<CompanyAccount>> GetCompaniesRawAsync()
        {
            await _lock.WaitAsync();
            try { return _cache.Companies.ToList(); }
            finally { _lock.Release(); }
        }

        public async Task<CompanyAccount?> GetCompanyByTaxCodeAsync(string taxCode)
        {
            await _lock.WaitAsync();
            try
            {
                return _cache.Companies.FirstOrDefault(c =>
                    c.TaxCode.Equals(taxCode.Trim(), StringComparison.OrdinalIgnoreCase));
            }
            finally { _lock.Release(); }
        }

        public async Task<CompanyAccount> UpsertCompanyAsync(CompanyAccount input)
        {
            await _lock.WaitAsync();
            try
            {
                string tax = input.TaxCode.Trim();
                var existing = _cache.Companies.FirstOrDefault(c =>
                    (!string.IsNullOrWhiteSpace(input.Id) && c.Id == input.Id) ||
                    c.TaxCode.Equals(tax, StringComparison.OrdinalIgnoreCase));

                if (existing == null)
                {
                    input.Id = string.IsNullOrWhiteSpace(input.Id) ? Guid.NewGuid().ToString("N") : input.Id;
                    input.TaxCode = tax;
                    input.GdtUsername = string.IsNullOrWhiteSpace(input.GdtUsername) ? tax : input.GdtUsername.Trim();
                    input.DefaultExportFolder ??= Path.Combine(_dataDir, "Exports", tax);
                    _cache.Companies.Add(input);
                    existing = input;
                }
                else
                {
                    existing.TaxCode = tax;
                    existing.CompanyName = input.CompanyName.Trim();
                    existing.GdtUsername = string.IsNullOrWhiteSpace(input.GdtUsername) ? tax : input.GdtUsername.Trim();
                    if (!string.IsNullOrWhiteSpace(input.GdtPassword))
                        existing.GdtPassword = input.GdtPassword;
                    if (!string.IsNullOrWhiteSpace(input.SavedToken))
                    {
                        existing.SavedToken = input.SavedToken.Trim();
                        existing.TokenUpdatedAt = DateTime.UtcNow;
                    }
                    if (!string.IsNullOrWhiteSpace(input.DefaultExportFolder))
                        existing.DefaultExportFolder = input.DefaultExportFolder.Trim();
                }

                SaveToDisk();
                return existing;
            }
            finally { _lock.Release(); }
        }

        public async Task SaveCompanyTokenAsync(string taxCode, string token)
        {
            await _lock.WaitAsync();
            try
            {
                var comp = _cache.Companies.FirstOrDefault(c =>
                    c.TaxCode.Equals(taxCode.Trim(), StringComparison.OrdinalIgnoreCase));
                if (comp != null)
                {
                    comp.SavedToken = token.Trim();
                    comp.TokenUpdatedAt = DateTime.UtcNow;
                    SaveToDisk();
                }
            }
            finally { _lock.Release(); }
        }

        public async Task<bool> DeleteCompanyAsync(string taxCode)
        {
            await _lock.WaitAsync();
            try
            {
                int removed = _cache.Companies.RemoveAll(c => c.TaxCode.Equals(taxCode.Trim(), StringComparison.OrdinalIgnoreCase));
                if (removed > 0) SaveToDisk();
                return removed > 0;
            }
            finally { _lock.Release(); }
        }

        public async Task<(int Inserted, int Updated)> UpsertInvoicesAsync(string companyTaxCode, IEnumerable<FdiInvoice> incoming)
        {
            await _lock.WaitAsync();
            try
            {
                int inserted = 0;
                int updated = 0;
                string compMst = companyTaxCode.Trim();

                foreach (var inv in incoming)
                {
                    inv.CompanyTaxCode = compMst;
                    inv.Shdon = NormalizeInvoiceNumber(inv.Shdon);
                    if (inv.Tthai == 4 || inv.Tthai == 6)
                        inv.IsNotForDeclaration = true;

                    var existing = _cache.Invoices.FirstOrDefault(x =>
                        x.CompanyTaxCode.Equals(compMst, StringComparison.OrdinalIgnoreCase) &&
                        ((!string.IsNullOrWhiteSpace(inv.GdtId) && x.GdtId == inv.GdtId) ||
                         (x.InvoiceType == inv.InvoiceType &&
                          x.Khmshdon.Equals(inv.Khmshdon, StringComparison.OrdinalIgnoreCase) &&
                          x.Khhdon.Equals(inv.Khhdon, StringComparison.OrdinalIgnoreCase) &&
                          NormalizeInvoiceNumber(x.Shdon) == inv.Shdon)));

                    if (existing == null)
                    {
                        inv.Id = string.IsNullOrWhiteSpace(inv.Id) ? Guid.NewGuid().ToString("N") : inv.Id;
                        inv.CreatedAt = DateTime.UtcNow;
                        inv.UpdatedAt = DateTime.UtcNow;
                        _cache.Invoices.Add(inv);
                        existing = inv;
                        inserted++;
                    }
                    else
                    {
                        existing.GdtId ??= inv.GdtId;
                        existing.Tdlap = inv.Tdlap;
                        existing.Nky = inv.Nky ?? existing.Nky;
                        existing.Mhdon = NullIfEmpty(inv.Mhdon) ?? existing.Mhdon;
                        existing.Cqt = NullIfEmpty(inv.Cqt) ?? existing.Cqt;
                        existing.Thttoan = NullIfEmpty(inv.Thttoan) ?? existing.Thttoan;
                        existing.Nbmst = NullIfEmpty(inv.Nbmst) ?? existing.Nbmst;
                        existing.Nbten = NullIfEmpty(inv.Nbten) ?? existing.Nbten;
                        existing.Nbdchi = NullIfEmpty(inv.Nbdchi) ?? existing.Nbdchi;
                        existing.Nbstkhoan = NullIfEmpty(inv.Nbstkhoan) ?? existing.Nbstkhoan;
                        existing.Nbtnhang = NullIfEmpty(inv.Nbtnhang) ?? existing.Nbtnhang;
                        existing.Nmmst = NullIfEmpty(inv.Nmmst) ?? existing.Nmmst;
                        existing.Nmcmnd = NullIfEmpty(inv.Nmcmnd) ?? existing.Nmcmnd;
                        existing.Nmten = NullIfEmpty(inv.Nmten) ?? existing.Nmten;
                        existing.Nmtnmua = NullIfEmpty(inv.Nmtnmua) ?? existing.Nmtnmua;
                        existing.Nmdchi = NullIfEmpty(inv.Nmdchi) ?? existing.Nmdchi;
                        existing.Nmstkhoan = NullIfEmpty(inv.Nmstkhoan) ?? existing.Nmstkhoan;
                        existing.Tgtcthue = inv.Tgtcthue;
                        existing.Tgtthue = inv.Tgtthue;
                        existing.Ttcktmai = inv.Ttcktmai;
                        existing.Tgtphi = inv.Tgtphi;
                        existing.Tgtttbso = inv.Tgtttbso;
                        existing.Tthai = inv.Tthai;
                        existing.Ttxly = inv.Ttxly;
                        existing.IsNotForDeclaration = existing.IsNotForDeclaration || inv.IsNotForDeclaration;
                        existing.Khmshdgoc = NullIfEmpty(inv.Khmshdgoc) ?? existing.Khmshdgoc;
                        existing.Khhdgoc = NullIfEmpty(inv.Khhdgoc) ?? existing.Khhdgoc;
                        existing.Shdgoc = NullIfEmpty(inv.Shdgoc) ?? existing.Shdgoc;
                        if (!string.IsNullOrWhiteSpace(inv.XmlFilePath)) existing.XmlFilePath = inv.XmlFilePath;
                        if (!string.IsNullOrWhiteSpace(inv.HtmlFilePath)) existing.HtmlFilePath = inv.HtmlFilePath;
                        if (!string.IsNullOrWhiteSpace(inv.PdfFilePath)) existing.PdfFilePath = inv.PdfFilePath;
                        if (inv.Lines.Count > 0) existing.Lines = inv.Lines;
                        existing.UpdatedAt = DateTime.UtcNow;
                        updated++;
                    }

                    // Liên kết nhóm hóa đơn thay thế / điều chỉnh giống FDI RelativeInvoiceGroup
                    if (!string.IsNullOrWhiteSpace(existing.Shdgoc))
                    {
                        string origNo = NormalizeInvoiceNumber(existing.Shdgoc);
                        string groupId = $"{compMst}_{existing.Khhdgoc}_{origNo}";
                        existing.RelativeGroupId = groupId;

                        var orig = _cache.Invoices.FirstOrDefault(o =>
                            o.Id != existing.Id &&
                            o.CompanyTaxCode.Equals(compMst, StringComparison.OrdinalIgnoreCase) &&
                            o.InvoiceType == existing.InvoiceType &&
                            NormalizeInvoiceNumber(o.Shdon) == origNo &&
                            (string.IsNullOrWhiteSpace(existing.Khhdgoc) || o.Khhdon.Equals(existing.Khhdgoc, StringComparison.OrdinalIgnoreCase)));
                        if (orig != null)
                        {
                            orig.RelativeGroupId = groupId;
                            if (existing.Tthai == 2)
                            {
                                orig.Tthai = 4;
                                orig.IsNotForDeclaration = true;
                            }
                            else if (existing.Tthai == 3)
                            {
                                orig.Tthai = 5;
                            }
                        }
                    }

                    // Đồng thời tự động cập nhật trạng thái NCC nếu có sẵn trong bảng Suppliers
                    if (existing.InvoiceType == "PURCHASE" && !string.IsNullOrWhiteSpace(existing.Nbmst))
                    {
                        var sup = _cache.Suppliers.FirstOrDefault(s =>
                            s.CompanyTaxCode.Equals(compMst, StringComparison.OrdinalIgnoreCase) &&
                            s.Mst.Equals(existing.Nbmst.Trim(), StringComparison.OrdinalIgnoreCase));
                        if (sup != null)
                        {
                            existing.TrangThaiHoatDongNNT = sup.Status;
                            existing.IsErrorInvoice = sup.IsRisky;
                        }
                    }
                }

                SaveToDisk();
                return (inserted, updated);
            }
            finally { _lock.Release(); }
        }

        public async Task<List<FdiInvoice>> QueryInvoicesAsync(InvoiceFilterQuery q)
        {
            await _lock.WaitAsync();
            try
            {
                var query = _cache.Invoices.Where(i =>
                    i.CompanyTaxCode.Equals(q.CompanyTaxCode.Trim(), StringComparison.OrdinalIgnoreCase) &&
                    i.InvoiceType.Equals(q.InvoiceType.Trim(), StringComparison.OrdinalIgnoreCase));

                if (q.DateFrom.HasValue)
                    query = query.Where(i => i.Tdlap.Date >= q.DateFrom.Value.Date);
                if (q.DateTo.HasValue)
                    query = query.Where(i => i.Tdlap.Date <= q.DateTo.Value.Date);
                if (q.Tthai.HasValue)
                    query = query.Where(i => i.Tthai == q.Tthai.Value);
                if (q.Ttxly.HasValue)
                    query = query.Where(i => i.Ttxly == q.Ttxly.Value);
                if (!string.IsNullOrWhiteSpace(q.Khmshdon))
                    query = query.Where(i => i.Khmshdon.Equals(q.Khmshdon.Trim(), StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrWhiteSpace(q.Khhdon))
                    query = query.Where(i => i.Khhdon.Contains(q.Khhdon.Trim(), StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrWhiteSpace(q.Shdon))
                {
                    string s = NormalizeInvoiceNumber(q.Shdon);
                    query = query.Where(i => NormalizeInvoiceNumber(i.Shdon).Contains(s, StringComparison.OrdinalIgnoreCase));
                }
                if (!string.IsNullOrWhiteSpace(q.PartnerMst))
                {
                    string mst = q.PartnerMst.Trim();
                    query = query.Where(i => q.InvoiceType == "PURCHASE"
                        ? i.Nbmst.Contains(mst, StringComparison.OrdinalIgnoreCase)
                        : (i.Nmmst ?? "").Contains(mst, StringComparison.OrdinalIgnoreCase));
                }
                if (!string.IsNullOrWhiteSpace(q.BuyerCccd))
                {
                    string cccd = q.BuyerCccd.Trim();
                    query = query.Where(i => (i.Nmcmnd ?? "").Contains(cccd, StringComparison.OrdinalIgnoreCase));
                }
                if (q.OnlyUyNhiem == true)
                    query = query.Where(i => i.IsUyNhiem);
                if (!string.IsNullOrWhiteSpace(q.SearchText))
                {
                    string k = q.SearchText.Trim();
                    query = query.Where(i =>
                        i.Shdon.Contains(k, StringComparison.OrdinalIgnoreCase) ||
                        i.Khhdon.Contains(k, StringComparison.OrdinalIgnoreCase) ||
                        i.Nbmst.Contains(k, StringComparison.OrdinalIgnoreCase) ||
                        i.Nbten.Contains(k, StringComparison.OrdinalIgnoreCase) ||
                        (i.Nmmst ?? "").Contains(k, StringComparison.OrdinalIgnoreCase) ||
                        (i.Nmten ?? "").Contains(k, StringComparison.OrdinalIgnoreCase));
                }

                return query.OrderByDescending(i => i.Tdlap).ThenByDescending(i => i.Shdon).ToList();
            }
            finally { _lock.Release(); }
        }

        public async Task<FdiInvoice?> GetInvoiceByIdAsync(string id)
        {
            await _lock.WaitAsync();
            try { return _cache.Invoices.FirstOrDefault(i => i.Id == id); }
            finally { _lock.Release(); }
        }

        public async Task<bool> UpdateInvoiceFlagsAsync(string id, UpdateFlagsPayload payload)
        {
            await _lock.WaitAsync();
            try
            {
                var inv = _cache.Invoices.FirstOrDefault(i => i.Id == id);
                if (inv == null) return false;
                if (payload.IsTuChoiKeKhai.HasValue) inv.IsTuChoiKeKhai = payload.IsTuChoiKeKhai.Value;
                if (payload.IsKhongDuDieuKienKhauTru.HasValue) inv.IsKhongDuDieuKienKhauTru = payload.IsKhongDuDieuKienKhauTru.Value;
                if (payload.IsNotForDeclaration.HasValue) inv.IsNotForDeclaration = payload.IsNotForDeclaration.Value;
                if (payload.GhiChu != null) inv.GhiChu = payload.GhiChu;
                inv.UpdatedAt = DateTime.UtcNow;
                SaveToDisk();
                return true;
            }
            finally { _lock.Release(); }
        }

        public async Task<bool> DeleteInvoiceAsync(string id)
        {
            await _lock.WaitAsync();
            try
            {
                int count = _cache.Invoices.RemoveAll(i => i.Id == id);
                if (count > 0) SaveToDisk();
                return count > 0;
            }
            finally { _lock.Release(); }
        }

        public async Task<int> DeleteSyncDataAsync(string companyTaxCode, string? invoiceType, DateTime? from, DateTime? to)
        {
            await _lock.WaitAsync();
            try
            {
                int removed = _cache.Invoices.RemoveAll(i =>
                    i.CompanyTaxCode.Equals(companyTaxCode.Trim(), StringComparison.OrdinalIgnoreCase) &&
                    (string.IsNullOrWhiteSpace(invoiceType) || invoiceType == "ALL" || i.InvoiceType == invoiceType) &&
                    (!from.HasValue || i.Tdlap.Date >= from.Value.Date) &&
                    (!to.HasValue || i.Tdlap.Date <= to.Value.Date));
                if (removed > 0) SaveToDisk();
                return removed;
            }
            finally { _lock.Release(); }
        }

        public async Task<int> SyncSuppliersFromPurchaseInvoicesAsync(string companyTaxCode, DateTime? from = null, DateTime? to = null)
        {
            await _lock.WaitAsync();
            try
            {
                string compMst = companyTaxCode.Trim();
                var groups = _cache.Invoices
                    .Where(i => i.CompanyTaxCode.Equals(compMst, StringComparison.OrdinalIgnoreCase)
                             && i.InvoiceType == "PURCHASE"
                             && !string.IsNullOrWhiteSpace(i.Nbmst)
                             && (!from.HasValue || i.Tdlap.Date >= from.Value.Date)
                             && (!to.HasValue || i.Tdlap.Date <= to.Value.Date))
                    .GroupBy(i => i.Nbmst.Trim(), StringComparer.OrdinalIgnoreCase);

                int addedOrUpdated = 0;
                foreach (var g in groups)
                {
                    var sample = g.OrderByDescending(x => x.Tdlap).First();
                    var sup = _cache.Suppliers.FirstOrDefault(s =>
                        s.CompanyTaxCode.Equals(compMst, StringComparison.OrdinalIgnoreCase) &&
                        s.Mst.Equals(g.Key, StringComparison.OrdinalIgnoreCase));

                    if (sup == null)
                    {
                        _cache.Suppliers.Add(new SupplierInfo
                        {
                            CompanyTaxCode = compMst,
                            Mst = g.Key,
                            Name = sample.Nbten,
                            Address = sample.Nbdchi,
                            Status = string.IsNullOrWhiteSpace(sample.TrangThaiHoatDongNNT) ? "Chưa kiểm tra" : sample.TrangThaiHoatDongNNT,
                            StatusChecked = !string.IsNullOrWhiteSpace(sample.TrangThaiHoatDongNNT),
                            InvoiceCount = g.Count(),
                            TotalAmount = g.Sum(x => x.Tgtttbso),
                            UpdatedAt = DateTime.UtcNow
                        });
                    }
                    else
                    {
                        if (string.IsNullOrWhiteSpace(sup.Name)) sup.Name = sample.Nbten;
                        if (string.IsNullOrWhiteSpace(sup.Address)) sup.Address = sample.Nbdchi;
                        sup.InvoiceCount = g.Count();
                        sup.TotalAmount = g.Sum(x => x.Tgtttbso);
                    }
                    addedOrUpdated++;
                }

                SaveToDisk();
                return addedOrUpdated;
            }
            finally { _lock.Release(); }
        }

        public async Task<List<SupplierInfo>> GetSuppliersAsync(string companyTaxCode, string? search = null)
        {
            await _lock.WaitAsync();
            try
            {
                string compMst = companyTaxCode.Trim();
                var list = _cache.Suppliers.Where(s => s.CompanyTaxCode.Equals(compMst, StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrWhiteSpace(search))
                {
                    string k = search.Trim();
                    list = list.Where(s =>
                        s.Mst.Contains(k, StringComparison.OrdinalIgnoreCase) ||
                        (s.Name ?? "").Contains(k, StringComparison.OrdinalIgnoreCase));
                }
                return list.OrderBy(s => s.StatusChecked).ThenByDescending(s => s.UpdatedAt).ToList();
            }
            finally { _lock.Release(); }
        }

        public async Task UpdateSupplierResultAsync(string companyTaxCode, SupplierInfo updatedSup)
        {
            await _lock.WaitAsync();
            try
            {
                string compMst = companyTaxCode.Trim();
                var sup = _cache.Suppliers.FirstOrDefault(s =>
                    s.CompanyTaxCode.Equals(compMst, StringComparison.OrdinalIgnoreCase) &&
                    s.Mst.Equals(updatedSup.Mst.Trim(), StringComparison.OrdinalIgnoreCase));

                if (sup != null)
                {
                    sup.NewMst = updatedSup.NewMst ?? sup.NewMst;
                    if (!string.IsNullOrWhiteSpace(updatedSup.Name)) sup.Name = updatedSup.Name;
                    if (!string.IsNullOrWhiteSpace(updatedSup.Address)) sup.Address = updatedSup.Address;
                    sup.Status = updatedSup.Status;
                    sup.StatusChecked = updatedSup.StatusChecked;
                    sup.IsRisky = updatedSup.IsRisky;
                    sup.UpdatedAt = DateTime.UtcNow;
                }

                foreach (var inv in _cache.Invoices.Where(i =>
                    i.CompanyTaxCode.Equals(compMst, StringComparison.OrdinalIgnoreCase) &&
                    i.InvoiceType == "PURCHASE" &&
                    i.Nbmst.Equals(updatedSup.Mst.Trim(), StringComparison.OrdinalIgnoreCase)))
                {
                    inv.TrangThaiHoatDongNNT = updatedSup.Status;
                    inv.IsErrorInvoice = updatedSup.IsRisky;
                }

                SaveToDisk();
            }
            finally { _lock.Release(); }
        }

        public async Task AddSyncHistoryAsync(SyncHistoryRecord log)
        {
            await _lock.WaitAsync();
            try
            {
                _cache.SyncHistories.Insert(0, log);
                if (_cache.SyncHistories.Count > 200)
                    _cache.SyncHistories = _cache.SyncHistories.Take(200).ToList();
                SaveToDisk();
            }
            finally { _lock.Release(); }
        }

        public async Task<List<SyncHistoryRecord>> GetSyncHistoriesAsync(string companyTaxCode)
        {
            await _lock.WaitAsync();
            try
            {
                return _cache.SyncHistories
                    .Where(h => h.CompanyTaxCode.Equals(companyTaxCode.Trim(), StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(h => h.CreatedAt)
                    .ToList();
            }
            finally { _lock.Release(); }
        }

        public async Task<string> GetAmisConnectionStringAsync()
        {
            await _lock.WaitAsync();
            try { return _cache.AmisSqlConnectionString; }
            finally { _lock.Release(); }
        }
    }
}
