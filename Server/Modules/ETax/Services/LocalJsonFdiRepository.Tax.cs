using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services
{
    public partial class LocalJsonFdiRepository
    {
        private partial class LocalDbSnapshot
        {
            public List<ToKhaiMainEntity> ToKhaiMains { get; set; } = new();
            public List<GiayNopTienEntity> GiayNopTiens { get; set; } = new();
        }

        public async Task<(int Inserted, int Updated)> UpsertToKhaiAsync(string userName, IEnumerable<ToKhaiMainEntity> items)
        {
            if (string.IsNullOrWhiteSpace(userName)) return (0, 0);
            string owner = userName.Trim();

            await _lock.WaitAsync();
            try
            {
                int inserted = 0, updated = 0;
                foreach (var item in items)
                {
                    item.UserName = owner;
                    item.Source = ToKhaiSourceConstants.Normalize(item.Source);
                    string keyToKhaiId = string.IsNullOrWhiteSpace(item.ToKhaiId) ? item.MaGiaoDich : item.ToKhaiId;
                    item.ToKhaiId = keyToKhaiId;

                    var existing = _db.ToKhaiMains.FirstOrDefault(x =>
                        x.UserName.Equals(owner, StringComparison.OrdinalIgnoreCase) &&
                        x.ToKhaiId.Equals(keyToKhaiId, StringComparison.OrdinalIgnoreCase) &&
                        x.Source.Equals(item.Source, StringComparison.OrdinalIgnoreCase));

                    if (existing == null)
                    {
                        if (string.IsNullOrWhiteSpace(item.Id)) item.Id = Guid.NewGuid().ToString();
                        var clone = CloneToKhai(item, item.Id);
                        _db.ToKhaiMains.Add(clone);
                        inserted++;
                    }
                    else
                    {
                        existing.TenTTHC = item.TenTTHC ?? existing.TenTTHC;
                        existing.MaGiaoDich = item.MaGiaoDich;
                        existing.ToKhai = item.ToKhai;
                        existing.KyTinhThue = item.KyTinhThue;
                        existing.LoaiToKhai = item.LoaiToKhai;
                        existing.LanNop = item.LanNop;
                        existing.LanBoSung = item.LanBoSung;
                        existing.NgayNop = item.NgayNop;
                        existing.NoiNop = item.NoiNop;
                        existing.TrangThai = item.TrangThai;
                        if (!string.IsNullOrWhiteSpace(item.FileUrl)) existing.FileUrl = item.FileUrl;

                        existing.ThongBao = (item.ThongBao ?? new()).Select(tb => new ThongBaoEntity
                        {
                            Id = string.IsNullOrWhiteSpace(tb.Id) ? Guid.NewGuid().ToString() : tb.Id,
                            Stt = tb.Stt ?? "",
                            SoThongBao = tb.SoThongBao ?? "",
                            TieuDe = tb.TieuDe ?? "",
                            NgayGui = tb.NgayGui ?? "",
                            NguoiGui = tb.NguoiGui ?? "",
                            FileUrl = tb.FileUrl ?? "",
                            ToKhaiMainId = existing.Id
                        }).ToList();

                        existing.ToKhaiAttachments = (item.ToKhaiAttachments ?? new()).Select(att => new ToKhaiAttachmentEntity
                        {
                            Id = string.IsNullOrWhiteSpace(att.Id) ? Guid.NewGuid().ToString() : att.Id,
                            FileUrl = att.FileUrl ?? "",
                            MaTep = att.MaTep ?? "",
                            MaHso = att.MaHso ?? "",
                            TenTep = att.TenTep ?? "",
                            DinhDangTep = att.DinhDangTep ?? "",
                            NoiDungTep = att.NoiDungTep,
                            EcmId = att.EcmId ?? "",
                            ToKhaiMainId = existing.Id
                        }).ToList();
                        updated++;
                    }
                }

                SaveToDisk();
                return (inserted, updated);
            }
            finally { _lock.Release(); }
        }

        public async Task<List<ToKhaiMainEntity>> QueryToKhaiAsync(ToKhaiFilter f)
        {
            if (string.IsNullOrWhiteSpace(f.UserName)) return new List<ToKhaiMainEntity>();
            var aliases = BuildTaxUserAliases(f.UserName);

            await _lock.WaitAsync();
            try
            {
                IEnumerable<ToKhaiMainEntity> q = _db.ToKhaiMains
                    .Where(x => aliases.Contains((x.UserName ?? "").Trim()));

                if (!string.IsNullOrWhiteSpace(f.Source))
                {
                    string src = ToKhaiSourceConstants.Normalize(f.Source);
                    q = q.Where(x => x.Source.Equals(src, StringComparison.OrdinalIgnoreCase));
                }

                if (!string.IsNullOrWhiteSpace(f.MaGiaoDich))
                {
                    string v = f.MaGiaoDich.Trim();
                    q = q.Where(x => (x.MaGiaoDich ?? "").Contains(v, StringComparison.OrdinalIgnoreCase));
                }

                if (!string.IsNullOrWhiteSpace(f.ToKhai))
                {
                    string v = f.ToKhai.Trim();
                    q = q.Where(x => (x.ToKhai ?? "").Contains(v, StringComparison.OrdinalIgnoreCase));
                }

                if (!string.IsNullOrWhiteSpace(f.KyTinhThue))
                {
                    string v = f.KyTinhThue.Trim();
                    q = q.Where(x =>
                        (x.KyTinhThue ?? "").Contains(v, StringComparison.OrdinalIgnoreCase) &&
                        !(x.KyTinhThue ?? "").Contains("Q" + v, StringComparison.OrdinalIgnoreCase));
                }

                if (!string.IsNullOrWhiteSpace(f.LoaiToKhai))
                {
                    string v = f.LoaiToKhai.Trim();
                    q = q.Where(x => (x.LoaiToKhai ?? "").Contains(v, StringComparison.OrdinalIgnoreCase));
                }

                if (!string.IsNullOrWhiteSpace(f.NoiNop))
                {
                    string v = f.NoiNop.Trim();
                    q = q.Where(x => (x.NoiNop ?? "").Contains(v, StringComparison.OrdinalIgnoreCase));
                }

                if (!string.IsNullOrWhiteSpace(f.TrangThai))
                {
                    string v = f.TrangThai.Trim();
                    q = q.Where(x => (x.TrangThai ?? "").Contains(v, StringComparison.OrdinalIgnoreCase));
                }

                if (f.SearchToKhai != null && f.SearchToKhai.Count > 0)
                {
                    var terms = f.SearchToKhai.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).ToList();
                    if (terms.Count > 0)
                        q = q.Where(x => terms.Any(t => (x.ToKhai ?? "").Contains(t, StringComparison.OrdinalIgnoreCase)));
                }

                if (f.SearchTrangThai != null && f.SearchTrangThai.Count > 0)
                {
                    var terms = f.SearchTrangThai.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).ToList();
                    if (terms.Count > 0)
                        q = q.Where(x => terms.Any(t => (x.TrangThai ?? "").Contains(t, StringComparison.OrdinalIgnoreCase)));
                }

                if (f.NgayNopFrom.HasValue)
                    q = q.Where(x => x.NgayNop >= f.NgayNopFrom.Value.Date);

                if (f.NgayNopTo.HasValue)
                    q = q.Where(x => x.NgayNop <= f.NgayNopTo.Value.Date.AddDays(1).AddTicks(-1));

                return q.OrderBy(x => x.NgayNop).Select(x => CloneToKhai(x, x.Id)).ToList();
            }
            finally { _lock.Release(); }
        }

        public async Task<ToKhaiMainEntity?> GetToKhaiByIdAsync(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            await _lock.WaitAsync();
            try
            {
                var found = _db.ToKhaiMains.FirstOrDefault(x => x.Id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase));
                return found == null ? null : CloneToKhai(found, found.Id);
            }
            finally { _lock.Release(); }
        }

        public async Task<(int Inserted, int Updated)> UpsertGiayNopTienAsync(string userName, IEnumerable<GiayNopTienEntity> items)
        {
            if (string.IsNullOrWhiteSpace(userName)) return (0, 0);
            string owner = userName.Trim();

            await _lock.WaitAsync();
            try
            {
                int inserted = 0, updated = 0;
                foreach (var item in items)
                {
                    item.UserName = owner;
                    var existing = _db.GiayNopTiens.FirstOrDefault(x =>
                        x.UserName.Equals(owner, StringComparison.OrdinalIgnoreCase) &&
                        x.MaGiaoDich.Equals(item.MaGiaoDich, StringComparison.OrdinalIgnoreCase));

                    if (existing == null)
                    {
                        if (string.IsNullOrWhiteSpace(item.Id)) item.Id = Guid.NewGuid().ToString();
                        _db.GiayNopTiens.Add(CloneGnt(item));
                        inserted++;
                    }
                    else
                    {
                        existing.CtuId = item.CtuId;
                        existing.HinhThucNop = item.HinhThucNop;
                        existing.LanNop = item.LanNop;
                        existing.LoaiTien = item.LoaiTien;
                        existing.MaGiaoDichDs = item.MaGiaoDichDs;
                        existing.NganHang = item.NganHang;
                        existing.NgayGuiGNT = item.NgayGuiGNT;
                        existing.NgayLapGNT = item.NgayLapGNT;
                        existing.NgayNopDsChiTiet = item.NgayNopDsChiTiet;
                        existing.NgayNopThue = item.NgayNopThue;
                        existing.SoChungTu = item.SoChungTu;
                        existing.SoGnt = item.SoGnt;
                        existing.SoTien = item.SoTien;
                        existing.TaiKhoanNganHang = item.TaiKhoanNganHang;
                        existing.TrangThai = item.TrangThai;
                        if (!string.IsNullOrWhiteSpace(item.FileUrl)) existing.FileUrl = item.FileUrl;
                        updated++;
                    }
                }

                SaveToDisk();
                return (inserted, updated);
            }
            finally { _lock.Release(); }
        }

        public async Task<List<GiayNopTienEntity>> QueryGiayNopTienAsync(GiayNopTienFilter f)
        {
            if (string.IsNullOrWhiteSpace(f.UserName)) return new List<GiayNopTienEntity>();
            var aliases = BuildTaxUserAliases(f.UserName);

            await _lock.WaitAsync();
            try
            {
                IEnumerable<GiayNopTienEntity> q = _db.GiayNopTiens
                    .Where(x => aliases.Contains((x.UserName ?? "").Trim()));

                if (!string.IsNullOrWhiteSpace(f.MaGiaoDich))
                {
                    string v = f.MaGiaoDich.Trim();
                    q = q.Where(x => (x.MaGiaoDich ?? "").Contains(v, StringComparison.OrdinalIgnoreCase));
                }

                if (!string.IsNullOrWhiteSpace(f.SoChungTu))
                {
                    string v = f.SoChungTu.Trim();
                    q = q.Where(x => (x.SoChungTu ?? "").Contains(v, StringComparison.OrdinalIgnoreCase));
                }

                if (f.NgayLapGNTFrom.HasValue)
                    q = q.Where(x => x.NgayLapGNT >= f.NgayLapGNTFrom.Value.Date);

                if (f.NgayLapGNTTo.HasValue)
                    q = q.Where(x => x.NgayLapGNT <= f.NgayLapGNTTo.Value.Date.AddDays(1).AddTicks(-1));

                return q.OrderBy(x => x.NgayLapGNT).Select(CloneGnt).ToList();
            }
            finally { _lock.Release(); }
        }

        public async Task<GiayNopTienEntity?> GetGiayNopTienByIdAsync(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            await _lock.WaitAsync();
            try
            {
                var found = _db.GiayNopTiens.FirstOrDefault(x => x.Id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase));
                return found == null ? null : CloneGnt(found);
            }
            finally { _lock.Release(); }
        }

        public async Task<(int DeletedToKhai, int DeletedGiayNopTien, List<string> DeletedFiles)> DeleteTaxDataAsync(
            string userName, string dataType, DateTime fromDate, DateTime toDate, bool deleteFiles = true)
        {
            if (string.IsNullOrWhiteSpace(userName)) return (0, 0, new List<string>());
            string owner = userName.Trim();
            string mode = NormalizeDeleteType(dataType);
            DateTime from = fromDate.Date;
            DateTime to = toDate.Date.AddDays(1).AddTicks(-1);

            await _lock.WaitAsync();
            try
            {
                int delTk = 0, delGnt = 0;
                var files = new List<string>();

                if (mode is "ALL" or "TOKHAI")
                {
                    var aliases = BuildTaxUserAliases(owner);
                    var targets = _db.ToKhaiMains
                        .Where(x => aliases.Contains((x.UserName ?? "").Trim()) &&
                                    x.NgayNop >= from && x.NgayNop <= to)
                        .ToList();
                    delTk = targets.Count;
                    foreach (var tk in targets)
                    {
                        if (!string.IsNullOrWhiteSpace(tk.FileUrl)) files.Add(tk.FileUrl);
                        foreach (var tb in tk.ThongBao) if (!string.IsNullOrWhiteSpace(tb.FileUrl)) files.Add(tb.FileUrl);
                        foreach (var att in tk.ToKhaiAttachments) if (!string.IsNullOrWhiteSpace(att.FileUrl)) files.Add(att.FileUrl);
                        _db.ToKhaiMains.Remove(tk);
                    }
                }

                if (mode is "ALL" or "GIAYNOPTIEN")
                {
                    var aliases = BuildTaxUserAliases(owner);
                    var targets = _db.GiayNopTiens
                        .Where(x => aliases.Contains((x.UserName ?? "").Trim()) &&
                                    x.NgayLapGNT >= from && x.NgayLapGNT <= to)
                        .ToList();
                    delGnt = targets.Count;
                    foreach (var gnt in targets)
                    {
                        if (!string.IsNullOrWhiteSpace(gnt.FileUrl)) files.Add(gnt.FileUrl);
                        _db.GiayNopTiens.Remove(gnt);
                    }
                }

                if (delTk > 0 || delGnt > 0) SaveToDisk();
                if (deleteFiles) DeletePhysicalFiles(files);
                return (delTk, delGnt, files);
            }
            finally { _lock.Release(); }
        }

        public async Task UpdateSyncHistoryAsync(string historyId, string status, int totalDocument, int syncedDocument, string? description = null)
        {
            if (string.IsNullOrWhiteSpace(historyId)) return;
            await _lock.WaitAsync();
            try
            {
                var found = _db.SyncHistories.FirstOrDefault(h => h.Id.Equals(historyId, StringComparison.OrdinalIgnoreCase));
                if (found != null)
                {
                    found.Status = status;
                    found.TotalDocument = totalDocument;
                    found.SyncedDocument = syncedDocument;
                    if (description != null) found.Description = description;
                    SaveToDisk();
                }
            }
            finally { _lock.Release(); }
        }

        internal static string NormalizeDeleteType(string? dataType) =>
            dataType?.Trim().ToUpperInvariant() switch
            {
                "ALL" => "ALL",
                "TOKHAI" or "TO_KHAI" => "TOKHAI",
                "GIAYNOPTIEN" or "GIAY_NOP_TIEN" or "GNT" => "GIAYNOPTIEN",
                _ => throw new ArgumentException("Loại dữ liệu cần xóa không hợp lệ (ALL, tokhai, giayNopTien).")
            };

        public static HashSet<string> BuildTaxUserAliases(string? rawUser)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string u = (rawUser ?? "").Trim();
            if (string.IsNullOrEmpty(u)) return set;

            set.Add(u);
            string baseCode = u.EndsWith("-ql", StringComparison.OrdinalIgnoreCase)
                ? u[..^3].Trim()
                : u;
            if (!string.IsNullOrEmpty(baseCode))
            {
                set.Add(baseCode);
                set.Add(baseCode + "-ql");
                set.Add(baseCode + "-QL");
            }
            return set;
        }

        internal static void DeletePhysicalFiles(IEnumerable<string> paths)
        {
            foreach (var p in paths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try { if (!string.IsNullOrWhiteSpace(p) && File.Exists(p)) File.Delete(p); }
                catch { /* ignore locked or missing files */ }
            }
        }

        private static ToKhaiMainEntity CloneToKhai(ToKhaiMainEntity src, string id) => new()
        {
            Id = id,
            ToKhaiId = src.ToKhaiId,
            UserName = src.UserName,
            TenTTHC = src.TenTTHC ?? "",
            MaGiaoDich = src.MaGiaoDich,
            ToKhai = src.ToKhai,
            KyTinhThue = src.KyTinhThue,
            LoaiToKhai = src.LoaiToKhai,
            LanNop = src.LanNop,
            LanBoSung = src.LanBoSung,
            NgayNop = src.NgayNop,
            NoiNop = src.NoiNop,
            TrangThai = src.TrangThai,
            FileUrl = src.FileUrl,
            Source = src.Source,
            ThongBao = (src.ThongBao ?? new()).Select(tb => new ThongBaoEntity
            {
                Id = string.IsNullOrWhiteSpace(tb.Id) ? Guid.NewGuid().ToString() : tb.Id,
                Stt = tb.Stt ?? "",
                SoThongBao = tb.SoThongBao ?? "",
                TieuDe = tb.TieuDe ?? "",
                NgayGui = tb.NgayGui ?? "",
                NguoiGui = tb.NguoiGui ?? "",
                FileUrl = tb.FileUrl ?? "",
                ToKhaiMainId = id
            }).ToList(),
            ToKhaiAttachments = (src.ToKhaiAttachments ?? new()).Select(att => new ToKhaiAttachmentEntity
            {
                Id = string.IsNullOrWhiteSpace(att.Id) ? Guid.NewGuid().ToString() : att.Id,
                FileUrl = att.FileUrl ?? "",
                MaTep = att.MaTep ?? "",
                MaHso = att.MaHso ?? "",
                TenTep = att.TenTep ?? "",
                DinhDangTep = att.DinhDangTep ?? "",
                NoiDungTep = att.NoiDungTep,
                EcmId = att.EcmId ?? "",
                ToKhaiMainId = id
            }).ToList()
        };

        private static GiayNopTienEntity CloneGnt(GiayNopTienEntity src) => new()
        {
            Id = src.Id,
            UserName = src.UserName,
            MaGiaoDich = src.MaGiaoDich,
            MaGiaoDichDs = src.MaGiaoDichDs,
            LanNop = src.LanNop,
            SoGnt = src.SoGnt,
            SoTien = src.SoTien,
            LoaiTien = src.LoaiTien,
            TrangThai = src.TrangThai,
            SoChungTu = src.SoChungTu,
            NgayLapGNT = src.NgayLapGNT,
            NgayGuiGNT = src.NgayGuiGNT,
            NgayNopThue = src.NgayNopThue,
            NgayNopDsChiTiet = src.NgayNopDsChiTiet,
            HinhThucNop = src.HinhThucNop,
            NganHang = src.NganHang,
            TaiKhoanNganHang = src.TaiKhoanNganHang,
            CtuId = src.CtuId,
            FileUrl = src.FileUrl
        };
    }
}
