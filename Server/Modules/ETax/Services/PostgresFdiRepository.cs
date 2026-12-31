using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Dapper;
using FdiEInvoice.Core.Data;
using FdiEInvoice.Core.Models;
using Npgsql;

namespace FdiEInvoice.Core.Services
{
    public partial class PostgresFdiRepository : IEInvoiceRepository, ITaxDocumentRepository
    {
        private readonly string _connectionString;
        private readonly CredentialCipher? _cipher;

        public PostgresFdiRepository(PostgresConfig config)
        {
            _connectionString = new NpgsqlConnectionStringBuilder
            {
                Host = string.IsNullOrWhiteSpace(config.Host) ? "127.0.0.1" : config.Host.Trim(),
                Port = config.Port > 0 ? config.Port : 5432,
                Database = string.IsNullOrWhiteSpace(config.Database) ? "amis_einvoice_fdi" : config.Database.Trim(),
                Username = string.IsNullOrWhiteSpace(config.Username) ? "postgres" : config.Username.Trim(),
                Password = config.Password ?? "",
                Timeout = 10,
                CommandTimeout = 60
            }.ConnectionString;
        }

        public PostgresFdiRepository(string connectionString, CredentialCipher? cipher = null)
        {
            _connectionString = connectionString;
            _cipher = cipher;
        }

        private CompanyAccountEntity Open(CompanyAccountEntity c) => _cipher?.Open(c) ?? c;

        public async Task<bool> TestConnectionAsync()
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();
            return true;
        }

