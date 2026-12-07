using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services
{
    /// <summary>
    /// Kho lưu trữ cục bộ (không cần cài PostgreSQL hay mật khẩu), giữ nguyên 100% logic & cấu trúc bảng của FDI.
    /// </summary>
    public partial class LocalJsonFdiRepository : IEInvoiceRepository, ITaxDocumentRepository
    {
        private partial class LocalDbSnapshot
        {
            public List<CompanyAccountEntity> Companies { get; set; } = new();
            public List<FdiInvoiceEntity> Invoices { get; set; } = new();
            public List<NhaCungCapEntity> Suppliers { get; set; } = new();
            public List<SyncHistoryEntity> SyncHistories { get; set; } = new();
        }

        private readonly string _dbPath;
        private readonly SemaphoreSlim _lock = new(1, 1);
        private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
        private LocalDbSnapshot _db;

        public LocalJsonFdiRepository(string? customDbPath = null)
        {
            if (string.IsNullOrWhiteSpace(customDbPath))
            {
                string dir = Path.Combine(AppContext.BaseDirectory, "Data");
                Directory.CreateDirectory(dir);
                _dbPath = Path.Combine(dir, "fdi_local_db.json");
            }
            else
            {
                string? dir = Path.GetDirectoryName(customDbPath);
                if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
                _dbPath = customDbPath;
            }

            _db = LoadFromDisk();
        }

        private LocalDbSnapshot LoadFromDisk()
        {
            if (!File.Exists(_dbPath)) return new LocalDbSnapshot();
            try
            {
                var snapshot = JsonSerializer.Deserialize<LocalDbSnapshot>(File.ReadAllText(_dbPath)) ?? new LocalDbSnapshot();
                // A portable copy can be extracted anywhere. Prefer its own XML files over
                // absolute FolderUrl values saved on the machine that created the copy.
                string? dataDirectory = Path.GetDirectoryName(_dbPath);
                string? appDirectory = dataDirectory == null ? null : Path.GetDirectoryName(dataDirectory);
                if (appDirectory != null)
                {
                    foreach (var invoice in snapshot.Invoices)
                    {
                        if (string.IsNullOrWhiteSpace(invoice.FolderUrl) || string.IsNullOrWhiteSpace(invoice.FileName)) continue;
                        string saved = invoice.FolderUrl.Replace('/', '\\');
                        const string marker = "\\XmlStorage\\";
                        int markerAt = saved.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                        if (markerAt < 0) continue;
                        string relative = saved[(markerAt + 1)..];
                        string localDirectory = Path.Combine(appDirectory, relative);
                        if (File.Exists(Path.Combine(localDirectory, invoice.FileName)))
                            invoice.FolderUrl = localDirectory;
                    }
                }
                return snapshot;
            }
            catch
            {
                return new LocalDbSnapshot();
            }
        }

        private void SaveToDisk()
        {
            string tmp = _dbPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_db, JsonOpts));
            File.Move(tmp, _dbPath, overwrite: true);
        }

        public Task<bool> TestConnectionAsync() => Task.FromResult(true);

        public async Task<List<CompanyAccountEntity>> GetCompaniesAsync()
        {
            await _lock.WaitAsync();
            try { return _db.Companies.OrderBy(c => c.TaxCode).ToList(); }
            finally { _lock.Release(); }
        }

        public async Task<CompanyAccountEntity> UpsertCompanyAsync(CompanyAccountEntity comp)
        {
            await _lock.WaitAsync();
            try
            {
                string tax = comp.TaxCode.Trim();
                var existing = _db.Companies.FirstOrDefault(c => c.TaxCode.Equals(tax, StringComparison.OrdinalIgnoreCase));
                if (existing == null)
                {
                    if (string.IsNullOrWhiteSpace(comp.Id)) comp.Id = Guid.NewGuid().ToString("N");
                    comp.TaxCode = tax;
                    _db.Companies.Add(comp);
                    existing = comp;
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(comp.CompanyName)) existing.CompanyName = comp.CompanyName.Trim();
                    if (!string.IsNullOrWhiteSpace(comp.GdtUsername)) existing.GdtUsername = comp.GdtUsername.Trim();
                    if (!string.IsNullOrWhiteSpace(comp.TdtUsername)) existing.TdtUsername = comp.TdtUsername.Trim();
                    if (!string.IsNullOrWhiteSpace(comp.TdtPassword)) existing.TdtPassword = comp.TdtPassword;
                    if (!string.IsNullOrWhiteSpace(comp.CompanyType)) existing.CompanyType = comp.CompanyType.Trim().ToUpperInvariant();
                    if (!string.IsNullOrWhiteSpace(comp.SavedToken))
                    {
                        existing.SavedToken = comp.SavedToken.Trim();
                        existing.TokenUpdatedAt = DateTime.UtcNow;
                    }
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
                var comp = _db.Companies.FirstOrDefault(c => c.TaxCode.Equals(taxCode.Trim(), StringComparison.OrdinalIgnoreCase));
                if (comp != null)
                {
                    comp.SavedToken = token.Trim();
                    comp.TokenUpdatedAt = DateTime.UtcNow;
                    SaveToDisk();
                }
            }
            finally { _lock.Release(); }
        }

        public async Task<(int Inserted, int Updated)> UpsertInvoicesAsync(string companyTaxCode, IEnumerable<FdiInvoiceEntity> incoming)
        {
            await _lock.WaitAsync();
            try
            {
                int inserted = 0, updated = 0;
                string compMst = companyTaxCode.Trim();

                foreach (var inv in incoming)
                {
                    inv.CompanyTaxCode = compMst;
                    if (inv.Tthai == 4 || inv.Tthai == 6) inv.IsNotForDeclaration = true;

                    if (inv.InvoiceType == "PURCHASE" && !string.IsNullOrWhiteSpace(inv.Nbmst))
                    {
                        var sup = _db.Suppliers.FirstOrDefault(s => s.Mst.Equals(inv.Nbmst.Trim(), StringComparison.OrdinalIgnoreCase) && s.StatusChecked);
                        if (sup != null)
                        {
                            inv.TrangThaiHoatDongNNT = sup.Status;
                            inv.IsErrorInvoice = PostgresFdiRepository.IsRiskyStatus(sup.Status);
                        }
                    }

                    var existing = _db.Invoices.FirstOrDefault(x =>
                        x.CompanyTaxCode.Equals(compMst, StringComparison.OrdinalIgnoreCase) &&
                        x.InvoiceType.Equals(inv.InvoiceType, StringComparison.OrdinalIgnoreCase) &&
                        x.Khmshdon == inv.Khmshdon &&
                        string.Equals(x.Khhdon ?? "", inv.Khhdon ?? "", StringComparison.OrdinalIgnoreCase) &&
                        x.Shdon == inv.Shdon &&
                        string.Equals(x.Nbmst ?? "", inv.Nbmst ?? "", StringComparison.OrdinalIgnoreCase));

                    if (existing == null)
                    {
                        if (string.IsNullOrWhiteSpace(inv.Id)) inv.Id = Guid.NewGuid().ToString();
                        inv.CreatedAt = DateTime.UtcNow;
                        inv.UpdatedAt = DateTime.UtcNow;
                        _db.Invoices.Add(inv);
                        existing = inv;
                        inserted++;
                    }
                    else
                    {
                        existing.Tdlap = inv.Tdlap ?? existing.Tdlap;
                        existing.Nky = NullIfEmpty(inv.Nky) ?? existing.Nky;
                        existing.Mhdon = NullIfEmpty(inv.Mhdon) ?? existing.Mhdon;
                        existing.Nbten = NullIfEmpty(inv.Nbten) ?? existing.Nbten;
                        existing.Nbmst = NullIfEmpty(inv.Nbmst) ?? existing.Nbmst;
                        existing.Nbdchi = NullIfEmpty(inv.Nbdchi) ?? existing.Nbdchi;
                        existing.Nmten = NullIfEmpty(inv.Nmten) ?? existing.Nmten;
                        existing.Nmtnmua = NullIfEmpty(inv.Nmtnmua) ?? existing.Nmtnmua;
                        existing.Nmmst = NullIfEmpty(inv.Nmmst) ?? existing.Nmmst;
                        existing.Nmdchi = NullIfEmpty(inv.Nmdchi) ?? existing.Nmdchi;
                        existing.Nmcmnd = NullIfEmpty(inv.Nmcmnd) ?? existing.Nmcmnd;
                        existing.Tthai = inv.Tthai;
                        existing.Ttxly = inv.Ttxly;
                        existing.Tgtcthue = inv.Tgtcthue ?? existing.Tgtcthue;
                        existing.Tgtthue = inv.Tgtthue ?? existing.Tgtthue;
                        existing.Tgtttbso = inv.Tgtttbso ?? existing.Tgtttbso;
                        existing.Tgtphi = inv.Tgtphi ?? existing.Tgtphi;
                        existing.Ttcktmai = inv.Ttcktmai ?? existing.Ttcktmai;
                        existing.Khmshdgoc = NullIfEmpty(inv.Khmshdgoc) ?? existing.Khmshdgoc;
                        existing.Khhdgoc = NullIfEmpty(inv.Khhdgoc) ?? existing.Khhdgoc;
                        existing.Shdgoc = inv.Shdgoc ?? existing.Shdgoc;
                        existing.FileName = NullIfEmpty(inv.FileName) ?? existing.FileName;
                        existing.FolderUrl = NullIfEmpty(inv.FolderUrl) ?? existing.FolderUrl;
                        existing.Thttoan = NullIfEmpty(inv.Thttoan) ?? existing.Thttoan;
                        existing.TraCuuUrl = NullIfEmpty(inv.TraCuuUrl) ?? existing.TraCuuUrl;
                        existing.TraCuuKey = NullIfEmpty(inv.TraCuuKey) ?? existing.TraCuuKey;
                        existing.Ngcnhat = NullIfEmpty(inv.Ngcnhat) ?? existing.Ngcnhat;
                        existing.Cqtcks = NullIfEmpty(inv.Cqtcks) ?? existing.Cqtcks;
                        existing.RelativeInvoiceGroupId = NullIfEmpty(inv.RelativeInvoiceGroupId) ?? existing.RelativeInvoiceGroupId;
                        if (inv.RelativeInvoices.Count > 0) existing.RelativeInvoices = inv.RelativeInvoices;
                        if (inv.Tthai == 4 || inv.Tthai == 6) existing.IsNotForDeclaration = true;
                        if (inv.Lines.Count > 0) existing.Lines = inv.Lines;
                        existing.UpdatedAt = DateTime.UtcNow;
                        updated++;
                    }

                    InvoiceStateMachine.ApplyInMemoryStateTransitions(_db.Invoices, existing);
                }

                SaveToDisk();
                return (inserted, updated);
            }
            finally { _lock.Release(); }
        }

        private IEnumerable<FdiInvoiceEntity> FilterInvoicesCore(InvoiceFilter f)
        {
            var q = _db.Invoices.Where(i =>
                i.CompanyTaxCode.Equals(f.CompanyTaxCode.Trim(), StringComparison.OrdinalIgnoreCase) &&
                i.InvoiceType.Equals(f.InvoiceType.Trim(), StringComparison.OrdinalIgnoreCase));

            if (f.DateFrom.HasValue) q = q.Where(i => i.Tdlap.HasValue && i.Tdlap.Value.Date >= f.DateFrom.Value.Date);
            if (f.DateTo.HasValue) q = q.Where(i => i.Tdlap.HasValue && i.Tdlap.Value.Date <= f.DateTo.Value.Date);
            if (!string.IsNullOrWhiteSpace(f.PartnerMst))
            {
                string m = f.PartnerMst.Trim();
                q = q.Where(i => ((f.InvoiceType.Equals("PURCHASE", StringComparison.OrdinalIgnoreCase) ? i.Nbmst : i.Nmmst) ?? "")
                    .Contains(m, StringComparison.OrdinalIgnoreCase));
            }
            if (!string.IsNullOrWhiteSpace(f.BuyerCccd))
                q = q.Where(i => (i.Nmcmnd ?? "").Contains(f.BuyerCccd.Trim(), StringComparison.OrdinalIgnoreCase));
            if (f.Tthai.HasValue) q = q.Where(i => i.Tthai == f.Tthai.Value);
            if (f.Ttxly.HasValue) q = q.Where(i => i.Ttxly == f.Ttxly.Value);
            if (f.Khmshdon.HasValue) q = q.Where(i => i.Khmshdon == f.Khmshdon.Value);
            if (!string.IsNullOrWhiteSpace(f.Khhdon))
                q = q.Where(i => (i.Khhdon ?? "").Contains(f.Khhdon.Trim(), StringComparison.OrdinalIgnoreCase));
            if (f.Shdon.HasValue) q = q.Where(i => i.Shdon == f.Shdon.Value);
            if (f.OnlyUyNhiem == true) q = q.Where(i => i.Tchat == 2);
            return q;
        }

        public async Task<(List<FdiInvoiceEntity> Items, int TotalCount)> QueryInvoicesAsync(InvoiceFilter f, bool includeLines = false)
        {
            await _lock.WaitAsync();
            try
            {
                var ordered = FilterInvoicesCore(f)
                    .OrderByDescending(i => i.Tdlap).ThenByDescending(i => i.Shdon).ThenByDescending(i => i.Id).ToList();
                int total = ordered.Count;
                var page = ordered.Skip(Math.Max(0, f.Offset)).Take(f.Limit > 0 ? f.Limit : 50).ToList();
                return (page, total);
            }
            finally { _lock.Release(); }
        }

        public async Task<InvoiceSummaryTotals> QueryInvoiceTotalsAsync(InvoiceFilter f)
        {
            await _lock.WaitAsync();
            try
            {
                var list = FilterInvoicesCore(f).ToList();
                return new InvoiceSummaryTotals
                {
                    TotalCount = list.Count,
                    TotalPreTax = list.Sum(i => i.Tgtcthue ?? 0),
                    TotalTax = list.Sum(i => i.Tgtthue ?? 0),
                    TotalGrand = list.Sum(i => i.Tgtttbso ?? 0)
                };
            }
            finally { _lock.Release(); }
        }

        public async Task<List<FdiInvoiceEntity>> QueryRelatedInvoicesAsync(string companyTaxCode,
            string invoiceType, IReadOnlyCollection<string> anchorIds)
        {
            await _lock.WaitAsync();
            try
            {
                var anchors = _db.Invoices.Where(x => anchorIds.Contains(x.Id) &&
                    x.CompanyTaxCode.Equals(companyTaxCode, StringComparison.OrdinalIgnoreCase) &&
                    x.InvoiceType.Equals(invoiceType, StringComparison.OrdinalIgnoreCase)).ToList();
                return _db.Invoices.Where(x =>
                    x.CompanyTaxCode.Equals(companyTaxCode, StringComparison.OrdinalIgnoreCase) &&
                    x.InvoiceType.Equals(invoiceType, StringComparison.OrdinalIgnoreCase) &&
                    anchors.Any(a =>
                        (!string.IsNullOrWhiteSpace(a.RelativeInvoiceGroupId) &&
                         a.RelativeInvoiceGroupId == x.RelativeInvoiceGroupId) ||
                        (a.Nbmst == x.Nbmst &&
                         ((x.Shdgoc == a.Shdon &&
                           (string.IsNullOrWhiteSpace(x.Khmshdgoc) || x.Khmshdgoc == a.Khmshdon.ToString()) &&
                           (string.IsNullOrWhiteSpace(x.Khhdgoc) || x.Khhdgoc == a.Khhdon)) ||
                          (a.Shdgoc == x.Shdon &&
                           (string.IsNullOrWhiteSpace(a.Khmshdgoc) || a.Khmshdgoc == x.Khmshdon.ToString()) &&
                           (string.IsNullOrWhiteSpace(a.Khhdgoc) || a.Khhdgoc == x.Khhdon))))))
                    .OrderBy(x => x.Tdlap).ThenBy(x => x.Shdon).ToList();
            }
            finally { _lock.Release(); }
        }

        public async Task<FdiInvoiceEntity?> GetInvoiceByIdAsync(string id)
        {
            await _lock.WaitAsync();
            try { return _db.Invoices.FirstOrDefault(i => i.Id == id); }
            finally { _lock.Release(); }
        }

        public async Task<List<FlatInvoiceLineDto>> QueryFlatLinesAsync(InvoiceFilter f)
        {
            var (items, _) = await QueryInvoicesAsync(new InvoiceFilter
            {
                CompanyTaxCode = f.CompanyTaxCode,
                InvoiceType = f.InvoiceType,
                DateFrom = f.DateFrom,
                DateTo = f.DateTo,
                Shdon = f.Shdon,
                Khhdon = f.Khhdon,
                Limit = 5000
            }, includeLines: true);

            var flat = new List<FlatInvoiceLineDto>();
            foreach (var inv in items)
            {
                foreach (var l in inv.Lines.OrderBy(x => x.Stt ?? 0))
                {
                    flat.Add(new FlatInvoiceLineDto
                    {
                        InvoiceId = inv.Id,
                        InvoiceType = inv.InvoiceType,
                        Khmshdon = inv.Khmshdon,
                        Khhdon = inv.Khhdon,
                        Shdon = inv.Shdon,
                        Tdlap = inv.Tdlap,
                        Nbmst = inv.Nbmst,
                        Nbten = inv.Nbten,
                        Nmmst = inv.Nmmst,
                        Nmten = inv.Nmten ?? inv.Nmtnmua,
                        Stt = l.Stt,
                        Tchat = l.Tchat,
                        Mhhdvu = l.Mhhdvu,
                        Ten = l.Ten,
                        Dvtinh = l.Dvtinh,
                        Sluong = l.Sluong,
                        Dgia = l.Dgia,
                        Thtien = l.Thtien,
                        Ltsuat = l.Ltsuat,
                        Tthue = l.Tthue,
                        TrangThaiHoatDongNNT = inv.TrangThaiHoatDongNNT
                    });
                }
            }
            return flat;
        }

        public async Task<(List<FlatInvoiceLineDto> Items, int TotalCount)> QueryFlatLinesPagedAsync(InvoiceFilter f)
        {
            await _lock.WaitAsync();
            try
            {
                var orderedInvoices = FilterInvoicesCore(f)
                    .OrderByDescending(i => i.Tdlap).ThenByDescending(i => i.Shdon).ThenByDescending(i => i.Id)
                    .ToList();

                var allFlat = new List<FlatInvoiceLineDto>();
                foreach (var inv in orderedInvoices)
                {
                    foreach (var l in inv.Lines.OrderBy(x => x.Stt ?? 0))
                    {
                        allFlat.Add(new FlatInvoiceLineDto
                        {
                            InvoiceId = inv.Id,
                            InvoiceType = inv.InvoiceType,
                            Khmshdon = inv.Khmshdon,
                            Khhdon = inv.Khhdon,
                            Shdon = inv.Shdon,
                            Tdlap = inv.Tdlap,
                            Nbmst = inv.Nbmst,
                            Nbten = inv.Nbten,
                            Nmmst = inv.Nmmst,
                            Nmten = inv.Nmten ?? inv.Nmtnmua,
                            Stt = l.Stt,
                            Tchat = l.Tchat,
                            Mhhdvu = l.Mhhdvu,
                            Ten = l.Ten,
                            Dvtinh = l.Dvtinh,
                            Sluong = l.Sluong,
                            Dgia = l.Dgia,
                            Thtien = l.Thtien,
                            Ltsuat = l.Ltsuat,
                            Tthue = l.Tthue,
                            TrangThaiHoatDongNNT = inv.TrangThaiHoatDongNNT
                        });
                    }
                }

                int total = allFlat.Count;
                int limit = f.Limit > 0 ? f.Limit : 50;
                var page = allFlat.Skip(Math.Max(0, f.Offset)).Take(limit).ToList();
                return (page, total);
            }
            finally { _lock.Release(); }
        }

        public async Task<bool> UpdateInvoiceFlagsAsync(string invoiceId, bool? isTuChoiKeKhai, bool? isKhongDuDkKhauTru, bool? isNotForDeclaration)
        {
            await _lock.WaitAsync();
            try
            {
                var inv = _db.Invoices.FirstOrDefault(i => i.Id == invoiceId);
                if (inv == null) return false;
                if (isTuChoiKeKhai.HasValue) inv.IsTuChoiKeKhai = isTuChoiKeKhai.Value;
                if (isKhongDuDkKhauTru.HasValue) inv.IsKhongDuDieuKienKhauTru = isKhongDuDkKhauTru.Value;
                if (isNotForDeclaration.HasValue) inv.IsNotForDeclaration = isNotForDeclaration.Value;
                inv.UpdatedAt = DateTime.UtcNow;
                SaveToDisk();
                return true;
            }
            finally { _lock.Release(); }
        }

        public async Task<int> ExtractSuppliersFromInvoicesAsync(string companyTaxCode, DateTime? from = null, DateTime? to = null)
        {
            await _lock.WaitAsync();
            try
            {
                var groups = _db.Invoices
                    .Where(i => i.CompanyTaxCode.Equals(companyTaxCode.Trim(), StringComparison.OrdinalIgnoreCase)
                             && i.InvoiceType == "PURCHASE"
                             && !string.IsNullOrWhiteSpace(i.Nbmst)
                             && (!from.HasValue || (i.Tdlap.HasValue && i.Tdlap.Value.Date >= from.Value.Date))
                             && (!to.HasValue || (i.Tdlap.HasValue && i.Tdlap.Value.Date <= to.Value.Date)))
                    .GroupBy(i => i.Nbmst!.Trim(), StringComparer.OrdinalIgnoreCase);

                int count = 0;
                foreach (var g in groups)
                {
                    var sample = g.First();
                    var sup = _db.Suppliers.FirstOrDefault(s => s.Mst.Equals(g.Key, StringComparison.OrdinalIgnoreCase));
                    if (sup == null)
                    {
                        _db.Suppliers.Add(new NhaCungCapEntity
                        {
                            Mst = g.Key,
                            Name = sample.Nbten,
                            Address = sample.Nbdchi,
                            Status = "Chưa kiểm tra",
                            StatusChecked = false
                        });
                    }
                    else
                    {
                        if (string.IsNullOrWhiteSpace(sup.Name)) sup.Name = sample.Nbten;
                        if (string.IsNullOrWhiteSpace(sup.Address)) sup.Address = sample.Nbdchi;
                    }
                    count++;
                }

                SaveToDisk();
                return count;
            }
            finally { _lock.Release(); }
        }

        public async Task<List<string>> GetPurchaseSellerTaxCodesAsync(string companyTaxCode, DateTime? from = null, DateTime? to = null)
        {
            await _lock.WaitAsync();
            try
            {
                return _db.Invoices
                    .Where(i => i.CompanyTaxCode.Equals(companyTaxCode.Trim(), StringComparison.OrdinalIgnoreCase)
                             && i.InvoiceType == "PURCHASE"
                             && !string.IsNullOrWhiteSpace(i.Nbmst)
                             && (!from.HasValue || (i.Tdlap.HasValue && i.Tdlap.Value.Date >= from.Value.Date))
                             && (!to.HasValue || (i.Tdlap.HasValue && i.Tdlap.Value.Date <= to.Value.Date)))
                    .Select(i => i.Nbmst!.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            finally { _lock.Release(); }
        }

        public async Task<Dictionary<string, NhaCungCapEntity>> GetSuppliersByTaxCodesAsync(IReadOnlyCollection<string> taxCodes)
        {
            await _lock.WaitAsync();
            try
            {
                var set = taxCodes.Select(t => t.Trim()).Where(t => t.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
                return _db.Suppliers
                    .Where(s => set.Contains(s.Mst.Trim()))
                    .GroupBy(s => s.Mst.Trim(), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            }
            finally { _lock.Release(); }
        }

        public async Task<List<NhaCungCapEntity>> GetSuppliersAsync(string companyTaxCode, string? search = null, DateTime? from = null, DateTime? to = null)
        {
            await _lock.WaitAsync();
            try
            {
                var purchaseStats = _db.Invoices
                    .Where(i => i.CompanyTaxCode.Equals(companyTaxCode.Trim(), StringComparison.OrdinalIgnoreCase)
                             && i.InvoiceType == "PURCHASE"
                             && !string.IsNullOrWhiteSpace(i.Nbmst)
                             && (!from.HasValue || (i.Tdlap.HasValue && i.Tdlap.Value.Date >= from.Value.Date))
                             && (!to.HasValue || (i.Tdlap.HasValue && i.Tdlap.Value.Date <= to.Value.Date)))
                    .GroupBy(i => i.Nbmst!.Trim(), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => (Count: g.Count(), Total: g.Sum(x => x.Tgtttbso ?? 0)), StringComparer.OrdinalIgnoreCase);

                var res = new List<NhaCungCapEntity>();
                foreach (var s in _db.Suppliers)
                {
                    if (!purchaseStats.TryGetValue(s.Mst, out var st)) continue;
                    if (!string.IsNullOrWhiteSpace(search) &&
                        !s.Mst.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase) &&
                        !(s.Name ?? "").Contains(search.Trim(), StringComparison.OrdinalIgnoreCase))
                        continue;

                    res.Add(new NhaCungCapEntity
                    {
                        Id = s.Id,
                        Mst = s.Mst,
                        NewMst = s.NewMst,
                        Name = s.Name,
                        Address = s.Address,
                        Status = s.Status,
                        StatusChecked = s.StatusChecked,
                        InvoiceCount = st.Count,
                        TotalAmount = st.Total,
                        CreatedAt = s.CreatedAt,
                        UpdatedAt = s.UpdatedAt
                    });
                }

                return res.OrderBy(x => x.StatusChecked).ThenByDescending(x => x.UpdatedAt).ToList();
            }
            finally { _lock.Release(); }
        }

        public async Task UpsertSupplierOnlyAsync(NhaCungCapEntity sup)
        {
            await _lock.WaitAsync();
            try
            {
                UpsertSupplierCore(sup);
                SaveToDisk();
            }
            finally { _lock.Release(); }
        }

        public async Task<int> ApplySupplierStatusToInvoicesAsync(string companyTaxCode, DateTime? from = null, DateTime? to = null)
        {
            await _lock.WaitAsync();
            try
            {
                var supMap = _db.Suppliers
                    .GroupBy(s => s.Mst.Trim(), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                int updated = 0;
                foreach (var inv in _db.Invoices.Where(i =>
                    i.CompanyTaxCode.Equals(companyTaxCode.Trim(), StringComparison.OrdinalIgnoreCase) &&
                    i.InvoiceType == "PURCHASE" &&
                    !string.IsNullOrWhiteSpace(i.Nbmst) &&
                    (!from.HasValue || (i.Tdlap.HasValue && i.Tdlap.Value.Date >= from.Value.Date)) &&
                    (!to.HasValue || (i.Tdlap.HasValue && i.Tdlap.Value.Date <= to.Value.Date))))
                {
                    if (!supMap.TryGetValue(inv.Nbmst!.Trim(), out var sup) || string.IsNullOrWhiteSpace(sup.Status))
                        continue;

                    if (!string.Equals(inv.TrangThaiHoatDongNNT, sup.Status, StringComparison.Ordinal))
                    {
                        inv.TrangThaiHoatDongNNT = sup.Status;
                        inv.IsErrorInvoice = PostgresFdiRepository.IsRiskyStatus(sup.Status);
                        inv.UpdatedAt = DateTime.UtcNow;
                        updated++;
                    }
                }

                if (updated > 0) SaveToDisk();
                return updated;
            }
            finally { _lock.Release(); }
        }

        public async Task UpsertSupplierResultAsync(string companyTaxCode, NhaCungCapEntity sup)
        {
            await _lock.WaitAsync();
            try
            {
                UpsertSupplierCore(sup);

                bool risky = PostgresFdiRepository.IsRiskyStatus(sup.Status);
                foreach (var inv in _db.Invoices.Where(i =>
                    i.CompanyTaxCode.Equals(companyTaxCode.Trim(), StringComparison.OrdinalIgnoreCase) &&
                    i.InvoiceType == "PURCHASE" &&
                    string.Equals((i.Nbmst ?? "").Trim(), sup.Mst.Trim(), StringComparison.OrdinalIgnoreCase)))
                {
                    inv.TrangThaiHoatDongNNT = sup.Status;
                    inv.IsErrorInvoice = risky;
                }

                SaveToDisk();
            }
            finally { _lock.Release(); }
        }

        private void UpsertSupplierCore(NhaCungCapEntity sup)
        {
            var existing = _db.Suppliers.FirstOrDefault(s => s.Mst.Equals(sup.Mst.Trim(), StringComparison.OrdinalIgnoreCase));
            if (existing == null)
            {
                sup.UpdatedAt = DateTime.UtcNow;
                _db.Suppliers.Add(sup);
            }
            else
            {
                existing.NewMst = sup.NewMst;
                if (!string.IsNullOrWhiteSpace(sup.Name)) existing.Name = sup.Name;
                if (!string.IsNullOrWhiteSpace(sup.Address)) existing.Address = sup.Address;
                existing.Status = sup.Status;
                existing.StatusChecked = sup.StatusChecked;
                existing.UpdatedAt = DateTime.UtcNow;
            }
        }

        public async Task AddSyncHistoryAsync(SyncHistoryEntity log)
        {
            await _lock.WaitAsync();
            try
            {
                if (string.IsNullOrWhiteSpace(log.Id)) log.Id = Guid.NewGuid().ToString();
                log.CreatedAt ??= DateTime.UtcNow;
                _db.SyncHistories.Insert(0, log);
                SaveToDisk();
            }
            finally { _lock.Release(); }
        }

        public async Task<List<SyncHistoryEntity>> GetSyncHistoriesAsync(string companyTaxCode)
        {
            await _lock.WaitAsync();
            try
            {
                return _db.SyncHistories
                    .Where(h => h.CompanyTaxCode.Equals(companyTaxCode.Trim(), StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(h => h.CreatedAt)
                    .Take(100)
                    .ToList();
            }
            finally { _lock.Release(); }
        }

        private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }
}
