using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Dapper;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Npgsql;

namespace FdiEInvoice.Core.Data
{
    public static class PostgresSchemaInitializer
    {
        public static async Task EnsureDatabaseAndSchemaAsync(string host, int port, string database, string username, string password)
        {
            var adminCs = new NpgsqlConnectionStringBuilder
            {
                Host = host,
                Port = port,
                Database = "postgres",
                Username = username,
                Password = password,
                Timeout = 10
            }.ConnectionString;

            await using (var adminConn = new NpgsqlConnection(adminCs))
            {
                await adminConn.OpenAsync();
                bool exists = await adminConn.ExecuteScalarAsync<bool>(
                    "SELECT EXISTS(SELECT 1 FROM pg_database WHERE datname = @Db);",
                    new { Db = database });
                if (!exists)
                {
                    string safeDb = database.Replace("\"", "\"\"");
                    await adminConn.ExecuteAsync($"CREATE DATABASE \"{safeDb}\";");
                }
            }

            var targetCs = new NpgsqlConnectionStringBuilder
            {
                Host = host,
                Port = port,
                Database = database,
                Username = username,
                Password = password,
                Timeout = 10
            }.ConnectionString;

            await using var conn = new NpgsqlConnection(targetCs);
            await conn.OpenAsync();
            await EnsureSchemaOnOpenConnectionAsync(conn);
        }

