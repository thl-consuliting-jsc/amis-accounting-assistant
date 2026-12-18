using AmisAssistant.Server.BuildingBlocks.Architecture;

namespace AmisAssistant.Server.Modules.FdiEInvoice.Manifest;

/// <summary>
/// Phân hệ mẫu số 01: etax (Hóa đơn điện tử &amp; Kê khai Thuế).
/// Mọi phân hệ kế toán phát triển tiếp theo đều theo đúng khuôn mẫu IModuleDescriptor + IClientMigrationProvider.
/// </summary>
public sealed class ETaxModuleDescriptor : IModuleDescriptor, IClientMigrationProvider
{
    public const string Id = "etax";

    public string ModuleId => Id;
    public string DisplayName => "Hóa đơn điện tử & Thuế (eTax)";
    public string Version => "2.2.0";
    public int RequiredClientSchemaVersion => 3;

    public IReadOnlyList<string> Capabilities { get; } = new[]
    {
        "PURCHASE_REGULAR",
        "PURCHASE_SCO",
        "SOLD_REGULAR",
        "SOLD_SCO",
        "TAX_TO_KHAI_DVC",
        "TAX_TO_KHAI_TDT",
        "TAX_THONG_BAO_ATTACHMENTS",
        "TAX_GIAY_NOP_TIEN",
        "SUPPLIER_RISK_AUDIT",
        "SYNC_HISTORIES_AND_COVERAGE",
        "CLIENT_PGLITE_FULL_FIDELITY"
    };