        public async Task EnsureSchemaAsync()
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();
            await PostgresSchemaInitializer.EnsureSchemaOnOpenConnectionAsync(conn);
        }

        // ==================== COMPANIES ====================
        public async Task<List<CompanyAccountEntity>> GetCompaniesAsync()
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            var list = (await conn.QueryAsync<CompanyAccountEntity>(
                "SELECT * FROM \"CompanyAccount\" ORDER BY \"taxCode\";")).ToList();

            return list.Select(Open).ToList();
        }

        public async Task<int> EncryptStoredCredentialsAsync()
        {
            if (_cipher == null) return 0;
            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();
            if (!await conn.ExecuteScalarAsync<bool>("SELECT to_regclass('\"CompanyAccount\"') IS NOT NULL;")) return 0;

            var changed = 0;
            foreach (var column in new[] { "gdtPassword", "tdtPassword", "savedToken" })
            {
                var rows = (await conn.QueryAsync<(string Id, string Value)>(
                    $"SELECT \"id\", \"{column}\" FROM \"CompanyAccount\" WHERE \"{column}\" <> '' AND \"{column}\" NOT LIKE @Protected;",
                    new { Protected = CredentialCipher.Prefix + "%" })).ToList();
                foreach (var (id, plain) in rows)
                {
                    var sealedValue = _cipher.Protect(plain);
                    // Đọc lại được mới ghi đè. So giá trị cũ để không đè mật khẩu vừa được đổi.
                    if (_cipher.Unprotect(sealedValue, id) != plain)
                        throw new InvalidOperationException("Khóa mã hóa chưa dùng được, giữ nguyên dữ liệu cũ.");
                    changed += await conn.ExecuteAsync(
                        $"UPDATE \"CompanyAccount\" SET \"{column}\" = @Sealed WHERE \"id\" = @Id AND \"{column}\" = @Plain;",
                        new { Sealed = sealedValue, Id = id, Plain = plain });
                }
            }
            return changed;
        }

        public async Task<CompanyAccountEntity> UpsertCompanyAsync(CompanyAccountEntity comp)
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            if (string.IsNullOrWhiteSpace(comp.Id)) comp.Id = Guid.NewGuid().ToString("N");
            await conn.ExecuteAsync(@"
                INSERT INTO ""CompanyAccount"" (""id"", ""taxCode"", ""companyName"", ""gdtUsername"", ""gdtPassword"", ""tdtUsername"", ""tdtPassword"", ""companyType"", ""savedToken"", ""tokenUpdatedAt"", ""defaultExportFolder"")
                VALUES (@Id, @TaxCode, @CompanyName, @GdtUsername, @GdtPassword, @TdtUsername, @TdtPassword, COALESCE(NULLIF(@CompanyType, ''), 'DN'), @SavedToken, @TokenUpdatedAt, @DefaultExportFolder)
                ON CONFLICT (""taxCode"") DO UPDATE SET
                    ""companyName"" = COALESCE(NULLIF(@CompanyName, ''), ""CompanyAccount"".""companyName""),
                    ""gdtUsername"" = COALESCE(NULLIF(@GdtUsername, ''), ""CompanyAccount"".""gdtUsername""),
                    ""gdtPassword"" = COALESCE(NULLIF(@GdtPassword, ''), ""CompanyAccount"".""gdtPassword""),
                    ""tdtUsername"" = COALESCE(NULLIF(@TdtUsername, ''), ""CompanyAccount"".""tdtUsername""),
                    ""tdtPassword"" = COALESCE(NULLIF(@TdtPassword, ''), ""CompanyAccount"".""tdtPassword""),
                    ""companyType"" = COALESCE(NULLIF(@CompanyType, ''), ""CompanyAccount"".""companyType""),
                    ""savedToken"" = COALESCE(NULLIF(@SavedToken, ''), ""CompanyAccount"".""savedToken""),
                    ""tokenUpdatedAt"" = COALESCE(@TokenUpdatedAt, ""CompanyAccount"".""tokenUpdatedAt""),
                    ""defaultExportFolder"" = COALESCE(NULLIF(@DefaultExportFolder, ''), ""CompanyAccount"".""defaultExportFolder"");",
                _cipher?.Seal(comp) ?? comp);

            return Open(await conn.QueryFirstAsync<CompanyAccountEntity>(
                "SELECT * FROM \"CompanyAccount\" WHERE \"taxCode\" = @TaxCode;",
                new { comp.TaxCode }));
        }

        public async Task SaveCompanyTokenAsync(string taxCode, string token)
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.ExecuteAsync(@"
                UPDATE ""CompanyAccount"" SET ""savedToken"" = @Token, ""tokenUpdatedAt"" = NOW()
                WHERE ""taxCode"" = @TaxCode;",
                new { TaxCode = taxCode.Trim(), Token = _cipher?.Protect(token.Trim()) ?? token.Trim() });
        }

        // ==================== INVOICES UPSERT + RELATIVE GROUP ====================
        public async Task<(int Inserted, int Updated)> UpsertInvoicesAsync(string companyTaxCode, IEnumerable<FdiInvoiceEntity> incoming)
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();
            await using var tx = await conn.BeginTransactionAsync();

            int inserted = 0, updated = 0;
            string compMst = companyTaxCode.Trim();

            var supplierRisks = (await conn.QueryAsync<(string Mst, string Status)>(
                "SELECT \"mst\", COALESCE(\"status\", '') FROM \"NhaCungCap\" WHERE \"statusChecked\" = TRUE;",
                transaction: tx)).ToDictionary(x => x.Mst, x => x.Status, StringComparer.OrdinalIgnoreCase);

            foreach (var inv in incoming)
            {
                inv.CompanyTaxCode = compMst;
                if (inv.Tthai == 4 || inv.Tthai == 6) inv.IsNotForDeclaration = true;
                if (inv.InvoiceType == "PURCHASE" && !string.IsNullOrWhiteSpace(inv.Nbmst) &&
                    supplierRisks.TryGetValue(inv.Nbmst.Trim(), out var st))
                {
                    inv.TrangThaiHoatDongNNT = st;
                    inv.IsErrorInvoice = IsRiskyStatus(st);
                }
                if (!string.IsNullOrWhiteSpace(inv.RelativeInvoiceGroupId))
                    await conn.ExecuteAsync(
                        "INSERT INTO \"RelativeInvoiceGroup\" (\"id\") VALUES (@Id) ON CONFLICT (\"id\") DO NOTHING;",
                        new { Id = inv.RelativeInvoiceGroupId }, transaction: tx);

                string? existingId = await conn.ExecuteScalarAsync<string?>(@"
                    SELECT ""id"" FROM ""Invoice""
                    WHERE ""companyTaxCode"" = @CompanyTaxCode
                      AND ""invoiceType"" = CAST(@InvoiceType AS ""InvoiceType"")
                      AND ""khmshdon"" = @Khmshdon
                      AND COALESCE(""khhdon"", '') = COALESCE(@Khhdon, '')
                      AND ""shdon"" = @Shdon
                      AND COALESCE(""nbmst"", '') = COALESCE(@Nbmst, '')
                    LIMIT 1;",
                    new { inv.CompanyTaxCode, inv.InvoiceType, inv.Khmshdon, inv.Khhdon, inv.Shdon, inv.Nbmst },
                    transaction: tx);

                if (existingId == null)
                {
                    if (string.IsNullOrWhiteSpace(inv.Id)) inv.Id = Guid.NewGuid().ToString();
                    await conn.ExecuteAsync(@"
                        INSERT INTO ""Invoice"" (
                            ""id"", ""invoiceType"", ""ghiChu"", ""khmshdon"", ""khhdon"", ""shdon"", ""tdlap"", ""nky"", ""mhdon"",
                            ""dvtte"", ""nbten"", ""nbmst"", ""nbdchi"", ""nmten"", ""nmtnmua"", ""nmmst"", ""nmdchi"",
                            ""tthai"", ""ttxly"", ""tchat"", ""tgtttbso"", ""tgtphi"", ""ttcktmai"", ""thtttoan"",
                            ""tgtthue"", ""tgtcthue"", ""tgia"", ""ladhddt"", ""nbsdthoai"", ""nbwebsite"", ""tgtttbchu"",
                            ""khmshdgoc"", ""khhdgoc"", ""shdgoc"", ""cqt"", ""nbstkhoan"", ""nbtnhang"", ""nmstkhoan"", ""nmcmnd"",
                            ""fileName"", ""folderUrl"", ""trangThaiHoatDongNNT"", ""traCuuUrl"", ""traCuuKey"", ""tvandnkntt"", ""ngcnhat"", ""cqtcks"",
                            ""originalPdfStatus"", ""originalPdfProvider"", ""originalPdfDriveFileId"", ""originalPdfFileName"", ""originalPdfSize"", ""originalPdfError"", ""originalPdfUpdatedAt"",
                            ""isTuChoiKeKhai"", ""isKhongDuDieuKienKhauTru"", ""isNotForDeclaration"", ""isErrorInvoice"",
                            ""createdAt"", ""updatedAt"", ""companyTaxCode"", ""relativeInvoiceGroupId""
                        ) VALUES (
                            @Id, CAST(@InvoiceType AS ""InvoiceType""), @GhiChu, @Khmshdon, @Khhdon, @Shdon, @Tdlap, @Nky, @Mhdon,
                            @Dvtte, @Nbten, @Nbmst, @Nbdchi, @Nmten, @Nmtnmua, @Nmmst, @Nmdchi,
                            @Tthai, @Ttxly, @Tchat, @Tgtttbso, @Tgtphi, @Ttcktmai, @Thttoan,
                            @Tgtthue, @Tgtcthue, @Tgia, @Ladhddt, @Nbsdthoai, @Nbwebsite, @Tgtttbchu,
                            @Khmshdgoc, @Khhdgoc, @Shdgoc, @Cqt, @Nbstkhoan, @Nbtnhang, @Nmstkhoan, @Nmcmnd,
                            @FileName, @FolderUrl, @TrangThaiHoatDongNNT, @TraCuuUrl, @TraCuuKey, @Tvandnkntt, @Ngcnhat, @Cqtcks,
                            @OriginalPdfStatus, @OriginalPdfProvider, @OriginalPdfDriveFileId, @OriginalPdfFileName, @OriginalPdfSize, @OriginalPdfError, @OriginalPdfUpdatedAt,
                            @IsTuChoiKeKhai, @IsKhongDuDieuKienKhauTru, @IsNotForDeclaration, @IsErrorInvoice,
                            NOW(), NOW(), @CompanyTaxCode, @RelativeInvoiceGroupId
                        );", inv, transaction: tx);
                    inserted++;
                }
                else
                {
                    inv.Id = existingId;
                    await conn.ExecuteAsync(@"
                        UPDATE ""Invoice"" SET
                            ""tdlap"" = COALESCE(@Tdlap, ""tdlap""),
                            ""nky"" = COALESCE(NULLIF(@Nky, ''), ""nky""),
                            ""mhdon"" = COALESCE(NULLIF(@Mhdon, ''), ""mhdon""),
                            ""nbten"" = COALESCE(NULLIF(@Nbten, ''), ""nbten""),
                            ""nbmst"" = COALESCE(NULLIF(@Nbmst, ''), ""nbmst""),
                            ""nbdchi"" = COALESCE(NULLIF(@Nbdchi, ''), ""nbdchi""),
                            ""nmten"" = COALESCE(NULLIF(@Nmten, ''), ""nmten""),
                            ""nmtnmua"" = COALESCE(NULLIF(@Nmtnmua, ''), ""nmtnmua""),
                            ""nmmst"" = COALESCE(NULLIF(@Nmmst, ''), ""nmmst""),
                            ""nmdchi"" = COALESCE(NULLIF(@Nmdchi, ''), ""nmdchi""),
                            ""nmcmnd"" = COALESCE(NULLIF(@Nmcmnd, ''), ""nmcmnd""),
                            ""tthai"" = @Tthai,
                            ""ttxly"" = @Ttxly,
                            ""tgtcthue"" = COALESCE(@Tgtcthue, ""tgtcthue""),
                            ""tgtthue"" = COALESCE(@Tgtthue, ""tgtthue""),
                            ""tgtttbso"" = COALESCE(@Tgtttbso, ""tgtttbso""),
                            ""tgtphi"" = COALESCE(@Tgtphi, ""tgtphi""),
                            ""ttcktmai"" = COALESCE(@Ttcktmai, ""ttcktmai""),
                            ""khmshdgoc"" = COALESCE(NULLIF(@Khmshdgoc, ''), ""khmshdgoc""),
                            ""khhdgoc"" = COALESCE(NULLIF(@Khhdgoc, ''), ""khhdgoc""),
                            ""shdgoc"" = COALESCE(@Shdgoc, ""shdgoc""),
                            ""fileName"" = COALESCE(NULLIF(@FileName, ''), ""fileName""),
                            ""folderUrl"" = COALESCE(NULLIF(@FolderUrl, ''), ""folderUrl""),
                            ""thtttoan"" = COALESCE(NULLIF(@Thttoan, ''), ""thtttoan""),
                            ""traCuuUrl"" = COALESCE(NULLIF(@TraCuuUrl, ''), ""traCuuUrl""),
                            ""traCuuKey"" = COALESCE(NULLIF(@TraCuuKey, ''), ""traCuuKey""),
                            ""tvandnkntt"" = COALESCE(NULLIF(@Tvandnkntt, ''), ""tvandnkntt""),
                            ""ngcnhat"" = COALESCE(NULLIF(@Ngcnhat, ''), ""ngcnhat""),
                            ""originalPdfProvider"" = COALESCE(NULLIF(@OriginalPdfProvider, ''), ""originalPdfProvider""),
                            ""cqtcks"" = COALESCE(NULLIF(@Cqtcks, ''), ""cqtcks""),
                            ""relativeInvoiceGroupId"" = COALESCE(NULLIF(@RelativeInvoiceGroupId, ''), ""relativeInvoiceGroupId""),
                            ""isNotForDeclaration"" = CASE WHEN @Tthai IN (4, 6) THEN TRUE ELSE ""isNotForDeclaration"" END,
                            ""updatedAt"" = NOW()
                        WHERE ""id"" = @Id;", inv, transaction: tx);
                    updated++;
                }

                // Liên kết RelativeInvoiceGroup khi là HĐ Thay thế (2) hoặc Điều chỉnh (3)
                if (inv.Shdgoc is > 0 && (inv.Tthai == 2 || inv.Tthai == 3))
                {
                    string groupId = inv.RelativeInvoiceGroupId ??
                        $"{compMst}|{inv.InvoiceType}|{inv.Nbmst}|{inv.Khmshdgoc ?? inv.Khmshdon.ToString()}|{inv.Khhdgoc}|{inv.Shdgoc}".ToUpperInvariant();
                    await conn.ExecuteAsync(
                        "INSERT INTO \"RelativeInvoiceGroup\" (\"id\") VALUES (@Id) ON CONFLICT (\"id\") DO NOTHING;",
                        new { Id = groupId }, transaction: tx);

                    await conn.ExecuteAsync(
                        "UPDATE \"Invoice\" SET \"relativeInvoiceGroupId\" = @GroupId WHERE \"id\" = @Id;",
                        new { GroupId = groupId, inv.Id }, transaction: tx);

                    await conn.ExecuteAsync(@"
                        UPDATE ""Invoice"" SET
                            ""relativeInvoiceGroupId"" = @GroupId,
                            ""tthai"" = CASE WHEN @NewTthai = 2 THEN 4 ELSE 5 END,
                            ""isNotForDeclaration"" = CASE WHEN @NewTthai = 2 THEN TRUE ELSE ""isNotForDeclaration"" END,
                            ""updatedAt"" = NOW()
                        WHERE ""companyTaxCode"" = @CompanyTaxCode
                          AND ""invoiceType"" = CAST(@InvoiceType AS ""InvoiceType"")
                          AND ""shdon"" = @Shdgoc
                          AND ""nbmst"" = @Nbmst
                          AND (@Khmshdgoc IS NULL OR @Khmshdgoc = '' OR ""khmshdon""::text = @Khmshdgoc)
                          AND (@Khhdgoc IS NULL OR @Khhdgoc = '' OR ""khhdon"" = @Khhdgoc)
                          AND ""id"" <> @Id;",
                        new
                        {
                            GroupId = groupId,
                            NewTthai = inv.Tthai,
                            CompanyTaxCode = compMst,
                            inv.InvoiceType,
                            inv.Shdgoc,
                            inv.Nbmst,
                            inv.Khmshdgoc,
                            inv.Khhdgoc,
                            inv.Id
                        }, transaction: tx);
                }

                if (inv.Lines.Count > 0)
                {
                    await conn.ExecuteAsync("DELETE FROM \"HdHhdVu\" WHERE \"invoiceId\" = @Id;", new { inv.Id }, transaction: tx);
                    foreach (var line in inv.Lines)
                    {
                        line.Id = Guid.NewGuid().ToString();
                        line.InvoiceId = inv.Id;
                        await conn.ExecuteAsync(@"
                            INSERT INTO ""HdHhdVu"" (
                                ""id"", ""dgia"", ""dvtinh"", ""ltsuat"", ""sluong"", ""stckhau"", ""stt"", ""tchat"", ""ten"",
                                ""thtien"", ""tlckhau"", ""tsuat"", ""tthue"", ""sxep"", ""dvtte"", ""tgia"", ""mhhdvu"", ""invoiceId""
                            ) VALUES (
                                @Id, @Dgia, @Dvtinh, @Ltsuat, @Sluong, @Stckhau, @Stt, @Tchat, @Ten,
                                @Thtien, @Tlckhau, @Tsuat, @Tthue, @Sxep, @Dvtte, @Tgia, @Mhhdvu, @InvoiceId
                            );", line, transaction: tx);
                    }
                }
            }

            await tx.CommitAsync();
            return (inserted, updated);
        }

        // ==================== QUERY & FILTERS ====================
        public async Task<(List<FdiInvoiceEntity> Items, int TotalCount)> QueryInvoicesAsync(InvoiceFilter f, bool includeLines = false)
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            var where = new StringBuilder(@"
                WHERE ""companyTaxCode"" = @CompanyTaxCode
                  AND ""invoiceType"" = CAST(@InvoiceType AS ""InvoiceType"") ");

            var p = new DynamicParameters();
            p.Add("CompanyTaxCode", f.CompanyTaxCode.Trim());
            p.Add("InvoiceType", f.InvoiceType.Trim().ToUpperInvariant());

            if (f.DateFrom.HasValue)
            {
                where.Append(" AND \"tdlap\" >= @DateFrom ");
                p.Add("DateFrom", f.DateFrom.Value.Date);
            }
            if (f.DateTo.HasValue)
            {
                where.Append(" AND \"tdlap\" < @DateToExclusive ");
                p.Add("DateToExclusive", f.DateTo.Value.Date.AddDays(1));
            }
            if (!string.IsNullOrWhiteSpace(f.PartnerMst))
            {
                string col = f.InvoiceType.Equals("PURCHASE", StringComparison.OrdinalIgnoreCase) ? "\"nbmst\"" : "\"nmmst\"";
                where.Append($" AND COALESCE({col}, '') ILIKE @PartnerMst ");
                p.Add("PartnerMst", $"%{f.PartnerMst.Trim()}%");
            }
            if (!string.IsNullOrWhiteSpace(f.BuyerCccd))
            {
                where.Append(" AND COALESCE(\"nmcmnd\", '') ILIKE @BuyerCccd ");
                p.Add("BuyerCccd", $"%{f.BuyerCccd.Trim()}%");
            }
            if (f.Tthai.HasValue)
            {
                where.Append(" AND \"tthai\" = @Tthai ");
                p.Add("Tthai", f.Tthai.Value);
            }
            if (f.Ttxly.HasValue)
            {
                where.Append(" AND \"ttxly\" = @Ttxly ");
                p.Add("Ttxly", f.Ttxly.Value);
            }
            if (f.Khmshdon.HasValue)
            {
                where.Append(" AND \"khmshdon\" = @Khmshdon ");
                p.Add("Khmshdon", f.Khmshdon.Value);
            }
            if (!string.IsNullOrWhiteSpace(f.Khhdon))
            {
                where.Append(" AND COALESCE(\"khhdon\", '') ILIKE @Khhdon ");
                p.Add("Khhdon", $"%{f.Khhdon.Trim()}%");
            }
            if (f.Shdon.HasValue)
            {
                where.Append(" AND \"shdon\" = @Shdon ");
                p.Add("Shdon", f.Shdon.Value);
            }
            if (f.OnlyUyNhiem == true)
            {
                where.Append(" AND \"tchat\" = 2 ");
            }

            int total = await conn.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM \"Invoice\" {where};", p);

            p.Add("Limit", f.Limit > 0 ? f.Limit : 50);
            p.Add("Offset", Math.Max(0, f.Offset));

            var sql = $@"
                SELECT ""id"", CAST(""invoiceType"" AS TEXT) AS InvoiceType, ""ghiChu"", ""khmshdon"", ""khhdon"", ""shdon"",
                       ""tdlap"", ""nky"", ""mhdon"", ""dvtte"", ""nbten"", ""nbmst"", ""nbdchi"",
                       ""nmten"", ""nmtnmua"", ""nmmst"", ""nmdchi"", ""tthai"", ""ttxly"", ""tchat"",
                       ""tgtttbso"", ""tgtphi"", ""ttcktmai"", ""thtttoan"", ""tgtthue"", ""tgtcthue"", ""tgia"",
                       ""ladhddt"", ""nbsdthoai"", ""nbwebsite"", ""tgtttbchu"", ""khmshdgoc"", ""khhdgoc"", ""shdgoc"",
                       ""cqt"", ""nbstkhoan"", ""nbtnhang"", ""nmstkhoan"", ""nmcmnd"", ""fileName"", ""folderUrl"",
                       ""trangThaiHoatDongNNT"", ""relativeInvoiceGroupId"", ""traCuuUrl"", ""traCuuKey"", ""tvandnkntt"", ""ngcnhat"", ""cqtcks"",
                       ""originalPdfStatus"", ""originalPdfProvider"", ""originalPdfDriveFileId"", ""originalPdfFileName"", ""originalPdfSize"", ""originalPdfError"", ""originalPdfUpdatedAt"",
                       COALESCE(""isTuChoiKeKhai"", FALSE) AS IsTuChoiKeKhai,
                       COALESCE(""isKhongDuDieuKienKhauTru"", FALSE) AS IsKhongDuDieuKienKhauTru,
                       ""isNotForDeclaration"", ""isErrorInvoice"", ""createdAt"", ""updatedAt"", ""companyTaxCode""
                FROM ""Invoice"" {where}
                ORDER BY ""tdlap"" DESC NULLS LAST, ""shdon"" DESC, ""id"" DESC
                LIMIT @Limit OFFSET @Offset;";

            var items = (await conn.QueryAsync<FdiInvoiceEntity>(sql, p)).ToList();

            if (includeLines && items.Count > 0)
            {
                var ids = items.Select(x => x.Id).ToArray();
                var allLines = (await conn.QueryAsync<HdHhdVuEntity>(
                    "SELECT * FROM \"HdHhdVu\" WHERE \"invoiceId\" = ANY(@Ids) ORDER BY \"stt\" ASC;",
                    new { Ids = ids })).ToLookup(x => x.InvoiceId);
                foreach (var it in items)
                {
                    it.Lines = allLines[it.Id].ToList();
                }
            }

            return (items, total);
        }

        public async Task<List<FdiInvoiceEntity>> QueryRelatedInvoicesAsync(string companyTaxCode,
            string invoiceType, IReadOnlyCollection<string> anchorIds)
        {
            if (anchorIds.Count == 0) return new List<FdiInvoiceEntity>();
            await using var conn = new NpgsqlConnection(_connectionString);
            const string sql = @"
                WITH anchors AS (
                    SELECT * FROM ""Invoice""
                    WHERE ""id"" = ANY(@AnchorIds)
                      AND ""companyTaxCode"" = @CompanyTaxCode
                      AND ""invoiceType"" = CAST(@InvoiceType AS ""InvoiceType"")
                )
                SELECT i.""id"", CAST(i.""invoiceType"" AS TEXT) AS InvoiceType, i.*
                FROM ""Invoice"" i
                WHERE i.""companyTaxCode"" = @CompanyTaxCode
                  AND i.""invoiceType"" = CAST(@InvoiceType AS ""InvoiceType"")
                  AND EXISTS (
                    SELECT 1 FROM anchors a
                    WHERE (a.""relativeInvoiceGroupId"" IS NOT NULL
                           AND i.""relativeInvoiceGroupId"" = a.""relativeInvoiceGroupId"")
                       OR (i.""nbmst"" = a.""nbmst"" AND
                           ((i.""shdgoc"" = a.""shdon"" AND
                             (i.""khmshdgoc"" IS NULL OR i.""khmshdgoc"" = '' OR
                              i.""khmshdgoc"" = a.""khmshdon""::text) AND
                             (i.""khhdgoc"" IS NULL OR i.""khhdgoc"" = a.""khhdon""))
                            OR (a.""shdgoc"" = i.""shdon"" AND
                                (a.""khmshdgoc"" IS NULL OR a.""khmshdgoc"" = '' OR
                                 a.""khmshdgoc"" = i.""khmshdon""::text) AND
                                (a.""khhdgoc"" IS NULL OR a.""khhdgoc"" = i.""khhdon""))))
                  )
                ORDER BY i.""tdlap"", i.""shdon"";";
            var invoices = (await conn.QueryAsync<FdiInvoiceEntity>(sql,
                new { CompanyTaxCode = companyTaxCode.Trim(), InvoiceType = invoiceType,
                    AnchorIds = anchorIds.ToArray() })).ToList();
            if (invoices.Count == 0) return invoices;
            var lines = (await conn.QueryAsync<HdHhdVuEntity>(
                "SELECT * FROM \"HdHhdVu\" WHERE \"invoiceId\" = ANY(@Ids) ORDER BY \"stt\" ASC;",
                new { Ids = invoices.Select(x => x.Id).ToArray() })).ToLookup(x => x.InvoiceId);
            foreach (var invoice in invoices) invoice.Lines = lines[invoice.Id].ToList();
            return invoices;
        }

        public async Task<FdiInvoiceEntity?> GetInvoiceByIdAsync(string id)
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            var inv = await conn.QueryFirstOrDefaultAsync<FdiInvoiceEntity>(@"
                SELECT ""id"", CAST(""invoiceType"" AS TEXT) AS InvoiceType, * FROM ""Invoice"" WHERE ""id"" = @Id;",
                new { Id = id });
            if (inv == null) return null;

            inv.Lines = (await conn.QueryAsync<HdHhdVuEntity>(
                "SELECT * FROM \"HdHhdVu\" WHERE \"invoiceId\" = @Id ORDER BY \"stt\" ASC;",
                new { Id = id })).ToList();
            return inv;
        }

        public async Task<List<FlatInvoiceLineDto>> QueryFlatLinesAsync(InvoiceFilter f)
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            var sql = new StringBuilder(@"
                SELECT i.""id"" AS InvoiceId, CAST(i.""invoiceType"" AS TEXT) AS InvoiceType,
                       i.""khmshdon"", i.""khhdon"", i.""shdon"", i.""tdlap"",
                       i.""nbmst"", i.""nbten"", i.""nmmst"", COALESCE(i.""nmten"", i.""nmtnmua"") AS Nmten,
                       h.""stt"", h.""tchat"", h.""mhhdvu"", h.""ten"", h.""dvtinh"",
                       h.""sluong"", h.""dgia"", h.""thtien"", h.""ltsuat"", h.""tthue""
                FROM ""HdHhdVu"" h
                INNER JOIN ""Invoice"" i ON i.""id"" = h.""invoiceId""
                WHERE i.""companyTaxCode"" = @CompanyTaxCode
                  AND i.""invoiceType"" = CAST(@InvoiceType AS ""InvoiceType"") ");

            var p = new DynamicParameters();
            p.Add("CompanyTaxCode", f.CompanyTaxCode.Trim());
            p.Add("InvoiceType", f.InvoiceType.Trim().ToUpperInvariant());

            if (f.DateFrom.HasValue) { sql.Append(" AND i.\"tdlap\" >= @DateFrom "); p.Add("DateFrom", f.DateFrom.Value.Date); }
            if (f.DateTo.HasValue) { sql.Append(" AND i.\"tdlap\" <= @DateTo "); p.Add("DateTo", f.DateTo.Value.Date.AddDays(1).AddSeconds(-1)); }
            if (f.Shdon.HasValue) { sql.Append(" AND i.\"shdon\" = @Shdon "); p.Add("Shdon", f.Shdon.Value); }
            if (!string.IsNullOrWhiteSpace(f.Khhdon)) { sql.Append(" AND i.\"khhdon\" ILIKE @Khhdon "); p.Add("Khhdon", $"%{f.Khhdon.Trim()}%"); }

            sql.Append(" ORDER BY i.\"tdlap\" DESC NULLS LAST, i.\"shdon\" DESC, h.\"stt\" ASC;");
            return (await conn.QueryAsync<FlatInvoiceLineDto>(sql.ToString(), p)).ToList();
        }

        public async Task<bool> UpdateInvoiceFlagsAsync(string invoiceId, bool? isTuChoiKeKhai, bool? isKhongDuDkKhauTru, bool? isNotForDeclaration)
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            int affected = await conn.ExecuteAsync(@"
                UPDATE ""Invoice"" SET
                    ""isTuChoiKeKhai"" = COALESCE(@IsTuChoi, ""isTuChoiKeKhai""),
                    ""isKhongDuDieuKienKhauTru"" = COALESCE(@IsKhongDk, ""isKhongDuDieuKienKhauTru""),
                    ""isNotForDeclaration"" = COALESCE(@IsNotDecl, ""isNotForDeclaration""),
                    ""updatedAt"" = NOW()
                WHERE ""id"" = @Id;",
                new { Id = invoiceId, IsTuChoi = isTuChoiKeKhai, IsKhongDk = isKhongDuDkKhauTru, IsNotDecl = isNotForDeclaration });
            return affected > 0;
        }

        public async Task<bool> UpdateOriginalPdfMetadataAsync(
            string invoiceId,
            string status,
            string? provider,
            string? driveFileId,
            string? fileName,
            long? fileSize,
            string? error)
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            int affected = await conn.ExecuteAsync(@"
                UPDATE ""Invoice"" SET
                    ""originalPdfStatus"" = @Status,
                    ""originalPdfProvider"" = COALESCE(NULLIF(@Provider, ''), ""originalPdfProvider""),
                    ""originalPdfDriveFileId"" = COALESCE(NULLIF(@DriveFileId, ''), ""originalPdfDriveFileId""),
                    ""originalPdfFileName"" = COALESCE(NULLIF(@FileName, ''), ""originalPdfFileName""),
                    ""originalPdfSize"" = COALESCE(@FileSize, ""originalPdfSize""),
                    ""originalPdfError"" = @Error,
                    ""originalPdfUpdatedAt"" = NOW(),
                    ""updatedAt"" = NOW()
                WHERE ""id"" = @Id;",
                new
                {
                    Id = invoiceId,
                    Status = status,
                    Provider = provider,
                    DriveFileId = driveFileId,
                    FileName = fileName,
                    FileSize = fileSize,
                    Error = error
                });
            return affected > 0;
        }

        // ==================== SUPPLIERS (NhaCungCap) ====================
        public async Task<int> ExtractSuppliersFromInvoicesAsync(string companyTaxCode, DateTime? from = null, DateTime? to = null)
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            var sql = new StringBuilder(@"
                INSERT INTO ""NhaCungCap"" (""id"", ""mst"", ""name"", ""address"", ""status"", ""statusChecked"", ""updatedAt"")
                SELECT DISTINCT ON (TRIM(i.""nbmst""))
                       gen_random_uuid()::TEXT,
                       TRIM(i.""nbmst""),
                       MAX(i.""nbten""),
                       MAX(i.""nbdchi""),
                       'Chưa kiểm tra',
                       FALSE,
                       NOW()
                FROM ""Invoice"" i
                WHERE i.""companyTaxCode"" = @CompanyTaxCode
                  AND i.""invoiceType"" = 'PURCHASE'
                  AND COALESCE(TRIM(i.""nbmst""), '') <> '' ");

            var p = new DynamicParameters();
            p.Add("CompanyTaxCode", companyTaxCode.Trim());
            if (from.HasValue) { sql.Append(" AND i.\"tdlap\" >= @From "); p.Add("From", from.Value.Date); }
            if (to.HasValue) { sql.Append(" AND i.\"tdlap\" <= @To "); p.Add("To", to.Value.Date.AddDays(1).AddSeconds(-1)); }

            sql.Append(@"
                GROUP BY TRIM(i.""nbmst"")
                ON CONFLICT (""mst"") DO UPDATE SET
                    ""name"" = COALESCE(NULLIF(""NhaCungCap"".""name"", ''), EXCLUDED.""name""),
                    ""address"" = COALESCE(NULLIF(""NhaCungCap"".""address"", ''), EXCLUDED.""address"");");

            // Tránh phụ thuộc pgcrypto bằng INSERT từ danh sách C#
            var distinctRows = (await conn.QueryAsync<(string Mst, string? Name, string? Address)>(@"
                SELECT TRIM(i.""nbmst"") AS Mst, MAX(i.""nbten"") AS Name, MAX(i.""nbdchi"") AS Address
                FROM ""Invoice"" i
                WHERE i.""companyTaxCode"" = @CompanyTaxCode
                  AND i.""invoiceType"" = 'PURCHASE'
                  AND COALESCE(TRIM(i.""nbmst""), '') <> ''
                  " + (from.HasValue ? " AND i.\"tdlap\" >= @From " : "") +
                  (to.HasValue ? " AND i.\"tdlap\" <= @To " : "") + @"
                GROUP BY TRIM(i.""nbmst"");", p)).ToList();

            int count = 0;
            foreach (var r in distinctRows)
            {
                await conn.ExecuteAsync(@"
                    INSERT INTO ""NhaCungCap"" (""id"", ""mst"", ""name"", ""address"", ""status"", ""statusChecked"", ""createdAt"", ""updatedAt"")
                    VALUES (@Id, @Mst, @Name, @Address, 'Chưa kiểm tra', FALSE, NOW(), NOW())
                    ON CONFLICT (""mst"") DO UPDATE SET
                        ""name"" = COALESCE(NULLIF(""NhaCungCap"".""name"", ''), EXCLUDED.""name""),
                        ""address"" = COALESCE(NULLIF(""NhaCungCap"".""address"", ''), EXCLUDED.""address"");",
                    new { Id = Guid.NewGuid().ToString(), r.Mst, r.Name, r.Address });
                count++;
            }
            return count;
        }

        public async Task<List<NhaCungCapEntity>> GetSuppliersAsync(string companyTaxCode, string? search = null)
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            var sql = new StringBuilder(@"
                SELECT n.*,
                       COALESCE(agg.Cnt, 0) AS InvoiceCount,
                       COALESCE(agg.Tot, 0) AS TotalAmount
                FROM ""NhaCungCap"" n
                INNER JOIN (
                    SELECT TRIM(""nbmst"") AS Mst, COUNT(*) AS Cnt, COALESCE(SUM(""tgtttbso""), 0) AS Tot
                    FROM ""Invoice""
                    WHERE ""companyTaxCode"" = @CompanyTaxCode AND ""invoiceType"" = 'PURCHASE'
                    GROUP BY TRIM(""nbmst"")
                ) agg ON agg.Mst = n.""mst""
                WHERE 1=1 ");

            var p = new DynamicParameters();
            p.Add("CompanyTaxCode", companyTaxCode.Trim());
            if (!string.IsNullOrWhiteSpace(search))
            {
                sql.Append(" AND (n.\"mst\" ILIKE @Search OR COALESCE(n.\"name\", '') ILIKE @Search) ");
                p.Add("Search", $"%{search.Trim()}%");
            }
            sql.Append(" ORDER BY n.\"statusChecked\" ASC, n.\"updatedAt\" DESC;");
            return (await conn.QueryAsync<NhaCungCapEntity>(sql.ToString(), p)).ToList();
        }

        public async Task UpsertSupplierResultAsync(string companyTaxCode, NhaCungCapEntity sup)
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            if (string.IsNullOrWhiteSpace(sup.Id)) sup.Id = Guid.NewGuid().ToString();

            await conn.ExecuteAsync(@"
                INSERT INTO ""NhaCungCap"" (""id"", ""mst"", ""newMst"", ""name"", ""address"", ""status"", ""statusChecked"", ""createdAt"", ""updatedAt"")
                VALUES (@Id, @Mst, @NewMst, @Name, @Address, @Status, @StatusChecked, NOW(), NOW())
                ON CONFLICT (""mst"") DO UPDATE SET
                    ""newMst"" = COALESCE(@NewMst, ""NhaCungCap"".""newMst""),
                    ""name"" = COALESCE(NULLIF(@Name, ''), ""NhaCungCap"".""name""),
                    ""address"" = COALESCE(NULLIF(@Address, ''), ""NhaCungCap"".""address""),
                    ""status"" = @Status,
                    ""statusChecked"" = @StatusChecked,
                    ""updatedAt"" = NOW();", sup);

            bool risky = IsRiskyStatus(sup.Status);
            await conn.ExecuteAsync(@"
                UPDATE ""Invoice"" SET
                    ""trangThaiHoatDongNNT"" = @Status,
                    ""isErrorInvoice"" = @Risky,
                    ""updatedAt"" = NOW()
                WHERE ""companyTaxCode"" = @CompanyTaxCode
                  AND ""invoiceType"" = 'PURCHASE'
                  AND TRIM(""nbmst"") = @Mst;",
                new { CompanyTaxCode = companyTaxCode.Trim(), Mst = sup.Mst.Trim(), sup.Status, Risky = risky });
        }

        public static bool IsRiskyStatus(string? status) =>
            !string.IsNullOrWhiteSpace(status) &&
            (status.Contains("ngừng", StringComparison.OrdinalIgnoreCase) ||
             status.Contains("rủi ro", StringComparison.OrdinalIgnoreCase) ||
             status.Contains("đóng MST", StringComparison.OrdinalIgnoreCase));

        // ==================== SYNC HISTORY ====================
        public async Task AddSyncHistoryAsync(SyncHistoryEntity log)
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            if (string.IsNullOrWhiteSpace(log.Id)) log.Id = Guid.NewGuid().ToString();
            await conn.ExecuteAsync(@"
                INSERT INTO ""SyncHistory"" (
                    ""id"", ""dateFrom"", ""dateTo"", ""companyTaxCode"", ""description"",
                    ""totalDocument"", ""syncedDocument"", ""status"", ""documentTye"", ""type"", ""createdAt""
                ) VALUES (
                    @Id, @DateFrom, @DateTo, @CompanyTaxCode, @Description,
                    @TotalDocument, @SyncedDocument,
                    CAST(@Status AS ""SyncHistoryStatus""),
                    CAST(@DocumentTye AS ""SyncHistoryDocumentType""),
                    CAST(@Type AS ""SyncHistoryType""),
                    NOW()
                );", log);
        }

        public async Task<List<SyncHistoryEntity>> GetSyncHistoriesAsync(string companyTaxCode)
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            return (await conn.QueryAsync<SyncHistoryEntity>(@"
                SELECT ""id"", ""dateFrom"", ""dateTo"", ""companyTaxCode"", ""description"",
                       ""totalDocument"", ""syncedDocument"",
                       CAST(""status"" AS TEXT) AS Status,
                       CAST(""documentTye"" AS TEXT) AS DocumentTye,
                       CAST(""type"" AS TEXT) AS Type,
                       ""createdAt""
                FROM ""SyncHistory""
                WHERE ""companyTaxCode"" = @CompanyTaxCode
                ORDER BY ""createdAt"" DESC LIMIT 100;",
                new { CompanyTaxCode = companyTaxCode.Trim() })).ToList();
        }

        public async Task<List<OriginalInvoiceSettingEntity>> GetOriginalInvoiceSettingsAsync(string companyTaxCode)
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            return (await conn.QueryAsync<OriginalInvoiceSettingEntity>(@"
                SELECT ""companyTaxCode"", ""sellerTaxCode"", ""provider"", ""lookupUrl"", ""updatedAt""
                FROM ""OriginalInvoiceSetting""
                WHERE ""companyTaxCode"" = @CompanyTaxCode
                ORDER BY ""updatedAt"" DESC;",
                new { CompanyTaxCode = companyTaxCode.Trim() })).ToList();
        }

        public async Task<OriginalInvoiceSettingEntity?> GetOriginalInvoiceSettingAsync(string companyTaxCode, string sellerTaxCode)
        {
            if (string.IsNullOrWhiteSpace(sellerTaxCode)) return null;
            await using var conn = new NpgsqlConnection(_connectionString);
            return await conn.QueryFirstOrDefaultAsync<OriginalInvoiceSettingEntity>(@"
                SELECT ""companyTaxCode"", ""sellerTaxCode"", ""provider"", ""lookupUrl"", ""updatedAt""
                FROM ""OriginalInvoiceSetting""
                WHERE ""companyTaxCode"" = @CompanyTaxCode AND ""sellerTaxCode"" = @SellerTaxCode;",
                new { CompanyTaxCode = companyTaxCode.Trim(), SellerTaxCode = sellerTaxCode.Trim() });
        }

        public async Task UpsertOriginalInvoiceSettingAsync(OriginalInvoiceSettingEntity setting)
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.ExecuteAsync(@"
                INSERT INTO ""OriginalInvoiceSetting"" (""companyTaxCode"", ""sellerTaxCode"", ""provider"", ""lookupUrl"", ""updatedAt"")
                VALUES (@CompanyTaxCode, @SellerTaxCode, @Provider, @LookupUrl, NOW())
                ON CONFLICT (""companyTaxCode"", ""sellerTaxCode"") DO UPDATE SET
                    ""provider"" = COALESCE(NULLIF(@Provider, ''), ""OriginalInvoiceSetting"".""provider""),
                    ""lookupUrl"" = @LookupUrl,
                    ""updatedAt"" = NOW();",
                new
                {
                    CompanyTaxCode = setting.CompanyTaxCode.Trim(),
                    SellerTaxCode = setting.SellerTaxCode.Trim(),
                    Provider = setting.Provider?.Trim(),
                    LookupUrl = setting.LookupUrl.Trim()
                });
        }
    }
}