        public static async Task EnsureSchemaOnOpenConnectionAsync(NpgsqlConnection conn)
        {
            const string ddl = @"
DO $$ BEGIN
    CREATE TYPE ""InvoiceType"" AS ENUM ('PURCHASE', 'SOLD');
EXCEPTION WHEN duplicate_object THEN NULL; END $$;

DO $$ BEGIN
    CREATE TYPE ""SyncHistoryType"" AS ENUM ('HDDT', 'TDT');
EXCEPTION WHEN duplicate_object THEN NULL; END $$;

DO $$ BEGIN
    CREATE TYPE ""SyncHistoryDocumentType"" AS ENUM ('PURCHASE_INVOICE', 'SOLD_INVOICE', 'TO_KHAI', 'GIAY_NOP_TIEN', 'AUTO_SCHEDULE', 'IMPORT_XML', 'PURCHASE', 'SOLD', 'ALL');
EXCEPTION WHEN duplicate_object THEN NULL; END $$;

ALTER TYPE ""SyncHistoryDocumentType"" ADD VALUE IF NOT EXISTS 'AUTO_SCHEDULE';
ALTER TYPE ""SyncHistoryDocumentType"" ADD VALUE IF NOT EXISTS 'IMPORT_XML';
ALTER TYPE ""SyncHistoryDocumentType"" ADD VALUE IF NOT EXISTS 'PURCHASE';
ALTER TYPE ""SyncHistoryDocumentType"" ADD VALUE IF NOT EXISTS 'SOLD';
ALTER TYPE ""SyncHistoryDocumentType"" ADD VALUE IF NOT EXISTS 'ALL';

DO $$ BEGIN
    CREATE TYPE ""SyncHistoryStatus"" AS ENUM ('IN_PROGRESS', 'COMPLETED', 'ERROR', 'SKIPPED');
EXCEPTION WHEN duplicate_object THEN NULL; END $$;

ALTER TYPE ""SyncHistoryStatus"" ADD VALUE IF NOT EXISTS 'SKIPPED';

DO $$ BEGIN
    CREATE TYPE ""ToKhaiSource"" AS ENUM ('DICH_VU_CONG', 'THUE_DIEN_TU');
EXCEPTION WHEN duplicate_object THEN NULL; END $$;

CREATE TABLE IF NOT EXISTS ""CompanyAccount"" (
    ""id"" TEXT PRIMARY KEY,
    ""taxCode"" TEXT NOT NULL UNIQUE,
    ""companyName"" TEXT NOT NULL DEFAULT '',
    ""gdtUsername"" TEXT,
    ""gdtPassword"" TEXT,
    ""tdtUsername"" TEXT,
    ""tdtPassword"" TEXT,
    ""companyType"" TEXT DEFAULT 'DN',
    ""savedToken"" TEXT,
    ""tokenUpdatedAt"" TIMESTAMP(3),
    ""defaultExportFolder"" TEXT
);

ALTER TABLE ""CompanyAccount"" ADD COLUMN IF NOT EXISTS ""tdtUsername"" TEXT;
ALTER TABLE ""CompanyAccount"" ADD COLUMN IF NOT EXISTS ""tdtPassword"" TEXT;
ALTER TABLE ""CompanyAccount"" ADD COLUMN IF NOT EXISTS ""companyType"" TEXT DEFAULT 'DN';

CREATE TABLE IF NOT EXISTS ""RelativeInvoiceGroup"" (
    ""id"" TEXT PRIMARY KEY
);

CREATE TABLE IF NOT EXISTS ""Invoice"" (
    ""id"" TEXT NOT NULL,
    ""invoiceType"" ""InvoiceType"" NOT NULL,
    ""ghiChu"" TEXT,
    ""khmshdon"" INTEGER NOT NULL,
    ""khhdon"" TEXT,
    ""shdon"" INTEGER NOT NULL,
    ""tdlap"" TIMESTAMP(3),
    ""nky"" TEXT,
    ""mhdon"" TEXT,
    ""cqtcks"" TEXT,
    ""dvtte"" TEXT,
    ""nbten"" TEXT,
    ""nbmst"" TEXT,
    ""nbdchi"" TEXT,
    ""nmten"" TEXT,
    ""nmtnmua"" TEXT,
    ""nmmst"" TEXT,
    ""nmdchi"" TEXT,
    ""tthai"" INTEGER NOT NULL,
    ""ttxly"" INTEGER NOT NULL,
    ""tchat"" INTEGER,
    ""traCuuUrl"" TEXT,
    ""traCuuKey"" TEXT,
    ""tvandnkntt"" TEXT,
    ""tgtttbso"" DOUBLE PRECISION,
    ""tgtphi"" DOUBLE PRECISION,
    ""ttcktmai"" DOUBLE PRECISION,
    ""thtttoan"" TEXT,
    ""nbcks"" TEXT,
    ""ttkhac"" JSONB,
    ""cttkhac"" JSONB,
    ""ttttkhac"" JSONB,
    ""nbttkhac"" JSONB,
    ""tgtthue"" DOUBLE PRECISION,
    ""tgtcthue"" DOUBLE PRECISION,
    ""tgia"" DOUBLE PRECISION,
    ""ntnhan"" TEXT,
    ""thlap"" INTEGER,
    ""thdon"" TEXT,
    ""ladhddt"" INTEGER,
    ""nbsdthoai"" TEXT,
    ""nbwebsite"" TEXT,
    ""tgtttbchu"" TEXT,
    ""khmshdgoc"" TEXT,
    ""khhdgoc"" TEXT,
    ""shdgoc"" INTEGER,
    ""mtdtchieu"" TEXT,
    ""cqt"" TEXT,
    ""ncnhat"" TEXT,
    ""ngcnhat"" TEXT,
    ""gchu"" TEXT,
    ""nbstkhoan"" TEXT,
    ""nbtnhang"" TEXT,
    ""nmstkhoan"" TEXT,
    ""thttltsuat"" JSONB,
    ""nmmdvqhnsach"" TEXT,
    ""nmshchieu"" TEXT,
    ""nmcmnd"" TEXT,
    ""qrcode"" TEXT,
    ""fileName"" TEXT,
    ""folderUrl"" TEXT,
    ""trangThaiHoatDongNNT"" TEXT DEFAULT '',
    ""relativeInvoiceGroupId"" TEXT REFERENCES ""RelativeInvoiceGroup""(""id"") ON DELETE SET NULL,
    ""isTuChoiKeKhai"" BOOLEAN DEFAULT FALSE,
    ""isKhongDuDieuKienKhauTru"" BOOLEAN DEFAULT FALSE,
    ""isNotForDeclaration"" BOOLEAN NOT NULL DEFAULT FALSE,
    ""isErrorInvoice"" BOOLEAN NOT NULL DEFAULT FALSE,
    ""hkdReplacementAction"" TEXT DEFAULT '',
    ""hkdDiscountHandled"" BOOLEAN NOT NULL DEFAULT FALSE,
    ""createdAt"" TIMESTAMP(3) DEFAULT CURRENT_TIMESTAMP,
    ""updatedAt"" TIMESTAMP(3),
    ""companyTaxCode"" TEXT NOT NULL,
    CONSTRAINT ""Invoice_pkey"" PRIMARY KEY (""id"")
);

ALTER TABLE ""Invoice"" ADD COLUMN IF NOT EXISTS ""traCuuUrl"" TEXT;
ALTER TABLE ""Invoice"" ADD COLUMN IF NOT EXISTS ""traCuuKey"" TEXT;
ALTER TABLE ""Invoice"" ADD COLUMN IF NOT EXISTS ""tvandnkntt"" TEXT;
ALTER TABLE ""Invoice"" ADD COLUMN IF NOT EXISTS ""nbcks"" TEXT;
ALTER TABLE ""Invoice"" ADD COLUMN IF NOT EXISTS ""ttkhac"" JSONB;
ALTER TABLE ""Invoice"" ADD COLUMN IF NOT EXISTS ""cttkhac"" JSONB;
ALTER TABLE ""Invoice"" ADD COLUMN IF NOT EXISTS ""ttttkhac"" JSONB;
ALTER TABLE ""Invoice"" ADD COLUMN IF NOT EXISTS ""nbttkhac"" JSONB;
ALTER TABLE ""Invoice"" ADD COLUMN IF NOT EXISTS ""ntnhan"" TEXT;
ALTER TABLE ""Invoice"" ADD COLUMN IF NOT EXISTS ""thlap"" INTEGER;
ALTER TABLE ""Invoice"" ADD COLUMN IF NOT EXISTS ""thdon"" TEXT;
ALTER TABLE ""Invoice"" ADD COLUMN IF NOT EXISTS ""mtdtchieu"" TEXT;
ALTER TABLE ""Invoice"" ADD COLUMN IF NOT EXISTS ""ncnhat"" TEXT;
ALTER TABLE ""Invoice"" ADD COLUMN IF NOT EXISTS ""ngcnhat"" TEXT;
ALTER TABLE ""Invoice"" ADD COLUMN IF NOT EXISTS ""gchu"" TEXT;
ALTER TABLE ""Invoice"" ADD COLUMN IF NOT EXISTS ""thttltsuat"" JSONB;
ALTER TABLE ""Invoice"" ADD COLUMN IF NOT EXISTS ""nmmdvqhnsach"" TEXT;
ALTER TABLE ""Invoice"" ADD COLUMN IF NOT EXISTS ""nmshchieu"" TEXT;
ALTER TABLE ""Invoice"" ADD COLUMN IF NOT EXISTS ""qrcode"" TEXT;
ALTER TABLE ""Invoice"" ADD COLUMN IF NOT EXISTS ""hkdReplacementAction"" TEXT DEFAULT '';
ALTER TABLE ""Invoice"" ADD COLUMN IF NOT EXISTS ""hkdDiscountHandled"" BOOLEAN NOT NULL DEFAULT FALSE;
ALTER TABLE ""Invoice"" ADD COLUMN IF NOT EXISTS ""originalPdfStatus"" TEXT;
ALTER TABLE ""Invoice"" ADD COLUMN IF NOT EXISTS ""originalPdfProvider"" TEXT;
ALTER TABLE ""Invoice"" ADD COLUMN IF NOT EXISTS ""originalPdfDriveFileId"" TEXT;
ALTER TABLE ""Invoice"" ADD COLUMN IF NOT EXISTS ""originalPdfFileName"" TEXT;
ALTER TABLE ""Invoice"" ADD COLUMN IF NOT EXISTS ""originalPdfSize"" BIGINT;
ALTER TABLE ""Invoice"" ADD COLUMN IF NOT EXISTS ""originalPdfError"" TEXT;
ALTER TABLE ""Invoice"" ADD COLUMN IF NOT EXISTS ""originalPdfUpdatedAt"" TIMESTAMP(3);

CREATE INDEX IF NOT EXISTS ""IX_Invoice_Lookup""
    ON ""Invoice"" (""companyTaxCode"", ""invoiceType"", ""khmshdon"", ""khhdon"", ""shdon"");

CREATE TABLE IF NOT EXISTS ""OriginalInvoiceSetting"" (
    ""companyTaxCode"" TEXT NOT NULL,
    ""sellerTaxCode"" TEXT NOT NULL,
    ""provider"" TEXT,
    ""lookupUrl"" TEXT NOT NULL,
    ""updatedAt"" TIMESTAMP(3) DEFAULT CURRENT_TIMESTAMP,
    CONSTRAINT ""OriginalInvoiceSetting_pkey"" PRIMARY KEY (""companyTaxCode"", ""sellerTaxCode"")
);

CREATE TABLE IF NOT EXISTS ""HdHhdVu"" (
    ""id"" TEXT NOT NULL,
    ""dgia"" DOUBLE PRECISION,
    ""dvtinh"" TEXT,
    ""ltsuat"" TEXT,
    ""sluong"" DOUBLE PRECISION,
    ""stbchu"" TEXT,
    ""stckhau"" DOUBLE PRECISION,
    ""stt"" INTEGER,
    ""tchat"" INTEGER,
    ""ten"" TEXT,
    ""thtcthue"" TEXT,
    ""thtien"" DOUBLE PRECISION,
    ""tlckhau"" DOUBLE PRECISION,
    ""tsuat"" DOUBLE PRECISION,
    ""tthue"" DOUBLE PRECISION,
    ""sxep"" INTEGER,
    ""dvtte"" TEXT,
    ""tgia"" DOUBLE PRECISION,
    ""ttkhac"" JSONB,
    ""tthhdtrung"" JSONB,
    ""mhhdvu"" TEXT DEFAULT '',
    ""hkdDiscountAdjustedAmount"" DOUBLE PRECISION,
    ""invoiceId"" TEXT NOT NULL REFERENCES ""Invoice""(""id"") ON DELETE CASCADE,
    ""createdAt"" TIMESTAMP(3) NOT NULL DEFAULT CURRENT_TIMESTAMP,
    ""updatedAt"" TIMESTAMP(3) NOT NULL DEFAULT CURRENT_TIMESTAMP,
    CONSTRAINT ""HdHhdVu_pkey"" PRIMARY KEY (""id"")
);

ALTER TABLE ""HdHhdVu"" ADD COLUMN IF NOT EXISTS ""stbchu"" TEXT;
ALTER TABLE ""HdHhdVu"" ADD COLUMN IF NOT EXISTS ""thtcthue"" TEXT;
ALTER TABLE ""HdHhdVu"" ADD COLUMN IF NOT EXISTS ""ttkhac"" JSONB;
ALTER TABLE ""HdHhdVu"" ADD COLUMN IF NOT EXISTS ""tthhdtrung"" JSONB;
ALTER TABLE ""HdHhdVu"" ADD COLUMN IF NOT EXISTS ""hkdDiscountAdjustedAmount"" DOUBLE PRECISION;

CREATE INDEX IF NOT EXISTS ""IX_HdHhdVu_invoiceId"" ON ""HdHhdVu"" (""invoiceId"");

CREATE TABLE IF NOT EXISTS ""NhaCungCap"" (
    ""id"" TEXT NOT NULL,
    ""mst"" TEXT NOT NULL UNIQUE,
    ""newMst"" TEXT,
    ""name"" TEXT,
    ""internationalName"" TEXT,
    ""shortName"" TEXT,
    ""address"" TEXT,
    ""status"" TEXT,
    ""statusChecked"" BOOLEAN NOT NULL DEFAULT FALSE,
    ""createdAt"" TIMESTAMP(3) NOT NULL DEFAULT CURRENT_TIMESTAMP,
    ""updatedAt"" TIMESTAMP(3) NOT NULL DEFAULT CURRENT_TIMESTAMP,
    CONSTRAINT ""NhaCungCap_pkey"" PRIMARY KEY (""id"")
);

CREATE TABLE IF NOT EXISTS ""SyncHistory"" (
    ""id"" TEXT NOT NULL,
    ""dateFrom"" TIMESTAMP(3) NOT NULL,
    ""dateTo"" TIMESTAMP(3) NOT NULL,
    ""companyTaxCode"" TEXT NOT NULL,
    ""description"" TEXT NOT NULL,
    ""totalDocument"" INTEGER NOT NULL,
    ""syncedDocument"" INTEGER NOT NULL,
    ""status"" ""SyncHistoryStatus"" NOT NULL DEFAULT 'IN_PROGRESS',
    ""documentTye"" ""SyncHistoryDocumentType"" NOT NULL,
    ""type"" ""SyncHistoryType"" NOT NULL,
    ""createdAt"" TIMESTAMP(3) DEFAULT CURRENT_TIMESTAMP,
    CONSTRAINT ""SyncHistory_pkey"" PRIMARY KEY (""id"")
);

CREATE TABLE IF NOT EXISTS ""ToKhaiMain"" (
    ""id"" TEXT NOT NULL,
    ""toKhaiId"" TEXT NOT NULL,
    ""userName"" TEXT NOT NULL,
    ""tenTTHC"" TEXT DEFAULT '',
    ""maGiaoDich"" TEXT NOT NULL,
    ""toKhai"" TEXT NOT NULL,
    ""kyTinhThue"" TEXT NOT NULL,
    ""loaiToKhai"" TEXT NOT NULL,
    ""lanNop"" TEXT NOT NULL,
    ""lanBoSung"" TEXT NOT NULL,
    ""ngayNop"" TIMESTAMP(3) NOT NULL,
    ""noiNop"" TEXT NOT NULL,
    ""trangThai"" TEXT NOT NULL,
    ""fileUrl"" TEXT NOT NULL,
    ""source"" ""ToKhaiSource"" NOT NULL DEFAULT 'DICH_VU_CONG',
    CONSTRAINT ""ToKhaiMain_pkey"" PRIMARY KEY (""id"")
);

CREATE UNIQUE INDEX IF NOT EXISTS ""ToKhaiMain_userName_toKhaiId_source_key""
    ON ""ToKhaiMain"" (""userName"", ""toKhaiId"", ""source"");

CREATE TABLE IF NOT EXISTS ""ThongBao"" (
    ""id"" TEXT NOT NULL,
    ""stt"" TEXT NOT NULL,
    ""soThongBao"" TEXT NOT NULL,
    ""tieuDe"" TEXT NOT NULL,
    ""ngayGui"" TEXT NOT NULL,
    ""nguoiGui"" TEXT NOT NULL,
    ""fileUrl"" TEXT NOT NULL,
    ""toKhaiMainId"" TEXT NOT NULL REFERENCES ""ToKhaiMain""(""id"") ON DELETE CASCADE ON UPDATE CASCADE,
    CONSTRAINT ""ThongBao_pkey"" PRIMARY KEY (""id"")
);

CREATE TABLE IF NOT EXISTS ""ToKhaiAttachment"" (
    ""id"" TEXT NOT NULL,
    ""fileUrl"" TEXT NOT NULL,
    ""maTep"" TEXT NOT NULL,
    ""maHso"" TEXT NOT NULL,
    ""tenTep"" TEXT NOT NULL,
    ""dinhDangTep"" TEXT NOT NULL,
    ""noiDungTep"" TEXT,
    ""ecmId"" TEXT NOT NULL,
    ""toKhaiMainId"" TEXT NOT NULL REFERENCES ""ToKhaiMain""(""id"") ON DELETE CASCADE ON UPDATE CASCADE,
    CONSTRAINT ""ToKhaiAttachment_pkey"" PRIMARY KEY (""id"")
);

CREATE TABLE IF NOT EXISTS ""GiayNopTien"" (
    ""id"" TEXT NOT NULL,
    ""userName"" TEXT NOT NULL,
    ""maGiaoDich"" TEXT NOT NULL,
    ""maGiaoDichDs"" TEXT NOT NULL,
    ""lanNop"" TEXT NOT NULL,
    ""soGnt"" TEXT NOT NULL,
    ""soTien"" TEXT NOT NULL,
    ""loaiTien"" TEXT NOT NULL,
    ""trangThai"" TEXT NOT NULL,
    ""soChungTu"" TEXT NOT NULL,
    ""ngayLapGNT"" TIMESTAMP(3) NOT NULL,
    ""ngayGuiGNT"" TEXT NOT NULL,
    ""ngayNopThue"" TEXT NOT NULL,
    ""ngayNopDsChiTiet"" TEXT NOT NULL,
    ""hinhThucNop"" TEXT NOT NULL,
    ""nganHang"" TEXT NOT NULL,
    ""taiKhoanNganHang"" TEXT NOT NULL,
    ""ctuId"" TEXT,
    ""fileUrl"" TEXT NOT NULL,
    CONSTRAINT ""GiayNopTien_pkey"" PRIMARY KEY (""id"")
);

CREATE UNIQUE INDEX IF NOT EXISTS ""GiayNopTien_userName_maGiaoDich_key""
    ON ""GiayNopTien"" (""userName"", ""maGiaoDich"");

CREATE TABLE IF NOT EXISTS ""SyncSchedule"" (
    ""id"" TEXT NOT NULL PRIMARY KEY,
    ""companyTaxCode"" TEXT NOT NULL,
    ""enabled"" BOOLEAN NOT NULL DEFAULT TRUE,
    ""configJson"" JSONB NOT NULL,
    ""createdAt"" TIMESTAMP(3) NOT NULL DEFAULT CURRENT_TIMESTAMP,
    ""updatedAt"" TIMESTAMP(3) NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE INDEX IF NOT EXISTS ""SyncSchedule_companyTaxCode_idx""
    ON ""SyncSchedule"" (""companyTaxCode"");

CREATE TABLE IF NOT EXISTS ""SyncCoverageLedger"" (
    ""id"" TEXT NOT NULL PRIMARY KEY,
    ""companyTaxCode"" TEXT NOT NULL,
    ""stream"" TEXT NOT NULL,
    ""dateFrom"" DATE NOT NULL,
    ""dateTo"" DATE NOT NULL,
    ""syncDepth"" TEXT NOT NULL DEFAULT 'FULL',
    ""status"" TEXT NOT NULL DEFAULT 'COMPLETED',
    ""fetchedCount"" INTEGER NOT NULL DEFAULT 0,
    ""errorMessage"" TEXT,
    ""updatedAt"" TIMESTAMP(3) NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE INDEX IF NOT EXISTS ""SyncCoverageLedger_lookup_idx""
    ON ""SyncCoverageLedger"" (""companyTaxCode"", ""stream"", ""dateFrom"", ""dateTo"");";

            await conn.ExecuteAsync(ddl);
        }

        /// <summary>
        /// Copy dữ liệu hóa đơn + dòng hàng + nhà cung cấp + lịch sử đồng bộ từ DB gốc FDI (ReadOnly) sang DB riêng của App C#.
        /// </summary>
        public static async Task<(int InvoicesCopied, int LinesCopied, int SuppliersCopied)> CloneFromFdiDatabaseAsync(
            PostgresConfig sourceFdi,
            PostgresConfig targetOwn)
        {
            await EnsureDatabaseAndSchemaAsync(targetOwn.Host, targetOwn.Port, targetOwn.Database, targetOwn.Username, targetOwn.Password);

            string srcCs = new NpgsqlConnectionStringBuilder
            {
                Host = sourceFdi.Host, Port = sourceFdi.Port, Database = sourceFdi.Database,
                Username = sourceFdi.Username, Password = sourceFdi.Password, Timeout = 10, CommandTimeout = 120
            }.ConnectionString;

            string dstCs = new NpgsqlConnectionStringBuilder
            {
                Host = targetOwn.Host, Port = targetOwn.Port, Database = targetOwn.Database,
                Username = targetOwn.Username, Password = targetOwn.Password, Timeout = 10, CommandTimeout = 120
            }.ConnectionString;

            await using var src = new NpgsqlConnection(srcCs);
            await using var dst = new NpgsqlConnection(dstCs);
            await src.OpenAsync();
            await dst.OpenAsync();

            var groups = (await src.QueryAsync<string>("SELECT \"id\" FROM \"RelativeInvoiceGroup\";")).AsList();
            foreach (var gid in groups)
            {
                await dst.ExecuteAsync("INSERT INTO \"RelativeInvoiceGroup\" (\"id\") VALUES (@Id) ON CONFLICT (\"id\") DO NOTHING;", new { Id = gid });
            }

            var invoices = (await src.QueryAsync<FdiInvoiceEntity>(@"
                SELECT ""id"", CAST(""invoiceType"" AS TEXT) AS InvoiceType, ""ghiChu"", ""khmshdon"", ""khhdon"", ""shdon"",
                       ""tdlap"", ""nky"", ""mhdon"", ""dvtte"", ""nbten"", ""nbmst"", ""nbdchi"",
                       ""nmten"", ""nmtnmua"", ""nmmst"", ""nmdchi"", ""tthai"", ""ttxly"", ""tchat"",
                       ""tgtttbso"", ""tgtphi"", ""ttcktmai"", ""thtttoan"", ""tgtthue"", ""tgtcthue"", ""tgia"",
                       ""ladhddt"", ""nbsdthoai"", ""nbwebsite"", ""tgtttbchu"", ""khmshdgoc"", ""khhdgoc"", ""shdgoc"",
                       ""cqt"", ""nbstkhoan"", ""nbtnhang"", ""nmstkhoan"", ""nmcmnd"", ""fileName"", ""folderUrl"",
                       ""trangThaiHoatDongNNT"", ""relativeInvoiceGroupId"",
                       COALESCE(""isTuChoiKeKhai"", FALSE) AS IsTuChoiKeKhai,
                       COALESCE(""isKhongDuDieuKienKhauTru"", FALSE) AS IsKhongDuDieuKienKhauTru,
                       ""isNotForDeclaration"", ""isErrorInvoice"", ""createdAt"", ""updatedAt"", ""companyTaxCode""
                FROM ""Invoice"";")).AsList();

            var lines = (await src.QueryAsync<HdHhdVuEntity>("SELECT * FROM \"HdHhdVu\";")).AsList();
            var lineLookup = System.Linq.Enumerable.ToLookup(lines, l => l.InvoiceId);
            foreach (var inv in invoices)
            {
                inv.Lines = System.Linq.Enumerable.ToList(lineLookup[inv.Id]);
            }

            var suppliers = (await src.QueryAsync<NhaCungCapEntity>("SELECT * FROM \"NhaCungCap\";")).AsList();
            var histories = (await src.QueryAsync<SyncHistoryEntity>(@"
                SELECT ""id"", ""dateFrom"", ""dateTo"", ""companyTaxCode"", ""description"", ""totalDocument"", ""syncedDocument"",
                       CAST(""status"" AS TEXT) AS Status, CAST(""documentTye"" AS TEXT) AS DocumentTye, CAST(""type"" AS TEXT) AS Type, ""createdAt""
                FROM ""SyncHistory"";")).AsList();

            var targetRepo = new PostgresFdiRepository(targetOwn);
            var companyMsts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var inv in invoices)
            {
                if (!string.IsNullOrWhiteSpace(inv.CompanyTaxCode)) companyMsts.Add(inv.CompanyTaxCode);
            }
            foreach (var mst in companyMsts)
            {
                await targetRepo.UpsertCompanyAsync(new CompanyAccountEntity { TaxCode = mst, CompanyName = $"MST {mst}", GdtUsername = mst });
                var compInvs = invoices.FindAll(i => string.Equals(i.CompanyTaxCode, mst, StringComparison.OrdinalIgnoreCase));
                await targetRepo.UpsertInvoicesAsync(mst, compInvs);
            }

            foreach (var s in suppliers)
            {
                await dst.ExecuteAsync(@"
                    INSERT INTO ""NhaCungCap"" (""id"", ""mst"", ""newMst"", ""name"", ""internationalName"", ""shortName"", ""address"", ""status"", ""statusChecked"", ""createdAt"", ""updatedAt"")
                    VALUES (@Id, @Mst, @NewMst, @Name, @InternationalName, @ShortName, @Address, @Status, @StatusChecked, @CreatedAt, @UpdatedAt)
                    ON CONFLICT (""mst"") DO UPDATE SET ""status"" = EXCLUDED.""status"", ""statusChecked"" = EXCLUDED.""statusChecked"", ""name"" = COALESCE(EXCLUDED.""name"", ""NhaCungCap"".""name"");", s);
            }

            foreach (var h in histories)
            {
                await dst.ExecuteAsync(@"
                    INSERT INTO ""SyncHistory"" (""id"", ""dateFrom"", ""dateTo"", ""companyTaxCode"", ""description"", ""totalDocument"", ""syncedDocument"", ""status"", ""documentTye"", ""type"", ""createdAt"")
                    VALUES (@Id, @DateFrom, @DateTo, @CompanyTaxCode, @Description, @TotalDocument, @SyncedDocument,
                            CAST(@Status AS ""SyncHistoryStatus""), CAST(@DocumentTye AS ""SyncHistoryDocumentType""), CAST(@Type AS ""SyncHistoryType""), @CreatedAt)
                    ON CONFLICT (""id"") DO NOTHING;", h);
            }

            return (invoices.Count, lines.Count, suppliers.Count);
        }
    }
}
