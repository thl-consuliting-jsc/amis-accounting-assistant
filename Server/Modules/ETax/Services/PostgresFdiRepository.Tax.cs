using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Dapper;
using FdiEInvoice.Core.Models;
using Npgsql;

namespace FdiEInvoice.Core.Services
{
    public partial class PostgresFdiRepository
    {
        public async Task<(int Inserted, int Updated)> UpsertToKhaiAsync(string userName, IEnumerable<ToKhaiMainEntity> items)
        {
            if (string.IsNullOrWhiteSpace(userName)) return (0, 0);
            string owner = userName.Trim();

            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();
            await using var tx = await conn.BeginTransactionAsync();

            int inserted = 0, updated = 0;
            foreach (var item in items)
            {
                item.UserName = owner;
                item.Source = ToKhaiSourceConstants.Normalize(item.Source);
                item.ToKhaiId = string.IsNullOrWhiteSpace(item.ToKhaiId) ? item.MaGiaoDich : item.ToKhaiId;

                string? existingId = await conn.ExecuteScalarAsync<string?>(@"
                    SELECT ""id"" FROM ""ToKhaiMain""
                    WHERE ""userName"" = @UserName
                      AND ""toKhaiId"" = @ToKhaiId
                      AND ""source"" = CAST(@Source AS ""ToKhaiSource"")
                    LIMIT 1;",
                    new { item.UserName, item.ToKhaiId, item.Source },
                    transaction: tx);

                string mainId = existingId ?? (string.IsNullOrWhiteSpace(item.Id) ? Guid.NewGuid().ToString() : item.Id);
                item.Id = mainId;

                if (existingId == null)
                {
                    await conn.ExecuteAsync(@"
                        INSERT INTO ""ToKhaiMain"" (
                            ""id"", ""toKhaiId"", ""userName"", ""tenTTHC"", ""maGiaoDich"", ""toKhai"",
                            ""kyTinhThue"", ""loaiToKhai"", ""lanNop"", ""lanBoSung"", ""ngayNop"",
                            ""noiNop"", ""trangThai"", ""fileUrl"", ""source""
                        ) VALUES (
                            @Id, @ToKhaiId, @UserName, COALESCE(@TenTTHC, ''), @MaGiaoDich, @ToKhai,
                            @KyTinhThue, @LoaiToKhai, @LanNop, @LanBoSung, @NgayNop,
                            @NoiNop, @TrangThai, @FileUrl, CAST(@Source AS ""ToKhaiSource"")
                        );", item, transaction: tx);
                    inserted++;
                }
                else
                {
                    await conn.ExecuteAsync(@"
                        UPDATE ""ToKhaiMain"" SET
                            ""tenTTHC"" = COALESCE(@TenTTHC, ''),
                            ""maGiaoDich"" = @MaGiaoDich,
                            ""toKhai"" = @ToKhai,
                            ""kyTinhThue"" = @KyTinhThue,
                            ""loaiToKhai"" = @LoaiToKhai,
                            ""lanNop"" = @LanNop,
                            ""lanBoSung"" = @LanBoSung,
                            ""ngayNop"" = @NgayNop,
                            ""noiNop"" = @NoiNop,
                            ""trangThai"" = @TrangThai,
                            ""fileUrl"" = CASE WHEN COALESCE(@FileUrl, '') <> '' THEN @FileUrl ELSE ""fileUrl"" END
                        WHERE ""id"" = @Id;", item, transaction: tx);
                    updated++;
                }

                await conn.ExecuteAsync(@"DELETE FROM ""ThongBao"" WHERE ""toKhaiMainId"" = @Id;", new { Id = mainId }, transaction: tx);
                if (item.ThongBao is { Count: > 0 })
                {
                    foreach (var tb in item.ThongBao)
                    {
                        if (string.IsNullOrWhiteSpace(tb.Id)) tb.Id = Guid.NewGuid().ToString();
                        tb.ToKhaiMainId = mainId;
                        await conn.ExecuteAsync(@"
                            INSERT INTO ""ThongBao"" (""id"", ""stt"", ""soThongBao"", ""tieuDe"", ""ngayGui"", ""nguoiGui"", ""fileUrl"", ""toKhaiMainId"")
                            VALUES (@Id, @Stt, @SoThongBao, @TieuDe, @NgayGui, @NguoiGui, @FileUrl, @ToKhaiMainId);",
                            tb, transaction: tx);
                    }
                }

                await conn.ExecuteAsync(@"DELETE FROM ""ToKhaiAttachment"" WHERE ""toKhaiMainId"" = @Id;", new { Id = mainId }, transaction: tx);
                if (item.ToKhaiAttachments is { Count: > 0 })
                {
                    foreach (var att in item.ToKhaiAttachments)
                    {
                        if (string.IsNullOrWhiteSpace(att.Id)) att.Id = Guid.NewGuid().ToString();
                        att.ToKhaiMainId = mainId;
                        await conn.ExecuteAsync(@"
                            INSERT INTO ""ToKhaiAttachment"" (""id"", ""fileUrl"", ""maTep"", ""maHso"", ""tenTep"", ""dinhDangTep"", ""noiDungTep"", ""ecmId"", ""toKhaiMainId"")
                            VALUES (@Id, @FileUrl, @MaTep, @MaHso, @TenTep, @DinhDangTep, @NoiDungTep, @EcmId, @ToKhaiMainId);",
                            att, transaction: tx);
                    }
                }
            }

            await tx.CommitAsync();
            return (inserted, updated);
        }

        public async Task<List<ToKhaiMainEntity>> QueryToKhaiAsync(ToKhaiFilter f)
        {
            if (string.IsNullOrWhiteSpace(f.UserName)) return new List<ToKhaiMainEntity>();
            string[] aliases = LocalJsonFdiRepository.BuildTaxUserAliases(f.UserName)
                .Select(x => x.ToLowerInvariant()).Distinct().ToArray();

            await using var conn = new NpgsqlConnection(_connectionString);
            var sql = new StringBuilder(@"
                SELECT ""id"", ""toKhaiId"", ""userName"", COALESCE(""tenTTHC"", '') AS TenTTHC,
                       ""maGiaoDich"", ""toKhai"", ""kyTinhThue"", ""loaiToKhai"", ""lanNop"", ""lanBoSung"",
                       ""ngayNop"", ""noiNop"", ""trangThai"", ""fileUrl"", CAST(""source"" AS TEXT) AS Source
                FROM ""ToKhaiMain""
                WHERE LOWER(""userName"") = ANY(@UserAliases) ");

            var p = new DynamicParameters();
            p.Add("UserAliases", aliases);

            if (!string.IsNullOrWhiteSpace(f.Source))
            {
                sql.Append(" AND \"source\" = CAST(@Source AS \"ToKhaiSource\") ");
                p.Add("Source", ToKhaiSourceConstants.Normalize(f.Source));
            }
            if (!string.IsNullOrWhiteSpace(f.MaGiaoDich))
            {
                sql.Append(" AND \"maGiaoDich\" ILIKE @MaGiaoDich ");
                p.Add("MaGiaoDich", $"%{f.MaGiaoDich.Trim()}%");
            }
            if (!string.IsNullOrWhiteSpace(f.ToKhai))
            {
                sql.Append(" AND \"toKhai\" ILIKE @ToKhai ");
                p.Add("ToKhai", $"%{f.ToKhai.Trim()}%");
            }
            if (!string.IsNullOrWhiteSpace(f.KyTinhThue))
            {
                string ky = f.KyTinhThue.Trim();
                sql.Append(" AND \"kyTinhThue\" ILIKE @KyTinhThue AND \"kyTinhThue\" NOT ILIKE @ExcludeQuarterKy ");
                p.Add("KyTinhThue", $"%{ky}%");
                p.Add("ExcludeQuarterKy", $"%Q{ky}%");
            }
            if (!string.IsNullOrWhiteSpace(f.LoaiToKhai))
            {
                sql.Append(" AND \"loaiToKhai\" ILIKE @LoaiToKhai ");
                p.Add("LoaiToKhai", $"%{f.LoaiToKhai.Trim()}%");
            }
            if (!string.IsNullOrWhiteSpace(f.NoiNop))
            {
                sql.Append(" AND \"noiNop\" ILIKE @NoiNop ");
                p.Add("NoiNop", $"%{f.NoiNop.Trim()}%");
            }
            if (!string.IsNullOrWhiteSpace(f.TrangThai))
            {
                sql.Append(" AND \"trangThai\" ILIKE @TrangThai ");
                p.Add("TrangThai", $"%{f.TrangThai.Trim()}%");
            }
            if (f.SearchToKhai is { Count: > 0 })
            {
                var terms = f.SearchToKhai.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).ToList();
                if (terms.Count > 0)
                {
                    sql.Append(" AND (");
                    for (int i = 0; i < terms.Count; i++)
                    {
                        if (i > 0) sql.Append(" OR ");
                        sql.Append($"\"toKhai\" ILIKE @SearchTk{i}");
                        p.Add($"SearchTk{i}", $"%{terms[i]}%");
                    }
                    sql.Append(") ");
                }
            }
            if (f.SearchTrangThai is { Count: > 0 })
            {
                var terms = f.SearchTrangThai.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).ToList();
                if (terms.Count > 0)
                {
                    sql.Append(" AND (");
                    for (int i = 0; i < terms.Count; i++)
                    {
                        if (i > 0) sql.Append(" OR ");
                        sql.Append($"\"trangThai\" ILIKE @SearchTt{i}");
                        p.Add($"SearchTt{i}", $"%{terms[i]}%");
                    }
                    sql.Append(") ");
                }
            }
            if (f.NgayNopFrom.HasValue)
            {
                sql.Append(" AND \"ngayNop\" >= @NgayNopFrom ");
                p.Add("NgayNopFrom", f.NgayNopFrom.Value.Date);
            }
            if (f.NgayNopTo.HasValue)
            {
                sql.Append(" AND \"ngayNop\" <= @NgayNopTo ");
                p.Add("NgayNopTo", f.NgayNopTo.Value.Date.AddDays(1).AddTicks(-1));
            }

            sql.Append(" ORDER BY \"ngayNop\" ASC;");
            var list = (await conn.QueryAsync<ToKhaiMainEntity>(sql.ToString(), p)).ToList();
            if (list.Count == 0) return list;

            var ids = list.Select(x => x.Id).ToArray();
            var tbs = (await conn.QueryAsync<ThongBaoEntity>(
                @"SELECT * FROM ""ThongBao"" WHERE ""toKhaiMainId"" = ANY(@Ids);", new { Ids = ids }))
                .ToLookup(x => x.ToKhaiMainId);
            var atts = (await conn.QueryAsync<ToKhaiAttachmentEntity>(
                @"SELECT * FROM ""ToKhaiAttachment"" WHERE ""toKhaiMainId"" = ANY(@Ids);", new { Ids = ids }))
                .ToLookup(x => x.ToKhaiMainId);

            foreach (var item in list)
            {
                item.ThongBao = tbs[item.Id].ToList();
                item.ToKhaiAttachments = atts[item.Id].ToList();
            }

            return list;
        }

        public async Task<ToKhaiMainEntity?> GetToKhaiByIdAsync(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            await using var conn = new NpgsqlConnection(_connectionString);
            var item = await conn.QueryFirstOrDefaultAsync<ToKhaiMainEntity>(@"
                SELECT ""id"", ""toKhaiId"", ""userName"", COALESCE(""tenTTHC"", '') AS TenTTHC,
                       ""maGiaoDich"", ""toKhai"", ""kyTinhThue"", ""loaiToKhai"", ""lanNop"", ""lanBoSung"",
                       ""ngayNop"", ""noiNop"", ""trangThai"", ""fileUrl"", CAST(""source"" AS TEXT) AS Source
                FROM ""ToKhaiMain"" WHERE ""id"" = @Id;", new { Id = id.Trim() });
            if (item == null) return null;

            item.ThongBao = (await conn.QueryAsync<ThongBaoEntity>(
                @"SELECT * FROM ""ThongBao"" WHERE ""toKhaiMainId"" = @Id;", new { Id = item.Id })).ToList();
            item.ToKhaiAttachments = (await conn.QueryAsync<ToKhaiAttachmentEntity>(
                @"SELECT * FROM ""ToKhaiAttachment"" WHERE ""toKhaiMainId"" = @Id;", new { Id = item.Id })).ToList();
            return item;
        }

        public async Task<(int Inserted, int Updated)> UpsertGiayNopTienAsync(string userName, IEnumerable<GiayNopTienEntity> items)
        {
            if (string.IsNullOrWhiteSpace(userName)) return (0, 0);
            string owner = userName.Trim();

            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();
            await using var tx = await conn.BeginTransactionAsync();

            int inserted = 0, updated = 0;
            foreach (var item in items)
            {
                item.UserName = owner;
                string? existingId = await conn.ExecuteScalarAsync<string?>(@"
                    SELECT ""id"" FROM ""GiayNopTien""
                    WHERE ""userName"" = @UserName AND ""maGiaoDich"" = @MaGiaoDich
                    LIMIT 1;",
                    new { item.UserName, item.MaGiaoDich },
                    transaction: tx);

                if (existingId == null)
                {
                    if (string.IsNullOrWhiteSpace(item.Id)) item.Id = Guid.NewGuid().ToString();
                    await conn.ExecuteAsync(@"
                        INSERT INTO ""GiayNopTien"" (
                            ""id"", ""userName"", ""maGiaoDich"", ""maGiaoDichDs"", ""lanNop"", ""soGnt"", ""soTien"",
                            ""loaiTien"", ""trangThai"", ""soChungTu"", ""ngayLapGNT"", ""ngayGuiGNT"", ""ngayNopThue"",
                            ""ngayNopDsChiTiet"", ""hinhThucNop"", ""nganHang"", ""taiKhoanNganHang"", ""ctuId"", ""fileUrl""
                        ) VALUES (
                            @Id, @UserName, @MaGiaoDich, @MaGiaoDichDs, @LanNop, @SoGnt, @SoTien,
                            @LoaiTien, @TrangThai, @SoChungTu, @NgayLapGNT, @NgayGuiGNT, @NgayNopThue,
                            @NgayNopDsChiTiet, @HinhThucNop, @NganHang, @TaiKhoanNganHang, @CtuId, @FileUrl
                        );", item, transaction: tx);
                    inserted++;
                }
                else
                {
                    item.Id = existingId;
                    await conn.ExecuteAsync(@"
                        UPDATE ""GiayNopTien"" SET
                            ""maGiaoDichDs"" = @MaGiaoDichDs,
                            ""lanNop"" = @LanNop,
                            ""soGnt"" = @SoGnt,
                            ""soTien"" = @SoTien,
                            ""loaiTien"" = @LoaiTien,
                            ""trangThai"" = @TrangThai,
                            ""soChungTu"" = @SoChungTu,
                            ""ngayLapGNT"" = @NgayLapGNT,
                            ""ngayGuiGNT"" = @NgayGuiGNT,
                            ""ngayNopThue"" = @NgayNopThue,
                            ""ngayNopDsChiTiet"" = @NgayNopDsChiTiet,
                            ""hinhThucNop"" = @HinhThucNop,
                            ""nganHang"" = @NganHang,
                            ""taiKhoanNganHang"" = @TaiKhoanNganHang,
                            ""ctuId"" = @CtuId,
                            ""fileUrl"" = CASE WHEN COALESCE(@FileUrl, '') <> '' THEN @FileUrl ELSE ""fileUrl"" END
                        WHERE ""id"" = @Id;", item, transaction: tx);
                    updated++;
                }
            }

            await tx.CommitAsync();
            return (inserted, updated);
        }

        public async Task<List<GiayNopTienEntity>> QueryGiayNopTienAsync(GiayNopTienFilter f)
        {
            if (string.IsNullOrWhiteSpace(f.UserName)) return new List<GiayNopTienEntity>();
            string[] aliases = LocalJsonFdiRepository.BuildTaxUserAliases(f.UserName)
                .Select(x => x.ToLowerInvariant()).Distinct().ToArray();

            await using var conn = new NpgsqlConnection(_connectionString);
            var sql = new StringBuilder(@"SELECT * FROM ""GiayNopTien"" WHERE LOWER(""userName"") = ANY(@UserAliases) ");
            var p = new DynamicParameters();
            p.Add("UserAliases", aliases);

            if (!string.IsNullOrWhiteSpace(f.MaGiaoDich))
            {
                sql.Append(" AND \"maGiaoDich\" ILIKE @MaGiaoDich ");
                p.Add("MaGiaoDich", $"%{f.MaGiaoDich.Trim()}%");
            }
            if (!string.IsNullOrWhiteSpace(f.SoChungTu))
            {
                sql.Append(" AND \"soChungTu\" ILIKE @SoChungTu ");
                p.Add("SoChungTu", $"%{f.SoChungTu.Trim()}%");
            }
            if (f.NgayLapGNTFrom.HasValue)
            {
                sql.Append(" AND \"ngayLapGNT\" >= @From ");
                p.Add("From", f.NgayLapGNTFrom.Value.Date);
            }
            if (f.NgayLapGNTTo.HasValue)
            {
                sql.Append(" AND \"ngayLapGNT\" <= @To ");
                p.Add("To", f.NgayLapGNTTo.Value.Date.AddDays(1).AddTicks(-1));
            }

            sql.Append(" ORDER BY \"ngayLapGNT\" ASC;");
            return (await conn.QueryAsync<GiayNopTienEntity>(sql.ToString(), p)).ToList();
        }

        public async Task<GiayNopTienEntity?> GetGiayNopTienByIdAsync(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            await using var conn = new NpgsqlConnection(_connectionString);
            return await conn.QueryFirstOrDefaultAsync<GiayNopTienEntity>(
                @"SELECT * FROM ""GiayNopTien"" WHERE ""id"" = @Id;", new { Id = id.Trim() });
        }

        public async Task<(int DeletedToKhai, int DeletedGiayNopTien, List<string> DeletedFiles)> DeleteTaxDataAsync(
            string userName, string dataType, DateTime fromDate, DateTime toDate, bool deleteFiles = true)
        {
            if (string.IsNullOrWhiteSpace(userName)) return (0, 0, new List<string>());
            string owner = userName.Trim();
            string mode = LocalJsonFdiRepository.NormalizeDeleteType(dataType);
            DateTime from = fromDate.Date;
            DateTime to = toDate.Date.AddDays(1).AddTicks(-1);

            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();
            await using var tx = await conn.BeginTransactionAsync();

            int delTk = 0, delGnt = 0;
            var files = new List<string>();

            string[] aliases = LocalJsonFdiRepository.BuildTaxUserAliases(owner)
                .Select(x => x.ToLowerInvariant()).Distinct().ToArray();

            if (mode is "ALL" or "TOKHAI")
            {
                var rows = (await conn.QueryAsync<(string Id, string FileUrl)>(@"
                    SELECT ""id"", ""fileUrl"" FROM ""ToKhaiMain""
                    WHERE LOWER(""userName"") = ANY(@UserAliases) AND ""ngayNop"" >= @From AND ""ngayNop"" <= @To;",
                    new { UserAliases = aliases, From = from, To = to }, transaction: tx)).ToList();

                if (rows.Count > 0)
                {
                    var ids = rows.Select(r => r.Id).ToArray();
                    files.AddRange(rows.Select(r => r.FileUrl).Where(f => !string.IsNullOrWhiteSpace(f)));
                    files.AddRange(await conn.QueryAsync<string>(
                        @"SELECT ""fileUrl"" FROM ""ThongBao"" WHERE ""toKhaiMainId"" = ANY(@Ids) AND COALESCE(""fileUrl"", '') <> '';",
                        new { Ids = ids }, transaction: tx));
                    files.AddRange(await conn.QueryAsync<string>(
                        @"SELECT ""fileUrl"" FROM ""ToKhaiAttachment"" WHERE ""toKhaiMainId"" = ANY(@Ids) AND COALESCE(""fileUrl"", '') <> '';",
                        new { Ids = ids }, transaction: tx));

                    await conn.ExecuteAsync(@"DELETE FROM ""ThongBao"" WHERE ""toKhaiMainId"" = ANY(@Ids);", new { Ids = ids }, transaction: tx);
                    await conn.ExecuteAsync(@"DELETE FROM ""ToKhaiAttachment"" WHERE ""toKhaiMainId"" = ANY(@Ids);", new { Ids = ids }, transaction: tx);
                    delTk = await conn.ExecuteAsync(@"DELETE FROM ""ToKhaiMain"" WHERE ""id"" = ANY(@Ids);", new { Ids = ids }, transaction: tx);
                }
            }

            if (mode is "ALL" or "GIAYNOPTIEN")
            {
                var rows = (await conn.QueryAsync<(string Id, string FileUrl)>(@"
                    SELECT ""id"", ""fileUrl"" FROM ""GiayNopTien""
                    WHERE LOWER(""userName"") = ANY(@UserAliases) AND ""ngayLapGNT"" >= @From AND ""ngayLapGNT"" <= @To;",
                    new { UserAliases = aliases, From = from, To = to }, transaction: tx)).ToList();

                if (rows.Count > 0)
                {
                    var ids = rows.Select(r => r.Id).ToArray();
                    files.AddRange(rows.Select(r => r.FileUrl).Where(f => !string.IsNullOrWhiteSpace(f)));
                    delGnt = await conn.ExecuteAsync(@"DELETE FROM ""GiayNopTien"" WHERE ""id"" = ANY(@Ids);", new { Ids = ids }, transaction: tx);
                }
            }

            await tx.CommitAsync();
            if (deleteFiles) LocalJsonFdiRepository.DeletePhysicalFiles(files);
            return (delTk, delGnt, files);
        }

        public async Task UpdateSyncHistoryAsync(string historyId, string status, int totalDocument, int syncedDocument, string? description = null)
        {
            if (string.IsNullOrWhiteSpace(historyId)) return;
            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.ExecuteAsync(@"
                UPDATE ""SyncHistory"" SET
                    ""status"" = CAST(@Status AS ""SyncHistoryStatus""),
                    ""totalDocument"" = @TotalDocument,
                    ""syncedDocument"" = @SyncedDocument,
                    ""description"" = COALESCE(@Description, ""description"")
                WHERE ""id"" = @Id;",
                new { Id = historyId, Status = status, TotalDocument = totalDocument, SyncedDocument = syncedDocument, Description = description });
        }
    }
}