    public IReadOnlyList<ClientSqlMigration> GetMigrations() => new[]
    {
        new ClientSqlMigration(
            Version: 1,
            ModuleId: Id,
            Name: "001_etax_pglite_init",
            Description: "Khởi tạo schema etax cơ bản cho hóa đơn và dòng hàng.",
            PostgresSql: @"
CREATE SCHEMA IF NOT EXISTS etax;

DO $$ BEGIN
    CREATE TYPE etax.invoice_direction AS ENUM ('PURCHASE', 'SOLD');
EXCEPTION WHEN duplicate_object THEN NULL; END $$;

CREATE TABLE IF NOT EXISTS etax.invoices (
    id TEXT PRIMARY KEY,
    company_tax_code TEXT NOT NULL,
    direction etax.invoice_direction NOT NULL,
    khmshdon TEXT NOT NULL DEFAULT '',
    khhdon TEXT NOT NULL DEFAULT '',
    shdon INTEGER NOT NULL DEFAULT 0,
    tdlap TIMESTAMPTZ NOT NULL,
    counterparty_tax_code TEXT NOT NULL DEFAULT '',
    counterparty_name TEXT NOT NULL DEFAULT '',
    amount_before_tax NUMERIC(18, 2) NOT NULL DEFAULT 0,
    tax_amount NUMERIC(18, 2) NOT NULL DEFAULT 0,
    total_amount NUMERIC(18, 2) NOT NULL DEFAULT 0,
    currency_code TEXT NOT NULL DEFAULT 'VND',
    exchange_rate NUMERIC(18, 4) NOT NULL DEFAULT 1,
    invoice_status TEXT NOT NULL DEFAULT '',
    tthai INTEGER NOT NULL DEFAULT 1,
    is_not_for_declaration BOOLEAN NOT NULL DEFAULT FALSE,
    declared_period TEXT,
    drive_xml_file_id TEXT,
    drive_pdf_file_id TEXT,
    local_relative_path TEXT,
    metadata_json JSONB NOT NULL DEFAULT '{}'::jsonb,
    synced_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_etax_invoices_company_date
    ON etax.invoices (company_tax_code, tdlap DESC, shdon DESC);

CREATE TABLE IF NOT EXISTS etax.invoice_items (
    line_id TEXT PRIMARY KEY,
    invoice_id TEXT NOT NULL REFERENCES etax.invoices(id) ON DELETE CASCADE,
    company_tax_code TEXT NOT NULL,
    line_number INTEGER NOT NULL DEFAULT 1,
    item_code TEXT NOT NULL DEFAULT '',
    item_name TEXT NOT NULL DEFAULT '',
    unit_name TEXT NOT NULL DEFAULT '',
    quantity NUMERIC(18, 4) NOT NULL DEFAULT 0,
    unit_price NUMERIC(18, 4) NOT NULL DEFAULT 0,
    line_amount NUMERIC(18, 2) NOT NULL DEFAULT 0,
    vat_rate_text TEXT NOT NULL DEFAULT '',
    vat_amount NUMERIC(18, 2) NOT NULL DEFAULT 0
);

CREATE INDEX IF NOT EXISTS idx_etax_items_company_invoice
    ON etax.invoice_items (company_tax_code, invoice_id);
"),
        new ClientSqlMigration(
            Version: 2,
            ModuleId: Id,
            Name: "002_etax_pglite_full_suite",
            Description: "Bổ sung bảng tờ khai, giấy nộp tiền, nhà cung cấp và dấu mốc đồng bộ.",
            PostgresSql: @"
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS invoice_date DATE;
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS ttxly INTEGER NOT NULL DEFAULT 5;
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS tchat INTEGER NOT NULL DEFAULT 1;
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS buyer_cccd TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS is_tu_choi_ke_khai BOOLEAN NOT NULL DEFAULT FALSE;
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS is_khong_du_dk_khau_tru BOOLEAN NOT NULL DEFAULT FALSE;

CREATE INDEX IF NOT EXISTS idx_etax_invoices_company_invdate
    ON etax.invoices (company_tax_code, direction, invoice_date DESC, shdon DESC);

CREATE TABLE IF NOT EXISTS etax.sync_watermarks (
    stream_key TEXT PRIMARY KEY,
    company_tax_code TEXT NOT NULL,
    revision TEXT NOT NULL DEFAULT '',
    last_sequence BIGINT NOT NULL DEFAULT 0,
    row_count INTEGER NOT NULL DEFAULT 0,
    synced_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS etax.tax_declarations (
    id TEXT PRIMARY KEY,
    company_tax_code TEXT NOT NULL,
    source TEXT NOT NULL DEFAULT 'DICH_VU_CONG',
    ma_giao_dich TEXT NOT NULL DEFAULT '',
    to_khai TEXT NOT NULL DEFAULT '',
    ky_tinh_thue TEXT NOT NULL DEFAULT '',
    loai_to_khai TEXT NOT NULL DEFAULT '',
    lan_nop TEXT NOT NULL DEFAULT '',
    filing_date DATE,
    ngay_nop TIMESTAMPTZ,
    noi_nop TEXT NOT NULL DEFAULT '',
    trang_thai TEXT NOT NULL DEFAULT '',
    metadata_json JSONB NOT NULL DEFAULT '{}'::jsonb,
    synced_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_etax_declarations_company_date
    ON etax.tax_declarations (company_tax_code, source, filing_date DESC);

CREATE TABLE IF NOT EXISTS etax.payment_vouchers (
    id TEXT PRIMARY KEY,
    company_tax_code TEXT NOT NULL,
    ma_giao_dich TEXT NOT NULL DEFAULT '',
    so_gnt TEXT NOT NULL DEFAULT '',
    so_chung_tu TEXT NOT NULL DEFAULT '',
    so_tien TEXT NOT NULL DEFAULT '0',
    loai_tien TEXT NOT NULL DEFAULT 'VND',
    trang_thai TEXT NOT NULL DEFAULT '',
    voucher_date DATE,
    ngay_lap_gnt TIMESTAMPTZ,
    ngay_nop_thue TEXT NOT NULL DEFAULT '',
    ngan_hang TEXT NOT NULL DEFAULT '',
    metadata_json JSONB NOT NULL DEFAULT '{}'::jsonb,
    synced_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_etax_vouchers_company_date
    ON etax.payment_vouchers (company_tax_code, voucher_date DESC);

CREATE TABLE IF NOT EXISTS etax.suppliers (
    company_tax_code TEXT NOT NULL,
    mst TEXT NOT NULL,
    new_mst TEXT NOT NULL DEFAULT '',
    name TEXT NOT NULL DEFAULT '',
    address TEXT NOT NULL DEFAULT '',
    status TEXT NOT NULL DEFAULT '',
    invoice_count INTEGER NOT NULL DEFAULT 0,
    total_amount NUMERIC(18, 2) NOT NULL DEFAULT 0,
    updated_at TIMESTAMPTZ,
    metadata_json JSONB NOT NULL DEFAULT '{}'::jsonb,
    synced_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (company_tax_code, mst)
);

CREATE INDEX IF NOT EXISTS idx_etax_suppliers_company_cnt
    ON etax.suppliers (company_tax_code, invoice_count DESC);
"),
        new ClientSqlMigration(
            Version: 3,
            ModuleId: Id,
            Name: "003_etax_complete_schema_and_fidelity",
            Description: "Mở rộng đủ 100% cột nghiệp vụ Hóa đơn (60+ trường), Dòng hàng (23 trường), Nhóm liên kết HĐ, Thông báo thuế, Tệp đính kèm, Giấy nộp tiền chi tiết, Nhà cung cấp & Lịch sử đồng bộ.",
            PostgresSql: @"
-- 1. Nhóm liên kết hóa đơn gốc - thay thế - điều chỉnh
CREATE TABLE IF NOT EXISTS etax.invoice_relation_groups (
    id TEXT PRIMARY KEY,
    company_tax_code TEXT NOT NULL,
    root_invoice_id TEXT,
    group_type TEXT NOT NULL DEFAULT 'REPLACEMENT_OR_ADJUSTMENT',
    invoice_count INTEGER NOT NULL DEFAULT 0,
    source_type TEXT NOT NULL DEFAULT 'GDT_API',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_etax_rel_groups_company
    ON etax.invoice_relation_groups (company_tax_code, root_invoice_id);

-- 2. Bổ sung đầy đủ 100% cột Hóa đơn điện tử (FdiInvoiceEntity)
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS nky TEXT;
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS mhdon TEXT;
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS cqt TEXT;
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS cqtcks TEXT;
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS ladhddt INTEGER;

ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS seller_tax_code TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS seller_name TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS seller_address TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS seller_bank_account TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS seller_bank_name TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS seller_phone TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS seller_website TEXT NOT NULL DEFAULT '';

ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS buyer_tax_code TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS buyer_name TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS buyer_contact_name TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS buyer_address TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS buyer_bank_account TEXT NOT NULL DEFAULT '';

ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS discount_amount NUMERIC(18, 2) NOT NULL DEFAULT 0;
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS fee_amount NUMERIC(18, 2) NOT NULL DEFAULT 0;
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS total_amount_words TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS payment_method TEXT NOT NULL DEFAULT '';

ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS orig_template_code TEXT;
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS orig_symbol TEXT;
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS orig_invoice_no INTEGER;
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS relative_group_id TEXT;
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS relative_invoices_json JSONB NOT NULL DEFAULT '[]'::jsonb;

ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS tra_cuu_url TEXT;
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS tra_cuu_key TEXT;
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS ngcnhat TEXT;
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS file_name TEXT;
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS folder_url TEXT;
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS supplier_tax_status TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS is_error_invoice BOOLEAN NOT NULL DEFAULT FALSE;
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS notes TEXT;
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS source_type TEXT NOT NULL DEFAULT 'GDT_API';
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS created_at TIMESTAMPTZ;
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS updated_at TIMESTAMPTZ;

CREATE INDEX IF NOT EXISTS idx_etax_invoices_seller_buyer
    ON etax.invoices (company_tax_code, seller_tax_code, buyer_tax_code);

CREATE INDEX IF NOT EXISTS idx_etax_invoices_rel_group
    ON etax.invoices (company_tax_code, relative_group_id)
    WHERE relative_group_id IS NOT NULL;

-- Tự động bù cột mới từ metadata_json cho các máy khách đã có sẵn dữ liệu v2
UPDATE etax.invoices
SET
    seller_tax_code = COALESCE(NULLIF(seller_tax_code, ''), COALESCE(metadata_json->>'nbmst', '')),
    seller_name = COALESCE(NULLIF(seller_name, ''), COALESCE(metadata_json->>'nbten', '')),
    buyer_tax_code = COALESCE(NULLIF(buyer_tax_code, ''), COALESCE(metadata_json->>'nmmst', '')),
    buyer_name = COALESCE(NULLIF(buyer_name, ''), COALESCE(metadata_json->>'nmten', '')),
    supplier_tax_status = COALESCE(NULLIF(supplier_tax_status, ''), COALESCE(metadata_json->>'trangThaiHoatDongNNT', ''))
WHERE seller_tax_code = '' AND buyer_tax_code = '';

-- 3. Bổ sung đầy đủ cột Dòng hàng hóa dịch vụ (HdHhdVuEntity)
ALTER TABLE etax.invoice_items ADD COLUMN IF NOT EXISTS tchat INTEGER NOT NULL DEFAULT 1;
ALTER TABLE etax.invoice_items ADD COLUMN IF NOT EXISTS discount_rate NUMERIC(18, 4) NOT NULL DEFAULT 0;
ALTER TABLE etax.invoice_items ADD COLUMN IF NOT EXISTS discount_amount NUMERIC(18, 2) NOT NULL DEFAULT 0;
ALTER TABLE etax.invoice_items ADD COLUMN IF NOT EXISTS vat_rate_num NUMERIC(18, 4);
ALTER TABLE etax.invoice_items ADD COLUMN IF NOT EXISTS currency_code TEXT NOT NULL DEFAULT 'VND';
ALTER TABLE etax.invoice_items ADD COLUMN IF NOT EXISTS exchange_rate NUMERIC(18, 4) NOT NULL DEFAULT 1;
ALTER TABLE etax.invoice_items ADD COLUMN IF NOT EXISTS sort_order INTEGER;
ALTER TABLE etax.invoice_items ADD COLUMN IF NOT EXISTS extra_fields_json JSONB NOT NULL DEFAULT '[]'::jsonb;
ALTER TABLE etax.invoice_items ADD COLUMN IF NOT EXISTS special_fields_json JSONB NOT NULL DEFAULT '[]'::jsonb;
ALTER TABLE etax.invoice_items ADD COLUMN IF NOT EXISTS source_type TEXT NOT NULL DEFAULT 'GDT_API';
ALTER TABLE etax.invoice_items ADD COLUMN IF NOT EXISTS created_at TIMESTAMPTZ NOT NULL DEFAULT NOW();
ALTER TABLE etax.invoice_items ADD COLUMN IF NOT EXISTS updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW();

-- 4. Bổ sung đầy đủ cột Tờ khai & 2 bảng con Thông báo CQT + Phụ lục đính kèm
ALTER TABLE etax.tax_declarations ADD COLUMN IF NOT EXISTS to_khai_id TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.tax_declarations ADD COLUMN IF NOT EXISTS user_name TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.tax_declarations ADD COLUMN IF NOT EXISTS ten_tthc TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.tax_declarations ADD COLUMN IF NOT EXISTS lan_bo_sung TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.tax_declarations ADD COLUMN IF NOT EXISTS file_url TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.tax_declarations ADD COLUMN IF NOT EXISTS has_file BOOLEAN NOT NULL DEFAULT FALSE;
ALTER TABLE etax.tax_declarations ADD COLUMN IF NOT EXISTS notification_count INTEGER NOT NULL DEFAULT 0;
ALTER TABLE etax.tax_declarations ADD COLUMN IF NOT EXISTS attachment_count INTEGER NOT NULL DEFAULT 0;
ALTER TABLE etax.tax_declarations ADD COLUMN IF NOT EXISTS drive_file_id TEXT;
ALTER TABLE etax.tax_declarations ADD COLUMN IF NOT EXISTS source_type TEXT NOT NULL DEFAULT 'ETAX_PORTAL';
ALTER TABLE etax.tax_declarations ADD COLUMN IF NOT EXISTS created_at TIMESTAMPTZ NOT NULL DEFAULT NOW();
ALTER TABLE etax.tax_declarations ADD COLUMN IF NOT EXISTS updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW();

CREATE TABLE IF NOT EXISTS etax.tax_notifications (
    id TEXT PRIMARY KEY,
    declaration_id TEXT NOT NULL REFERENCES etax.tax_declarations(id) ON DELETE CASCADE,
    company_tax_code TEXT NOT NULL,
    stt TEXT NOT NULL DEFAULT '',
    so_thong_bao TEXT NOT NULL DEFAULT '',
    tieu_de TEXT NOT NULL DEFAULT '',
    ngay_gui TEXT NOT NULL DEFAULT '',
    nguoi_gui TEXT NOT NULL DEFAULT '',
    file_url TEXT NOT NULL DEFAULT '',
    has_file BOOLEAN NOT NULL DEFAULT FALSE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_etax_tax_notifications_decl
    ON etax.tax_notifications (company_tax_code, declaration_id);

CREATE TABLE IF NOT EXISTS etax.tax_attachments (
    id TEXT PRIMARY KEY,
    declaration_id TEXT NOT NULL REFERENCES etax.tax_declarations(id) ON DELETE CASCADE,
    company_tax_code TEXT NOT NULL,
    ma_tep TEXT NOT NULL DEFAULT '',
    ma_hso TEXT NOT NULL DEFAULT '',
    ten_tep TEXT NOT NULL DEFAULT '',
    dinh_dang_tep TEXT NOT NULL DEFAULT '',
    noi_dung_tep TEXT,
    ecm_id TEXT NOT NULL DEFAULT '',
    file_url TEXT NOT NULL DEFAULT '',
    has_file BOOLEAN NOT NULL DEFAULT FALSE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_etax_tax_attachments_decl
    ON etax.tax_attachments (company_tax_code, declaration_id);

-- 5. Bổ sung đầy đủ cột Giấy nộp tiền NSNN (GiayNopTienEntity)
ALTER TABLE etax.payment_vouchers ADD COLUMN IF NOT EXISTS user_name TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.payment_vouchers ADD COLUMN IF NOT EXISTS ma_giao_dich_ds TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.payment_vouchers ADD COLUMN IF NOT EXISTS lan_nop TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.payment_vouchers ADD COLUMN IF NOT EXISTS so_tien_num NUMERIC(18, 2) NOT NULL DEFAULT 0;
ALTER TABLE etax.payment_vouchers ADD COLUMN IF NOT EXISTS ngay_gui_gnt TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.payment_vouchers ADD COLUMN IF NOT EXISTS ngay_nop_ds_chi_tiet TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.payment_vouchers ADD COLUMN IF NOT EXISTS hinh_thuc_nop TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.payment_vouchers ADD COLUMN IF NOT EXISTS tai_khoan_ngan_hang TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.payment_vouchers ADD COLUMN IF NOT EXISTS ctu_id TEXT;
ALTER TABLE etax.payment_vouchers ADD COLUMN IF NOT EXISTS file_url TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.payment_vouchers ADD COLUMN IF NOT EXISTS has_file BOOLEAN NOT NULL DEFAULT FALSE;
ALTER TABLE etax.payment_vouchers ADD COLUMN IF NOT EXISTS drive_file_id TEXT;
ALTER TABLE etax.payment_vouchers ADD COLUMN IF NOT EXISTS source_type TEXT NOT NULL DEFAULT 'ETAX_PORTAL';
ALTER TABLE etax.payment_vouchers ADD COLUMN IF NOT EXISTS created_at TIMESTAMPTZ NOT NULL DEFAULT NOW();
ALTER TABLE etax.payment_vouchers ADD COLUMN IF NOT EXISTS updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW();

-- 6. Bổ sung đầy đủ cột Nhà cung cấp (NhaCungCapEntity)
ALTER TABLE etax.suppliers ADD COLUMN IF NOT EXISTS id TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.suppliers ADD COLUMN IF NOT EXISTS international_name TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.suppliers ADD COLUMN IF NOT EXISTS short_name TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.suppliers ADD COLUMN IF NOT EXISTS status_checked BOOLEAN NOT NULL DEFAULT FALSE;
ALTER TABLE etax.suppliers ADD COLUMN IF NOT EXISTS source_type TEXT NOT NULL DEFAULT 'GDT_LOOKUP';
ALTER TABLE etax.suppliers ADD COLUMN IF NOT EXISTS created_at TIMESTAMPTZ;

-- 7. Bảng Lịch sử đồng bộ, Lịch tự động & Sổ cái độ phủ dữ liệu
CREATE TABLE IF NOT EXISTS etax.sync_histories (
    id TEXT PRIMARY KEY,
    company_tax_code TEXT NOT NULL,
    date_from TIMESTAMPTZ,
    date_to TIMESTAMPTZ,
    description TEXT NOT NULL DEFAULT '',
    total_document INTEGER NOT NULL DEFAULT 0,
    synced_document INTEGER NOT NULL DEFAULT 0,
    status TEXT NOT NULL DEFAULT 'COMPLETED',
    document_type TEXT NOT NULL DEFAULT 'PURCHASE_INVOICE',
    sync_type TEXT NOT NULL DEFAULT 'HDDT',
    created_at TIMESTAMPTZ,
    metadata_json JSONB NOT NULL DEFAULT '{}'::jsonb,
    synced_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_etax_sync_histories_company
    ON etax.sync_histories (company_tax_code, created_at DESC);

CREATE TABLE IF NOT EXISTS etax.sync_schedules (
    id TEXT PRIMARY KEY,
    company_tax_code TEXT NOT NULL,
    schedule_name TEXT NOT NULL DEFAULT '',
    target_group TEXT NOT NULL DEFAULT 'ALL',
    enabled BOOLEAN NOT NULL DEFAULT TRUE,
    frequency TEXT NOT NULL DEFAULT 'DAILY',
    connection_state TEXT NOT NULL DEFAULT 'READY',
    last_run_status TEXT NOT NULL DEFAULT 'IDLE',
    last_run_at TIMESTAMPTZ,
    next_scheduled_at TIMESTAMPTZ,
    config_json JSONB NOT NULL DEFAULT '{}'::jsonb,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_etax_sync_schedules_company
    ON etax.sync_schedules (company_tax_code);

CREATE TABLE IF NOT EXISTS etax.sync_coverage_ledger (
    id TEXT PRIMARY KEY,
    company_tax_code TEXT NOT NULL,
    stream TEXT NOT NULL,
    date_from DATE NOT NULL,
    date_to DATE NOT NULL,
    sync_depth TEXT NOT NULL DEFAULT 'FULL',
    status TEXT NOT NULL DEFAULT 'COMPLETED',
    fetched_count INTEGER NOT NULL DEFAULT 0,
    error_message TEXT,
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_etax_coverage_lookup
    ON etax.sync_coverage_ledger (company_tax_code, stream, date_from, date_to);
")
    };
}
