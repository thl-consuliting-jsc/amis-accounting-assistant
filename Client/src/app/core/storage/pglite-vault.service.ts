import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import type { PGlite } from '@electric-sql/pglite';
import { firstValueFrom } from 'rxjs';
import type {
  ETaxApiService,
  FdiSuiteFilter,
  FdiSuiteHistory,
  FdiSuiteInvoice,
  FdiSuiteSupplier
} from '../../features/etax/etax-api.service';
import { apiBaseUrl } from '../api-base-url';
import { ArchitectureSyncService, ClientSqlMigration } from '../architecture/architecture-sync.service';
import { Access } from '../auth/workspace';
import { DocumentsFolderService } from './documents-folder.service';

export interface DrivePgliteSnapshotMeta {
  available: boolean;
  driveLinked: boolean;
  companyTaxCode: string;
  fileId?: string | null;
  fileName?: string | null;
  sizeBytes: number;
  sha256?: string | null;
  rowCount: number;
  schemaVersion: number;
  revision?: string | null;
  modifiedTimeUtc?: string | null;
  uploadedBy?: string | null;
  quotaStatus?: string | null;
}

export interface DriveSnapshotUploadResult {
  uploaded: boolean;
  duplicate: boolean;
  meta: DrivePgliteSnapshotMeta;
}

export type ETaxStreamKey =
  | 'invoices'
  | 'declarations'
  | 'payment_vouchers'
  | 'suppliers'
  | 'sync_histories'
  | 'bank_accounts'
  | 'bank_statements'
  | 'bank_transactions'
  | 'cflow_contracts'
  | 'cflow_milestones';

export interface PgliteCompanyStats {
  taxCode: string;
  invoiceCount: number;
  lineCount?: number;
  declarationCount?: number;
  notificationCount?: number;
  attachmentCount?: number;
  paymentVoucherCount?: number;
  supplierCount?: number;
  historyCount?: number;
  schemaCount?: number;
  tableCount?: number;
  activeSchemas?: string[];
  schemaVersion: number;
  storageUri: string;
  lastSyncedAtUtc: string | null;
}

export interface PgliteTaxDeclarationRow {
  id: string;
  toKhaiId?: string;
  userName?: string;
  maGiaoDich: string;
  tenTTHC?: string;
  toKhai: string;
  kyTinhThue: string;
  loaiToKhai: string;
  lanNop: string;
  lanBoSung?: string;
  ngayNop: string;
  noiNop?: string;
  trangThai: string;
  fileUrl?: string;
  hasFile?: boolean;
  source: string;
  notifications?: Array<{
    id: string;
    toKhaiMainId?: string;
    stt: string;
    soThongBao: string;
    tieuDe: string;
    ngayGui: string;
    nguoiGui: string;
    fileUrl?: string;
    hasFile?: boolean;
  }>;
  attachments?: Array<{
    id: string;
    toKhaiMainId?: string;
    maTep: string;
    maHso?: string;
    tenTep: string;
    dinhDangTep: string;
    noiDungTep?: string | null;
    ecmId?: string;
    fileUrl?: string;
    hasFile?: boolean;
  }>;
  thongBao?: PgliteTaxDeclarationRow['notifications'];
  toKhaiAttachments?: PgliteTaxDeclarationRow['attachments'];
}

export interface PglitePaymentVoucherRow {
  id: string;
  userName?: string;
  maGiaoDich: string;
  maGiaoDichDs?: string;
  lanNop?: string;
  soGnt: string;
  soTien: string;
  loaiTien: string;
  trangThai: string;
  soChungTu?: string;
  ngayLapGNT: string;
  ngayGuiGNT?: string;
  ngayNopThue: string;
  ngayNopDsChiTiet?: string;
  hinhThucNop?: string;
  nganHang: string;
  taiKhoanNganHang?: string;
  ctuId?: string | null;
  fileUrl?: string;
  hasFile?: boolean;
}

export interface PgliteFlatLineRow {
  id: string;
  invoiceId: string;
  invoiceType?: string;
  khmshdon: number;
  khhdon: string;
  shdon: number;
  tdlap?: string;
  partnerTaxCode: string;
  partnerName: string;
  stt: number;
  tchat?: number;
  mhhdvu: string;
  ten: string;
  dvtinh: string;
  sluong: number;
  dgia: number;
  tlckhau?: number;
  stckhau?: number;
  thtien: number;
  ltsuat: string;
  tsuat?: number;
  tthue: number;
}

interface ETaxSnapshotEnvelope {
  envelopeVersion: number;
  minSchemaVersion: number;
  moduleId: string;
  companyTaxCode: string;
  streamKey?: ETaxStreamKey;
  operation?: 'UPSERT' | 'REPLACE_STREAM';
  revision?: string;
  latestSequence?: number;
  createdAtUtc: string;
  rowCount?: number;
  rows?: unknown[];
  streams?: Partial<
    Record<
      ETaxStreamKey,
      {
        revision?: string;
        operation?: 'UPSERT' | 'REPLACE_STREAM';
        rows: unknown[];
      }
    >
  >;
}

interface LocalWatermarkRow {
  stream_key: string;
  revision: string;
  last_sequence: number;
  row_count: number;
}

/**
 * Kịch bản nền tảng đóng gói sẵn (v1..v4) cho phép máy khách khởi tạo đủ 7 phân hệ ADR-001
 * (core, etax, bank, amis, audit, cflow, portal) kể cả khi ngoại tuyến.
 * Mọi phiên bản mới hơn (v5, v6...) phát sinh từ DB Master (HUNG_DB4) trên Server sẽ được
 * tự động kéo về qua ArchitectureSyncService và chạy nâng cấp trực tiếp (live DDL) lên PGlite ổ C:.
 */
const BUNDLED_CLIENT_MIGRATIONS: ClientSqlMigration[] = [
  {
    version: 1,
    moduleId: 'etax',
    name: '001_etax_pglite_init',
    postgresSql: `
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
`
  },
  {
    version: 2,
    moduleId: 'etax',
    name: '002_etax_pglite_full_suite',
    postgresSql: `
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS invoice_date DATE;
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS ttxly INTEGER NOT NULL DEFAULT 5;
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS tchat INTEGER NOT NULL DEFAULT 1;
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS buyer_cccd TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS is_tu_choi_ke_khai BOOLEAN NOT NULL DEFAULT FALSE;
ALTER TABLE etax.invoices ADD COLUMN IF NOT EXISTS is_khong_du_dk_khau_tru BOOLEAN NOT NULL DEFAULT FALSE;

UPDATE etax.invoices SET invoice_date = (tdlap AT TIME ZONE 'UTC')::date WHERE invoice_date IS NULL;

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
`
  },
  {
    version: 3,
    moduleId: 'etax',
    name: '003_etax_complete_schema_and_fidelity',
    postgresSql: `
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

ALTER TABLE etax.suppliers ADD COLUMN IF NOT EXISTS id TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.suppliers ADD COLUMN IF NOT EXISTS international_name TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.suppliers ADD COLUMN IF NOT EXISTS short_name TEXT NOT NULL DEFAULT '';
ALTER TABLE etax.suppliers ADD COLUMN IF NOT EXISTS status_checked BOOLEAN NOT NULL DEFAULT FALSE;
ALTER TABLE etax.suppliers ADD COLUMN IF NOT EXISTS source_type TEXT NOT NULL DEFAULT 'GDT_LOOKUP';
ALTER TABLE etax.suppliers ADD COLUMN IF NOT EXISTS created_at TIMESTAMPTZ;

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
`
  },
  {
    version: 4,
    moduleId: 'core',
    name: '004_multi_module_extensible_foundation',
    postgresSql: `
CREATE SCHEMA IF NOT EXISTS core;

CREATE TABLE IF NOT EXISTS core.company_profiles (
    company_tax_code TEXT PRIMARY KEY,
    company_name TEXT NOT NULL DEFAULT '',
    short_name TEXT NOT NULL DEFAULT '',
    company_type TEXT NOT NULL DEFAULT 'DN',
    accounting_regime TEXT NOT NULL DEFAULT 'TT200',
    base_currency TEXT NOT NULL DEFAULT 'VND',
    fiscal_year_start_month INTEGER NOT NULL DEFAULT 1,
    address TEXT NOT NULL DEFAULT '',
    tax_authority_name TEXT NOT NULL DEFAULT '',
    drive_vault_id TEXT,
    extra_json JSONB NOT NULL DEFAULT '{}'::jsonb,
    source_type TEXT NOT NULL DEFAULT 'SYSTEM',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS core.module_states (
    module_id TEXT NOT NULL,
    company_tax_code TEXT NOT NULL,
    schema_version INTEGER NOT NULL DEFAULT 4,
    is_enabled BOOLEAN NOT NULL DEFAULT TRUE,
    row_count INTEGER NOT NULL DEFAULT 0,
    last_synced_at_utc TIMESTAMPTZ,
    config_json JSONB NOT NULL DEFAULT '{}'::jsonb,
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (module_id, company_tax_code)
);

CREATE TABLE IF NOT EXISTS core.sync_watermarks (
    module_id TEXT NOT NULL,
    stream_key TEXT NOT NULL,
    company_tax_code TEXT NOT NULL,
    revision TEXT NOT NULL DEFAULT '',
    last_sequence BIGINT NOT NULL DEFAULT 0,
    row_count INTEGER NOT NULL DEFAULT 0,
    synced_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (module_id, stream_key, company_tax_code)
);

CREATE TABLE IF NOT EXISTS core.task_workspaces (
    id TEXT PRIMARY KEY,
    company_tax_code TEXT NOT NULL,
    module_id TEXT NOT NULL,
    task_code TEXT NOT NULL,
    title TEXT NOT NULL DEFAULT '',
    period_key TEXT NOT NULL DEFAULT '',
    status TEXT NOT NULL DEFAULT 'DRAFT',
    payload_json JSONB NOT NULL DEFAULT '{}'::jsonb,
    result_json JSONB NOT NULL DEFAULT '{}'::jsonb,
    created_by TEXT NOT NULL DEFAULT '',
    source_type TEXT NOT NULL DEFAULT 'USER',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_core_tasks_company_module
    ON core.task_workspaces (company_tax_code, module_id, task_code, updated_at DESC);

CREATE SCHEMA IF NOT EXISTS bank;

CREATE TABLE IF NOT EXISTS bank.bank_accounts (
    id TEXT PRIMARY KEY,
    company_tax_code TEXT NOT NULL,
    bank_code TEXT NOT NULL DEFAULT '',
    bank_name TEXT NOT NULL DEFAULT '',
    account_number TEXT NOT NULL,
    account_holder TEXT NOT NULL DEFAULT '',
    currency_code TEXT NOT NULL DEFAULT 'VND',
    gl_account_code TEXT NOT NULL DEFAULT '1121',
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    extra_json JSONB NOT NULL DEFAULT '{}'::jsonb,
    source_type TEXT NOT NULL DEFAULT 'IMPORT',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS bank.bank_statements (
    id TEXT PRIMARY KEY,
    company_tax_code TEXT NOT NULL,
    bank_account_id TEXT,
    bank_code TEXT NOT NULL DEFAULT '',
    account_number TEXT NOT NULL DEFAULT '',
    period_from DATE,
    period_to DATE,
    opening_balance NUMERIC(18, 2) NOT NULL DEFAULT 0,
    closing_balance NUMERIC(18, 2) NOT NULL DEFAULT 0,
    total_debit NUMERIC(18, 2) NOT NULL DEFAULT 0,
    total_credit NUMERIC(18, 2) NOT NULL DEFAULT 0,
    tx_count INTEGER NOT NULL DEFAULT 0,
    file_name TEXT NOT NULL DEFAULT '',
    drive_file_id TEXT,
    extra_json JSONB NOT NULL DEFAULT '{}'::jsonb,
    source_type TEXT NOT NULL DEFAULT 'EXCEL_IMPORT',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS bank.bank_transactions (
    id TEXT PRIMARY KEY,
    statement_id TEXT NOT NULL REFERENCES bank.bank_statements(id) ON DELETE CASCADE,
    company_tax_code TEXT NOT NULL,
    account_number TEXT NOT NULL DEFAULT '',
    tx_date TIMESTAMPTZ NOT NULL,
    value_date DATE,
    ref_no TEXT NOT NULL DEFAULT '',
    debit_amount NUMERIC(18, 2) NOT NULL DEFAULT 0,
    credit_amount NUMERIC(18, 2) NOT NULL DEFAULT 0,
    running_balance NUMERIC(18, 2),
    currency_code TEXT NOT NULL DEFAULT 'VND',
    description TEXT NOT NULL DEFAULT '',
    counterparty_name TEXT NOT NULL DEFAULT '',
    counterparty_account TEXT NOT NULL DEFAULT '',
    counterparty_bank TEXT NOT NULL DEFAULT '',
    counterparty_tax_code TEXT NOT NULL DEFAULT '',
    matched_status TEXT NOT NULL DEFAULT 'UNMATCHED',
    debit_gl_account TEXT NOT NULL DEFAULT '',
    credit_gl_account TEXT NOT NULL DEFAULT '',
    extra_json JSONB NOT NULL DEFAULT '{}'::jsonb,
    source_type TEXT NOT NULL DEFAULT 'EXCEL_IMPORT',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS bank.reconciliations (
    id TEXT PRIMARY KEY,
    company_tax_code TEXT NOT NULL,
    bank_tx_id TEXT NOT NULL REFERENCES bank.bank_transactions(id) ON DELETE CASCADE,
    target_module TEXT NOT NULL DEFAULT 'etax',
    target_entity_id TEXT NOT NULL,
    matched_amount NUMERIC(18, 2) NOT NULL DEFAULT 0,
    confidence_score NUMERIC(5, 2) NOT NULL DEFAULT 100,
    match_method TEXT NOT NULL DEFAULT 'RULE_ENGINE',
    notes TEXT NOT NULL DEFAULT '',
    source_type TEXT NOT NULL DEFAULT 'AUTO',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE SCHEMA IF NOT EXISTS amis;

CREATE TABLE IF NOT EXISTS amis.partner_mappings (
    id TEXT PRIMARY KEY,
    company_tax_code TEXT NOT NULL,
    partner_code TEXT NOT NULL,
    partner_type TEXT NOT NULL DEFAULT 'SUPPLIER',
    partner_name TEXT NOT NULL DEFAULT '',
    tax_code TEXT NOT NULL DEFAULT '',
    address TEXT NOT NULL DEFAULT '',
    bank_account TEXT NOT NULL DEFAULT '',
    gl_receivable_account TEXT NOT NULL DEFAULT '131',
    gl_payable_account TEXT NOT NULL DEFAULT '331',
    extra_json JSONB NOT NULL DEFAULT '{}'::jsonb,
    source_type TEXT NOT NULL DEFAULT 'AMIS_SYNC',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS amis.accounting_rules (
    id TEXT PRIMARY KEY,
    company_tax_code TEXT NOT NULL,
    rule_scope TEXT NOT NULL DEFAULT 'BANK_AND_INVOICE',
    keyword_pattern TEXT NOT NULL DEFAULT '',
    partner_tax_code TEXT NOT NULL DEFAULT '',
    voucher_type TEXT NOT NULL DEFAULT 'UNC',
    debit_account TEXT NOT NULL DEFAULT '',
    credit_account TEXT NOT NULL DEFAULT '',
    tax_account TEXT NOT NULL DEFAULT '',
    priority INTEGER NOT NULL DEFAULT 100,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    extra_json JSONB NOT NULL DEFAULT '{}'::jsonb,
    source_type TEXT NOT NULL DEFAULT 'RULE_CONFIG',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS amis.voucher_batches (
    id TEXT PRIMARY KEY,
    company_tax_code TEXT NOT NULL,
    batch_code TEXT NOT NULL,
    voucher_category TEXT NOT NULL DEFAULT 'GENERAL',
    period_key TEXT NOT NULL DEFAULT '',
    voucher_count INTEGER NOT NULL DEFAULT 0,
    total_amount NUMERIC(18, 2) NOT NULL DEFAULT 0,
    status TEXT NOT NULL DEFAULT 'GENERATED',
    export_file_name TEXT NOT NULL DEFAULT '',
    drive_file_id TEXT,
    extra_json JSONB NOT NULL DEFAULT '{}'::jsonb,
    source_type TEXT NOT NULL DEFAULT 'ENGINE',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS amis.voucher_lines (
    id TEXT PRIMARY KEY,
    batch_id TEXT NOT NULL REFERENCES amis.voucher_batches(id) ON DELETE CASCADE,
    company_tax_code TEXT NOT NULL,
    voucher_no TEXT NOT NULL DEFAULT '',
    accounting_date DATE NOT NULL,
    voucher_date DATE NOT NULL,
    description TEXT NOT NULL DEFAULT '',
    debit_account TEXT NOT NULL DEFAULT '',
    credit_account TEXT NOT NULL DEFAULT '',
    amount NUMERIC(18, 2) NOT NULL DEFAULT 0,
    currency_code TEXT NOT NULL DEFAULT 'VND',
    exchange_rate NUMERIC(18, 4) NOT NULL DEFAULT 1,
    partner_code TEXT NOT NULL DEFAULT '',
    source_module TEXT NOT NULL DEFAULT 'etax',
    source_entity_id TEXT NOT NULL DEFAULT '',
    extra_json JSONB NOT NULL DEFAULT '{}'::jsonb,
    source_type TEXT NOT NULL DEFAULT 'ENGINE',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE SCHEMA IF NOT EXISTS audit;

CREATE TABLE IF NOT EXISTS audit.risk_rules (
    rule_code TEXT PRIMARY KEY,
    module_id TEXT NOT NULL DEFAULT 'audit',
    severity TEXT NOT NULL DEFAULT 'WARN',
    title TEXT NOT NULL,
    description TEXT NOT NULL DEFAULT '',
    config_json JSONB NOT NULL DEFAULT '{}'::jsonb,
    is_enabled BOOLEAN NOT NULL DEFAULT TRUE,
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS audit.risk_findings (
    id TEXT PRIMARY KEY,
    company_tax_code TEXT NOT NULL,
    period_key TEXT NOT NULL DEFAULT '',
    rule_code TEXT NOT NULL,
    severity TEXT NOT NULL DEFAULT 'WARN',
    target_module TEXT NOT NULL DEFAULT 'etax',
    target_entity_id TEXT NOT NULL DEFAULT '',
    title TEXT NOT NULL DEFAULT '',
    detail_text TEXT NOT NULL DEFAULT '',
    resolution_status TEXT NOT NULL DEFAULT 'OPEN',
    resolved_note TEXT,
    extra_json JSONB NOT NULL DEFAULT '{}'::jsonb,
    source_type TEXT NOT NULL DEFAULT 'AUDIT_ENGINE',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE SCHEMA IF NOT EXISTS cflow;

CREATE TABLE IF NOT EXISTS cflow.contracts (
    id TEXT PRIMARY KEY,
    company_tax_code TEXT NOT NULL,
    contract_no TEXT NOT NULL,
    contract_type TEXT NOT NULL DEFAULT 'SERVICE',
    counterparty_tax_code TEXT NOT NULL DEFAULT '',
    counterparty_name TEXT NOT NULL DEFAULT '',
    signed_date DATE,
    effective_from DATE,
    effective_to DATE,
    contract_value NUMERIC(18, 2) NOT NULL DEFAULT 0,
    currency_code TEXT NOT NULL DEFAULT 'VND',
    status TEXT NOT NULL DEFAULT 'ACTIVE',
    drive_file_id TEXT,
    extra_json JSONB NOT NULL DEFAULT '{}'::jsonb,
    source_type TEXT NOT NULL DEFAULT 'USER',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS cflow.cash_forecasts (
    id TEXT PRIMARY KEY,
    company_tax_code TEXT NOT NULL,
    contract_id TEXT,
    expected_date DATE NOT NULL,
    flow_direction TEXT NOT NULL DEFAULT 'OUTFLOW',
    category TEXT NOT NULL DEFAULT 'OPERATING',
    expected_amount NUMERIC(18, 2) NOT NULL DEFAULT 0,
    actual_amount NUMERIC(18, 2) NOT NULL DEFAULT 0,
    currency_code TEXT NOT NULL DEFAULT 'VND',
    status TEXT NOT NULL DEFAULT 'PLANNED',
    notes TEXT NOT NULL DEFAULT '',
    extra_json JSONB NOT NULL DEFAULT '{}'::jsonb,
    source_type TEXT NOT NULL DEFAULT 'FORECAST',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE SCHEMA IF NOT EXISTS portal;

CREATE TABLE IF NOT EXISTS portal.document_requests (
    id TEXT PRIMARY KEY,
    company_tax_code TEXT NOT NULL,
    period_key TEXT NOT NULL DEFAULT '',
    request_type TEXT NOT NULL DEFAULT 'MISSING_INVOICE_OR_STATEMENT',
    title TEXT NOT NULL,
    description TEXT NOT NULL DEFAULT '',
    due_date DATE,
    status TEXT NOT NULL DEFAULT 'OPEN',
    drive_folder_id TEXT,
    extra_json JSONB NOT NULL DEFAULT '{}'::jsonb,
    source_type TEXT NOT NULL DEFAULT 'ACCOUNTANT',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS portal.client_notes (
    id TEXT PRIMARY KEY,
    company_tax_code TEXT NOT NULL,
    target_module TEXT NOT NULL DEFAULT 'etax',
    target_entity_id TEXT NOT NULL DEFAULT '',
    author_email TEXT NOT NULL DEFAULT '',
    content TEXT NOT NULL,
    is_resolved BOOLEAN NOT NULL DEFAULT FALSE,
    extra_json JSONB NOT NULL DEFAULT '{}'::jsonb,
    source_type TEXT NOT NULL DEFAULT 'PORTAL',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);
`
  }
];

const SYNC_FRESHNESS_WINDOW_MS = 12_000;
const DRIVE_META_CHECK_WINDOW_MS = 30_000;

@Injectable({ providedIn: 'root' })
export class PgliteVaultService {
  private readonly http = inject(HttpClient);
  private readonly access = inject(Access);
  private readonly architectureSync = inject(ArchitectureSyncService);
  private readonly documentsFolder = inject(DocumentsFolderService);
  private readonly dbs = new Map<string, Promise<PGlite>>();
  private readonly dbAppliedVersion = new Map<string, number>();
  private readonly migrationLocks = new Map<string, Promise<number>>();
  private readonly inFlightSyncs = new Map<string, Promise<boolean>>();
  private readonly inFlightDrivePushes = new Map<string, Promise<DriveSnapshotUploadResult | null>>();
  private readonly lastStateCheckAtMs = new Map<string, number>();
  private readonly lastDriveCheckAtMs = new Map<string, number>();
  private readonly observedSequences = new Map<string, number>();
  private readonly offlineCompanies = signal<ReadonlySet<string>>(new Set());

  isOffline(taxCode: string): boolean {
    return this.offlineCompanies().has(this.normalizeTaxCode(taxCode));
  }

  private markOffline(taxCode: string, offline: boolean): void {
    if (this.offlineCompanies().has(taxCode) === offline) return;
    const companies = new Set(this.offlineCompanies());
    if (offline) companies.add(taxCode);
    else companies.delete(taxCode);
    this.offlineCompanies.set(companies);
  }
  private persistenceRequested = false;

  readonly stats = signal<PgliteCompanyStats | null>(null);
  readonly busy = signal(false);
  readonly lastError = signal<string | null>(null);
  readonly driveSyncMeta = signal<DrivePgliteSnapshotMeta | null>(null);
  readonly driveSyncNotice = signal<string | null>(null);

  constructor() {
    // Ngay khi Server Master DB (HUNG_DB4) phát hành cấu trúc bảng/cột mới qua SignalR hoặc X-Schema-Version,
    // tự động nâng cấp trực tiếp (live DDL) lên toàn bộ các kho PGlite đang mở ở ổ C: mà không mất dữ liệu!
    this.architectureSync.registerUpgradeListener((_migrations, serverVersion) => {
      void this.upgradeAllOpenDatabases(serverVersion);
    });
  }

  private normalizeTaxCode(taxCode: string): string {
    return (taxCode || '').trim().toUpperCase();
  }

  private storageUri(taxCode: string): string {
    return `idb://thl-etax-${this.normalizeTaxCode(taxCode)}`;
  }

  invalidateSyncCheck(taxCode?: string): void {
    if (!taxCode) {
      this.lastStateCheckAtMs.clear();
      this.lastDriveCheckAtMs.clear();
      return;
    }
    const norm = this.normalizeTaxCode(taxCode);
    this.lastStateCheckAtMs.delete(norm);
    this.lastDriveCheckAtMs.delete(norm);
  }

  private driveBaseUrl(taxCode: string): string {
    return `${apiBaseUrl()}/identity/drive/${encodeURIComponent(this.normalizeTaxCode(taxCode))}`;
  }

  private companyRights(taxCode: string): string[] {
    const ws = this.access.current();
    if (!ws?.companies) return [];
    const norm = this.normalizeTaxCode(taxCode);
    return ws.companies[norm] ?? ws.companies[taxCode] ?? [];
  }

  canWriteCompanyDrive(taxCode: string): boolean {
    const rights = this.companyRights(taxCode);
    return rights.includes('DRIVE:WRITE') || rights.includes('DRIVE:MANAGE');
  }

  canAccessDriveSnapshot(taxCode: string): boolean {
    const rights = this.companyRights(taxCode);
    return (
      rights.includes('DRIVE:READ') ||
      rights.includes('DRIVE:WRITE') ||
      rights.includes('DRIVE:MANAGE') ||
      rights.includes('EINVOICE:VIEW') ||
      rights.includes('ETAX:VIEW') ||
      rights.includes('GNT:VIEW')
    );
  }

  async ensureCompanyDb(taxCode: string, minRequiredSchemaVersion?: number): Promise<PGlite> {
    const normalized = this.normalizeTaxCode(taxCode);
    if (!normalized) {
      throw new Error('Thiếu mã số thuế để mở kho PGlite cục bộ.');
    }

    if (!this.persistenceRequested) {
      this.persistenceRequested = true;
      void this.documentsFolder.ensureOpfsPersistence();
    }

    let dbPromise = this.dbs.get(normalized);
    if (!dbPromise) {
      dbPromise = this.openDatabaseInstance(normalized).catch((err) => {
        this.dbs.delete(normalized);
        throw err;
      });
      this.dbs.set(normalized, dbPromise);
    }

    const db = await dbPromise;
    const desiredVersion = Math.max(
      minRequiredSchemaVersion ?? 0,
      this.architectureSync.serverSchemaVersion(),
      this.highestKnownMigrationVersion()
    );
    const currentApplied = this.dbAppliedVersion.get(normalized) ?? 0;
    if (currentApplied < desiredVersion) {
      await this.upgradeDbToLatestSchema(normalized, db, desiredVersion);
    }
    return db;
  }

  private async openDatabaseInstance(taxCode: string): Promise<PGlite> {
    const [{ PGlite: PGliteCtor }, pgliteWasmModule, initdbWasmModule, fsBundle] = await Promise.all([
      import('@electric-sql/pglite'),
      fetch('assets/pglite/pglite.wasm').then(async (res) => {
        if (!res.ok) throw new Error(`Không tải được pglite.wasm (HTTP ${res.status}).`);
        return WebAssembly.compile(await res.arrayBuffer());
      }),
      fetch('assets/pglite/initdb.wasm').then(async (res) => {
        if (!res.ok) throw new Error(`Không tải được initdb.wasm (HTTP ${res.status}).`);
        return WebAssembly.compile(await res.arrayBuffer());
      }),
      fetch('assets/pglite/pglite-fs.bin').then((res) => {
        if (!res.ok) throw new Error(`Không tải được pglite-fs.bin (HTTP ${res.status}).`);
        return res.blob();
      })
    ]);

    const db = new PGliteCtor(this.storageUri(taxCode), {
      pgliteWasmModule,
      initdbWasmModule,
      fsBundle
    });
    await db.waitReady;

    await db.exec(`
      CREATE TABLE IF NOT EXISTS public.schema_migrations (
        version INTEGER PRIMARY KEY,
        module_id TEXT NOT NULL,
        name TEXT NOT NULL,
        applied_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
      );
    `);

    await this.upgradeDbToLatestSchema(taxCode, db);
    return db;
  }

  private highestKnownMigrationVersion(): number {
    let maxVer = BUNDLED_CLIENT_MIGRATIONS[BUNDLED_CLIENT_MIGRATIONS.length - 1]?.version ?? 4;
    for (const m of this.architectureSync.catalogMigrations()) {
      if (m.version > maxVer) maxVer = m.version;
    }
    return maxVer;
  }

  private async upgradeAllOpenDatabases(targetVersion: number): Promise<void> {
    const entries = Array.from(this.dbs.entries());
    for (const [taxCode, dbPromise] of entries) {
      try {
        const db = await dbPromise;
        const prev = this.dbAppliedVersion.get(taxCode) ?? 0;
        if (prev < targetVersion) {
          await this.upgradeDbToLatestSchema(taxCode, db, targetVersion);
          this.invalidateSyncCheck(taxCode);
          if (this.stats()?.taxCode === taxCode) {
            await this.refreshStats(taxCode);
          }
        }
      } catch {
        // Nếu 1 DB chưa sẵn sàng sẽ được nâng cấp ngay ở lần truy cập kế tiếp.
      }
    }
  }

  /**
   * Trái tim nâng cấp cấu trúc trực tuyến từ DB Master (HUNG_DB4) xuống PGlite ổ C: máy khách:
   * - Hợp nhất kịch bản đóng gói sẵn (v1..v4) và mọi kịch bản mới trên Server Master DB (v5, v6...) cho TẤT CẢ các phân hệ.
   * - Nếu Server báo phiên bản cao hơn danh mục hiện có trên trình duyệt, tự động kéo phần chênh lệch DDL từ Server về.
   * - Áp dụng tuần tự trong Transaction, ghi sổ public.schema_migrations & core.module_states mà không xóa dữ liệu cũ.
   */
  private async upgradeDbToLatestSchema(
    taxCode: string,
    db: PGlite,
    minTargetVersion = 0
  ): Promise<number> {
    const inFlight = this.migrationLocks.get(taxCode);
    if (inFlight) {
      await inFlight;
    }

    const task = this.runMigrationsInternal(taxCode, db, minTargetVersion).finally(() => {
      if (this.migrationLocks.get(taxCode) === task) {
        this.migrationLocks.delete(taxCode);
      }
    });
    this.migrationLocks.set(taxCode, task);
    return task;
  }

  private async runMigrationsInternal(
    taxCode: string,
    db: PGlite,
    minTargetVersion: number
  ): Promise<number> {
    const desired = Math.max(
      minTargetVersion,
      this.architectureSync.serverSchemaVersion(),
      this.highestKnownMigrationVersion()
    );

    if (desired > this.highestKnownMigrationVersion()) {
      await this.architectureSync.ensureMigrationsUpTo(desired);
    }

    const appliedRes = await db.query<{ version: number }>(
      'SELECT version FROM public.schema_migrations ORDER BY version ASC;'
    );
    const appliedVersions = new Set(appliedRes.rows.map((r) => Number(r.version)));

    const mergedByVersion = new Map<number, ClientSqlMigration>();
    for (const m of BUNDLED_CLIENT_MIGRATIONS) {
      mergedByVersion.set(m.version, m);
    }
    for (const m of this.architectureSync.catalogMigrations()) {
      mergedByVersion.set(m.version, m);
    }

    const migrations = Array.from(mergedByVersion.values()).sort((a, b) => a.version - b.version);
    let maxApplied = appliedVersions.size > 0 ? Math.max(...Array.from(appliedVersions)) : 0;

    for (const migration of migrations) {
      if (appliedVersions.has(migration.version)) continue;
      await db.exec(migration.postgresSql);
      await db.query(
        'INSERT INTO public.schema_migrations (version, module_id, name) VALUES ($1, $2, $3) ON CONFLICT (version) DO NOTHING;',
        [migration.version, migration.moduleId, migration.name]
      );
      appliedVersions.add(migration.version);
      if (migration.version > maxApplied) {
        maxApplied = migration.version;
      }
    }

    if (maxApplied >= 4) {
      await this.ensureCoreCompanySeed(db, taxCode, maxApplied);
    }

    this.dbAppliedVersion.set(taxCode, maxApplied);
    return maxApplied;
  }

  private async ensureCoreCompanySeed(db: PGlite, taxCode: string, schemaVer: number): Promise<void> {
    await db.query(
      `INSERT INTO core.company_profiles (company_tax_code, source_type, updated_at)
       VALUES ($1, 'PGLITE_AUTO', NOW())
       ON CONFLICT (company_tax_code) DO UPDATE SET updated_at = NOW();`,
      [taxCode]
    );

    for (const mod of ['core', 'etax', 'bank', 'amis', 'audit', 'cflow', 'portal']) {
      await db.query(
        `INSERT INTO core.module_states (module_id, company_tax_code, schema_version, is_enabled, updated_at)
         VALUES ($1, $2, $3, TRUE, NOW())
         ON CONFLICT (module_id, company_tax_code) DO UPDATE SET
           schema_version = GREATEST(core.module_states.schema_version, EXCLUDED.schema_version),
           updated_at = NOW();`,
        [mod, taxCode, schemaVer]
      );
    }
  }

  async syncCompanyWithServer(
    taxCode: string,
    api: ETaxApiService,
    force = false
  ): Promise<boolean> {
    const normalized = this.normalizeTaxCode(taxCode);
    if (!normalized) return false;

    try {
      await this.ensureCompanyDb(normalized);
    } catch (err) {
      this.lastError.set(err instanceof Error ? err.message : 'Không mở được kho PGlite cục bộ.');
      return false;
    }

    const now = Date.now();
    const lastChecked = this.lastStateCheckAtMs.get(normalized) ?? 0;
    if (!force && lastChecked > 0 && now - lastChecked < SYNC_FRESHNESS_WINDOW_MS) {
      return true;
    }

    const active = this.inFlightSyncs.get(normalized);
    if (active) {
      return active;
    }

    this.lastStateCheckAtMs.delete(normalized);
    const task = this.executeCompanySync(normalized, api, force).finally(() => {
      this.inFlightSyncs.delete(normalized);
    });
    this.inFlightSyncs.set(normalized, task);
    return task;
  }

  private async executeCompanySync(normalized: string, api: ETaxApiService, force = false): Promise<boolean> {
    let db = await this.ensureCompanyDb(normalized);
    const localWatermarks = await this.readWatermarks(db, normalized);

    let remoteState: Awaited<
      ReturnType<ETaxApiService['clientSyncState']> extends import('rxjs').Observable<infer T>
        ? Promise<T>
        : never
    >;
    try {
      remoteState = await firstValueFrom(api.clientSyncState(normalized));
    } catch (err) {
      // A cached database may outlive a login. Only fall back after this session
      // has checked scope, and never when the server denied access.
      const disconnected = err instanceof HttpErrorResponse && err.status === 0;
      const useCache = disconnected && this.observedSequences.has(normalized) && localWatermarks.size > 0;
      if (!disconnected) this.observedSequences.delete(normalized);
      this.markOffline(normalized, useCache);
      return useCache;
    }
    this.markOffline(normalized, false);

    // Nếu Server Master DB (HUNG_DB4) vừa có phiên bản schema mới, kéo DDL và nâng cấp PGlite ngay trước khi nạp dữ liệu!
    if (remoteState.schemaVersion > (this.dbAppliedVersion.get(normalized) ?? 0)) {
      this.architectureSync.notifyObservedServerSchemaVersion(remoteState.schemaVersion);
      db = await this.ensureCompanyDb(normalized, remoteState.schemaVersion);
    }

    const remoteEntries = Object.entries(remoteState.streams || {});
    if (remoteEntries.length === 0) {
      this.observedSequences.delete(normalized);
      return false;
    }

    const remoteTotalRows = remoteEntries.reduce((acc, [, info]) => acc + Number(info.rowCount || 0), 0);
    let pulledFromServer = false;

    const mismatchedBeforeDelta = remoteEntries.filter(([key, info]) => {
      const local = localWatermarks.get(key.toLowerCase());
      return !local || local.revision !== info.revision || local.row_count !== info.rowCount;
    });

    const scopedSequences = remoteEntries.map(([key]) => localWatermarks.get(key.toLowerCase())?.last_sequence ?? 0);
    const lastSequence = this.observedSequences.get(normalized) ?? Math.min(...scopedSequences);
    const reset = lastSequence > remoteState.latestSequence;
    if (mismatchedBeforeDelta.length === 0 && remoteState.latestSequence === lastSequence) {
      await this.reconcileWithCompanyDriveSnapshot(normalized, db, remoteTotalRows, force, false);
      this.observedSequences.set(normalized, lastSequence);
      this.lastStateCheckAtMs.set(normalized, Date.now());
      return true;
    }

    let deltaFailed = reset;
    if (localWatermarks.size > 0 && remoteState.latestSequence > lastSequence) {
      try {
        const manifest = await firstValueFrom(api.clientSyncManifest(normalized, lastSequence));
        let maxAppliedSeq = lastSequence;
        for (const item of [...manifest.items].sort((a, b) => a.sequenceNumber - b.sequenceNumber)) {
          if (item.sequenceNumber > remoteState.latestSequence) continue;
          const stream = item.streamKey.toLowerCase();
          if (!remoteEntries.some(([key]) => key.toLowerCase() === stream)) continue;
          const pkg = await firstValueFrom(api.clientSyncPackage(normalized, item.sequenceNumber));
          if (!pkg?.compressedPayloadBase64) throw new Error('Thiếu dữ liệu đồng bộ.');
          await this.importCompressedBase64(
            normalized,
            pkg.compressedPayloadBase64,
            item.payloadSha256 || pkg.payloadSha256,
            item.sequenceNumber
          );
          pulledFromServer = true;
          if (item.sequenceNumber > maxAppliedSeq) {
            maxAppliedSeq = item.sequenceNumber;
          }
        }
        if (maxAppliedSeq > lastSequence) {
          const appliedVer = this.dbAppliedVersion.get(normalized) ?? 4;
          void firstValueFrom(api.clientSyncAck(normalized, maxAppliedSeq, appliedVer)).catch(() => {});
        }
      } catch (err) {
        if (err instanceof HttpErrorResponse && (err.status === 401 || err.status === 403)) {
          this.observedSequences.delete(normalized);
          return false;
        }
        deltaFailed = true;
      }
    }

    const refreshedWatermarks = await this.readWatermarks(db, normalized);
    const actualCounts = await this.readActualTableCounts(db, normalized);
    const streamsNeedingBootstrap: ETaxStreamKey[] = [];

    for (const [rawKey, remoteInfo] of remoteEntries) {
      const key = rawKey.toLowerCase() as ETaxStreamKey;
      const local = refreshedWatermarks.get(key);
      const actualCnt = actualCounts[key] ?? 0;

      if (remoteInfo.rowCount === 0 && actualCnt === 0) {
        await this.writeWatermark(db, normalized, key, remoteInfo.revision, remoteState.latestSequence, 0);
        continue;
      }

      // Không xóa dữ liệu cục bộ (đã nạp từ Drive hoặc đồng bộ trước) nếu Server trống 0 dòng mà không có sequence xóa mới
      if (remoteInfo.rowCount === 0 && actualCnt > 0 && !deltaFailed) {
        const explicitServerDelete = Boolean(local && remoteState.latestSequence > local.last_sequence);
        if (!explicitServerDelete) {
          continue;
        }
      }

      if (deltaFailed || !local || local.revision !== remoteInfo.revision || actualCnt !== remoteInfo.rowCount) {
        streamsNeedingBootstrap.push(key);
      }
    }

    if (streamsNeedingBootstrap.length > 0) {
      const boot = await firstValueFrom(api.clientSyncBootstrap(normalized, streamsNeedingBootstrap));
      if (boot.minSchemaVersion > (this.dbAppliedVersion.get(normalized) ?? 0)) {
        await this.ensureCompanyDb(normalized, boot.minSchemaVersion);
      }
      await this.importCompressedBase64(
        normalized,
        boot.compressedPayloadBase64,
        boot.payloadSha256,
        boot.latestSequence
      );
      pulledFromServer = true;
      if (boot.latestSequence > 0) {
        const appliedVer = this.dbAppliedVersion.get(normalized) ?? 4;
        void firstValueFrom(api.clientSyncAck(normalized, boot.latestSequence, appliedVer)).catch(() => {});
      }
    }

    // Tự động đối chiếu 2 chiều với Kho Google Drive của công ty:
    // - Người mới / máy chưa đồng bộ: tự động tải & import gói ETax_PGlite_Latest_<MST>.json.gz từ Drive.
    // - Máy Quản lý Drive / người có quyền ghi Drive khi đã đồng bộ đủ: tự động đẩy ngược gói mới lên Drive.
    await this.reconcileWithCompanyDriveSnapshot(normalized, db, remoteTotalRows, force, pulledFromServer);

    await this.refreshStats(normalized);
    this.observedSequences.set(normalized, remoteState.latestSequence);
    this.lastStateCheckAtMs.set(normalized, Date.now());
    this.lastError.set(null);
    return true;
  }

  private sumCounts(counts: Record<ETaxStreamKey, number>): number {
    return (
      (counts.invoices || 0) +
      (counts.declarations || 0) +
      (counts.payment_vouchers || 0) +
      (counts.suppliers || 0) +
      (counts.sync_histories || 0)
    );
  }

  private async readDriveSnapshotWatermark(
    db: PGlite,
    taxCode: string
  ): Promise<{ revision: string; rowCount: number; syncedAtUtc: string | null } | null> {
    if ((this.dbAppliedVersion.get(taxCode) ?? 0) < 4) return null;
    const res = await db.query<{ revision: string; row_count: number; synced_at_utc: string | null }>(
      `SELECT revision, row_count::int AS row_count, synced_at_utc::text AS synced_at_utc
       FROM core.sync_watermarks
       WHERE module_id = 'drive' AND stream_key = 'pglite_snapshot' AND company_tax_code = $1;`,
      [taxCode]
    );
    const row = res.rows[0];
    if (!row) return null;
    return {
      revision: row.revision || '',
      rowCount: Number(row.row_count || 0),
      syncedAtUtc: row.synced_at_utc ?? null
    };
  }

  private async writeDriveSnapshotWatermark(
    db: PGlite,
    taxCode: string,
    sha256: string,
    rowCount: number
  ): Promise<void> {
    if ((this.dbAppliedVersion.get(taxCode) ?? 0) < 4) return;
    await db.query(
      `INSERT INTO core.sync_watermarks (module_id, stream_key, company_tax_code, revision, last_sequence, row_count, synced_at_utc)
       VALUES ('drive', 'pglite_snapshot', $1, $2, 0, $3, NOW())
       ON CONFLICT (module_id, stream_key, company_tax_code) DO UPDATE SET
         revision = EXCLUDED.revision,
         row_count = EXCLUDED.row_count,
         synced_at_utc = NOW();`,
      [taxCode, sha256, Math.max(0, rowCount)]
    );
  }

  private async reconcileWithCompanyDriveSnapshot(
    normalized: string,
    db: PGlite,
    remoteServerTotalRows: number,
    force: boolean,
    justPulledFromServer: boolean
  ): Promise<void> {
    if (!this.canAccessDriveSnapshot(normalized)) return;

    const localCounts = await this.readActualTableCounts(db, normalized);
    const localTotalRows = this.sumCounts(localCounts);
    const now = Date.now();
    const lastDriveCheck = this.lastDriveCheckAtMs.get(normalized) ?? 0;

    if (!force && !justPulledFromServer && localTotalRows > 0 && lastDriveCheck > 0 && now - lastDriveCheck < DRIVE_META_CHECK_WINDOW_MS) {
      return;
    }
    this.lastDriveCheckAtMs.set(normalized, now);

    let meta: DrivePgliteSnapshotMeta;
    try {
      meta = await firstValueFrom(
        this.http.get<DrivePgliteSnapshotMeta>(`${this.driveBaseUrl(normalized)}/pglite-snapshot/meta`)
      );
      this.driveSyncMeta.set(meta);
    } catch {
      return;
    }

    if (!meta.driveLinked) return;

    const driveWm = await this.readDriveSnapshotWatermark(db, normalized);
    const driveSha = (meta.sha256 || '').trim().toLowerCase();
    const localDriveSha = (driveWm?.revision || '').trim().toLowerCase();
    const driveIsDifferent = Boolean(driveSha && driveSha !== localDriveSha);

    const driveModMs = meta.modifiedTimeUtc ? Date.parse(meta.modifiedTimeUtc) : 0;
    const localSyncMs = driveWm?.syncedAtUtc ? Date.parse(driveWm.syncedAtUtc) : 0;
    const driveNewerThanLocal = driveModMs > 0 && (localSyncMs === 0 || driveModMs > localSyncMs + 3000);

    const shouldAutoPullFromDrive =
      meta.available &&
      meta.rowCount > 0 &&
      (localTotalRows === 0 ||
        (driveIsDifferent && (remoteServerTotalRows === 0 || meta.rowCount > localTotalRows || (!justPulledFromServer && driveNewerThanLocal))));

    if (shouldAutoPullFromDrive) {
      try {
        const imported = await this.pullCompanySnapshotFromDrive(normalized, meta.sha256 ?? undefined);
        if (imported.importedCount > 0) {
          this.driveSyncNotice.set(
            `Đã tự động nạp ${imported.importedCount} bản ghi từ Kho Google Drive vào PGlite cục bộ.`
          );
          return;
        }
      } catch {
        // Bỏ qua lỗi tạm thời khi tự tải từ Drive để không chặn luồng đọc dữ liệu hiện tại.
      }
    }

    if (!this.canWriteCompanyDrive(normalized) || localTotalRows === 0) return;

    const shouldAutoPushToDrive =
      !meta.available ||
      localTotalRows > meta.rowCount ||
      (justPulledFromServer && localTotalRows >= meta.rowCount);

    if (shouldAutoPushToDrive) {
      void this.pushCompanySnapshotToDrive(normalized, false).catch(() => {});
    }
  }

  async pullCompanySnapshotFromDrive(
    taxCode: string,
    expectedMetaSha?: string
  ): Promise<{ importedCount: number; sha256: string }> {
    const normalized = this.normalizeTaxCode(taxCode);
    const db = await this.ensureCompanyDb(normalized);
    const res = await firstValueFrom(
      this.http.get(`${this.driveBaseUrl(normalized)}/pglite-snapshot`, {
        observe: 'response',
        responseType: 'blob'
      })
    );
    const blob = res.body;
    if (!blob || blob.size === 0) {
      return { importedCount: 0, sha256: '' };
    }

    const headerSha = res.headers.get('X-Payload-Sha256') || expectedMetaSha || undefined;
    const arrayBuf = await blob.arrayBuffer();
    const bytes = new Uint8Array(arrayBuf);
    if (headerSha) {
      await this.verifyPayloadSha256(bytes, headerSha);
    }

    let jsonText: string;
    if (bytes.length >= 2 && bytes[0] === 0x1f && bytes[1] === 0x8b && typeof DecompressionStream !== 'undefined') {
      jsonText = await new Response(
        new Blob([bytes]).stream().pipeThrough(new DecompressionStream('gzip'))
      ).text();
    } else {
      jsonText = new TextDecoder().decode(bytes);
    }

    const parsed = JSON.parse(jsonText) as Partial<ETaxSnapshotEnvelope>;
    const importedCount = await this.applyParsedEnvelope(normalized, parsed, Number(parsed.latestSequence ?? 0));
    const effectiveSha = (headerSha || expectedMetaSha || '').toLowerCase();
    if (effectiveSha) {
      const counts = await this.readActualTableCounts(db, normalized);
      await this.writeDriveSnapshotWatermark(db, normalized, effectiveSha, this.sumCounts(counts));
    }
    await this.refreshStats(normalized);
    return { importedCount, sha256: effectiveSha };
  }

  async pushCompanySnapshotToDrive(
    taxCode: string,
    throwOnError = true
  ): Promise<DriveSnapshotUploadResult | null> {
    const normalized = this.normalizeTaxCode(taxCode);
    if (!normalized) return null;

    const existing = this.inFlightDrivePushes.get(normalized);
    if (existing) return existing;

    const task = this.executePushToDrive(normalized, throwOnError).finally(() => {
      this.inFlightDrivePushes.delete(normalized);
    });
    this.inFlightDrivePushes.set(normalized, task);
    return task;
  }

  private async executePushToDrive(
    normalized: string,
    throwOnError: boolean
  ): Promise<DriveSnapshotUploadResult | null> {
    try {
      const db = await this.ensureCompanyDb(normalized);
      const { blob, fileName, rowCount } = await this.exportSnapshotBlob(normalized);
      if (rowCount <= 0) return null;

      const schemaVer = this.dbAppliedVersion.get(normalized) ?? 4;
      const form = new FormData();
      form.append('file', blob, fileName);
      form.append('rowCount', String(rowCount));
      form.append('schemaVersion', String(schemaVer));

      const result = await firstValueFrom(
        this.http.put<DriveSnapshotUploadResult>(
          `${this.driveBaseUrl(normalized)}/pglite-snapshot`,
          form
        )
      );
      if (result?.meta) {
        this.driveSyncMeta.set(result.meta);
        if (result.meta.sha256) {
          await this.writeDriveSnapshotWatermark(db, normalized, result.meta.sha256, result.meta.rowCount || rowCount);
        }
        if (result.uploaded) {
          this.driveSyncNotice.set(
            `Đã tự động đẩy gói dữ liệu PGlite (${result.meta.rowCount || rowCount} bản ghi) lên Kho Google Drive công ty.`
          );
        }
      }
      return result;
    } catch (err) {
      if (throwOnError) throw err;
      return null;
    }
  }

  private async readWatermarks(db: PGlite, taxCode: string): Promise<Map<string, LocalWatermarkRow>> {
    const res = await db.query<LocalWatermarkRow>(
      `SELECT stream_key, revision, last_sequence::int AS last_sequence, row_count::int AS row_count
       FROM etax.sync_watermarks
       WHERE company_tax_code = $1;`,
      [taxCode]
    );
    const map = new Map<string, LocalWatermarkRow>();
    for (const row of res.rows) {
      map.set(row.stream_key.toLowerCase(), {
        stream_key: row.stream_key.toLowerCase(),
        revision: row.revision,
        last_sequence: Number(row.last_sequence || 0),
        row_count: Number(row.row_count || 0)
      });
    }
    return map;
  }

  private async writeWatermark(
    db: PGlite,
    taxCode: string,
    streamKey: ETaxStreamKey,
    revision: string,
    sequenceNumber: number,
    rowCount: number
  ): Promise<void> {
    const seq = Math.max(0, sequenceNumber);
    const cnt = Math.max(0, rowCount);

    await db.query(
      `INSERT INTO etax.sync_watermarks (stream_key, company_tax_code, revision, last_sequence, row_count, synced_at_utc)
       VALUES ($1, $2, $3, $4, $5, NOW())
       ON CONFLICT (stream_key) DO UPDATE SET
         company_tax_code = EXCLUDED.company_tax_code,
         revision = EXCLUDED.revision,
         last_sequence = GREATEST(etax.sync_watermarks.last_sequence, EXCLUDED.last_sequence),
         row_count = EXCLUDED.row_count,
         synced_at_utc = NOW();`,
      [streamKey, taxCode, revision, seq, cnt]
    );

    if ((this.dbAppliedVersion.get(taxCode) ?? 0) >= 4) {
      await db.query(
        `INSERT INTO core.sync_watermarks (module_id, stream_key, company_tax_code, revision, last_sequence, row_count, synced_at_utc)
         VALUES ('etax', $1, $2, $3, $4, $5, NOW())
         ON CONFLICT (module_id, stream_key, company_tax_code) DO UPDATE SET
           revision = EXCLUDED.revision,
           last_sequence = GREATEST(core.sync_watermarks.last_sequence, EXCLUDED.last_sequence),
           row_count = EXCLUDED.row_count,
           synced_at_utc = NOW();`,
        [streamKey, taxCode, revision, seq, cnt]
      );
    }
  }

  private async readActualTableCounts(
    db: PGlite,
    taxCode: string
  ): Promise<Record<ETaxStreamKey, number>> {
    const res = await db.query<{
      inv_cnt: number;
      tk_cnt: number;
      gnt_cnt: number;
      sup_cnt: number;
      hist_cnt: number;
    }>(
      `SELECT
        (SELECT COUNT(*)::int FROM etax.invoices WHERE company_tax_code = $1) AS inv_cnt,
        (SELECT COUNT(*)::int FROM etax.tax_declarations WHERE company_tax_code = $1) AS tk_cnt,
        (SELECT COUNT(*)::int FROM etax.payment_vouchers WHERE company_tax_code = $1) AS gnt_cnt,
        (SELECT COUNT(*)::int FROM etax.suppliers WHERE company_tax_code = $1) AS sup_cnt,
        (SELECT COUNT(*)::int FROM etax.sync_histories WHERE company_tax_code = $1) AS hist_cnt;`,
      [taxCode]
    );
    const row = res.rows[0];
    let bankAcc = 0;
    let bankStmt = 0;
    let bankTx = 0;
    try {
      const bankRes = await db.query<{ acc_cnt: number; stmt_cnt: number; tx_cnt: number }>(
        `SELECT
          (SELECT COUNT(*)::int FROM bank.bank_accounts WHERE company_tax_code = $1) AS acc_cnt,
          (SELECT COUNT(*)::int FROM bank.bank_statements WHERE company_tax_code = $1) AS stmt_cnt,
          (SELECT COUNT(*)::int FROM bank.bank_transactions WHERE company_tax_code = $1) AS tx_cnt;`,
        [taxCode]
      );
      bankAcc = Number(bankRes.rows[0]?.acc_cnt ?? 0);
      bankStmt = Number(bankRes.rows[0]?.stmt_cnt ?? 0);
      bankTx = Number(bankRes.rows[0]?.tx_cnt ?? 0);
    } catch {
      // schema bank.* chưa khởi tạo trên DB cũ
    }
    let contracts = 0;
    let milestones = 0;
    try {
      const cf = await db.query<{ c: number; m: number }>(
        `SELECT (SELECT COUNT(*)::int FROM cflow.contracts WHERE company_tax_code = $1) AS c,
                (SELECT COUNT(*)::int FROM cflow.contract_milestones WHERE company_tax_code = $1) AS m;`,
        [taxCode]
      );
      contracts = Number(cf.rows[0]?.c ?? 0);
      milestones = Number(cf.rows[0]?.m ?? 0);
    } catch {
      // bảng hợp đồng chưa khởi tạo trên DB cũ
    }
    return {
      cflow_contracts: contracts,
      cflow_milestones: milestones,
      invoices: Number(row?.inv_cnt ?? 0),
      declarations: Number(row?.tk_cnt ?? 0),
      payment_vouchers: Number(row?.gnt_cnt ?? 0),
      suppliers: Number(row?.sup_cnt ?? 0),
      sync_histories: Number(row?.hist_cnt ?? 0),
      bank_accounts: bankAcc,
      bank_statements: bankStmt,
      bank_transactions: bankTx
    };
  }

  async upsertInvoices(
    taxCode: string,
    invoices: FdiSuiteInvoice[],
    replaceAll = false
  ): Promise<void> {
    const normalized = this.normalizeTaxCode(taxCode);
    if (!normalized || (!replaceAll && invoices.length === 0)) return;

    try {
      const db = await this.ensureCompanyDb(normalized);
      await db.transaction(async (tx) => {
        if (replaceAll) {
          await tx.query('DELETE FROM etax.invoice_items WHERE company_tax_code = $1;', [normalized]);
          await tx.query('DELETE FROM etax.invoices WHERE company_tax_code = $1;', [normalized]);
          await tx.query('DELETE FROM etax.invoice_relation_groups WHERE company_tax_code = $1;', [normalized]);
        }

        for (const inv of invoices) {
          await this.upsertSingleInvoiceInTx(tx, normalized, inv, !replaceAll);
        }
      });

      await this.refreshStats(normalized);
      this.lastError.set(null);
    } catch (err) {
      this.lastError.set(err instanceof Error ? err.message : 'Lỗi ghi hóa đơn vào PGlite cục bộ.');
    }
  }

  private async upsertSingleInvoiceInTx(
    tx: { query: PGlite['query'] },
    normalized: string,
    inv: FdiSuiteInvoice,
    clearExistingLines: boolean
  ): Promise<void> {
    const direction = inv.invoiceType === 'PURCHASE' ? 'PURCHASE' : 'SOLD';
    const sellerTaxCode = inv.nbmst || '';
    const sellerName = inv.nbten || '';
    const buyerTaxCode = inv.nmmst || '';
    const buyerName = inv.nmten || inv.nmtnmua || '';
    const counterpartyTaxCode = direction === 'PURCHASE' ? sellerTaxCode : buyerTaxCode;
    const counterpartyName = direction === 'PURCHASE' ? sellerName : buyerName;
    const tdlap = inv.tdlap || new Date().toISOString();
    const invoiceDate = this.extractDateOnly(inv.tdlap) || tdlap.slice(0, 10);
    const tchat = Number(inv.tchat ?? 1);
    const currencyCode = (inv.dvtte || 'VND').trim() || 'VND';
    const exchangeRate = Number(inv.tgia ?? 1) || 1;

    if (inv.relativeInvoiceGroupId) {
      await tx.query(
        `INSERT INTO etax.invoice_relation_groups (
          id, company_tax_code, root_invoice_id, invoice_count, updated_at
        ) VALUES ($1, $2, $3, $4, NOW())
        ON CONFLICT (id) DO UPDATE SET
          invoice_count = GREATEST(etax.invoice_relation_groups.invoice_count, EXCLUDED.invoice_count),
          updated_at = NOW();`,
        [
          inv.relativeInvoiceGroupId,
          normalized,
          inv.id,
          Array.isArray(inv.relativeInvoices) ? inv.relativeInvoices.length : 1
        ]
      );
    }

    await tx.query(
      `
      INSERT INTO etax.invoices (
        id, company_tax_code, direction, khmshdon, khhdon, shdon, invoice_date, tdlap,
        nky, mhdon, cqt, cqtcks, ladhddt,
        counterparty_tax_code, counterparty_name,
        seller_tax_code, seller_name, seller_address, seller_bank_account, seller_bank_name, seller_phone, seller_website,
        buyer_tax_code, buyer_name, buyer_contact_name, buyer_address, buyer_bank_account, buyer_cccd,
        amount_before_tax, tax_amount, discount_amount, fee_amount, total_amount,
        total_amount_words, payment_method, currency_code, exchange_rate,
        tthai, ttxly, tchat,
        orig_template_code, orig_symbol, orig_invoice_no, relative_group_id, relative_invoices_json,
        tra_cuu_url, tra_cuu_key, ngcnhat, file_name, folder_url, supplier_tax_status,
        is_tu_choi_ke_khai, is_khong_du_dk_khau_tru, is_not_for_declaration, is_error_invoice,
        notes, created_at, updated_at, metadata_json, synced_at_utc
      ) VALUES (
        $1, $2, $3::etax.invoice_direction, $4, $5, $6, $7::date, $8::timestamptz,
        $9, $10, $11, $12, $13,
        $14, $15,
        $16, $17, $18, $19, $20, $21, $22,
        $23, $24, $25, $26, $27, $28,
        $29, $30, $31, $32, $33,
        $34, $35, $36, $37,
        $38, $39, $40,
        $41, $42, $43, $44, $45::jsonb,
        $46, $47, $48, $49, $50, $51,
        $52, $53, $54, $55,
        $56, $57::timestamptz, $58::timestamptz, $59::jsonb, NOW()
      )
      ON CONFLICT (id) DO UPDATE SET
        direction = EXCLUDED.direction,
        khmshdon = EXCLUDED.khmshdon,
        khhdon = EXCLUDED.khhdon,
        shdon = EXCLUDED.shdon,
        invoice_date = EXCLUDED.invoice_date,
        tdlap = EXCLUDED.tdlap,
        nky = EXCLUDED.nky,
        mhdon = EXCLUDED.mhdon,
        cqt = EXCLUDED.cqt,
        cqtcks = EXCLUDED.cqtcks,
        ladhddt = EXCLUDED.ladhddt,
        counterparty_tax_code = EXCLUDED.counterparty_tax_code,
        counterparty_name = EXCLUDED.counterparty_name,
        seller_tax_code = EXCLUDED.seller_tax_code,
        seller_name = EXCLUDED.seller_name,
        seller_address = EXCLUDED.seller_address,
        seller_bank_account = EXCLUDED.seller_bank_account,
        seller_bank_name = EXCLUDED.seller_bank_name,
        seller_phone = EXCLUDED.seller_phone,
        seller_website = EXCLUDED.seller_website,
        buyer_tax_code = EXCLUDED.buyer_tax_code,
        buyer_name = EXCLUDED.buyer_name,
        buyer_contact_name = EXCLUDED.buyer_contact_name,
        buyer_address = EXCLUDED.buyer_address,
        buyer_bank_account = EXCLUDED.buyer_bank_account,
        buyer_cccd = EXCLUDED.buyer_cccd,
        amount_before_tax = EXCLUDED.amount_before_tax,
        tax_amount = EXCLUDED.tax_amount,
        discount_amount = EXCLUDED.discount_amount,
        fee_amount = EXCLUDED.fee_amount,
        total_amount = EXCLUDED.total_amount,
        total_amount_words = EXCLUDED.total_amount_words,
        payment_method = EXCLUDED.payment_method,
        currency_code = EXCLUDED.currency_code,
        exchange_rate = EXCLUDED.exchange_rate,
        tthai = EXCLUDED.tthai,
        ttxly = EXCLUDED.ttxly,
        tchat = EXCLUDED.tchat,
        orig_template_code = EXCLUDED.orig_template_code,
        orig_symbol = EXCLUDED.orig_symbol,
        orig_invoice_no = EXCLUDED.orig_invoice_no,
        relative_group_id = EXCLUDED.relative_group_id,
        relative_invoices_json = EXCLUDED.relative_invoices_json,
        tra_cuu_url = EXCLUDED.tra_cuu_url,
        tra_cuu_key = EXCLUDED.tra_cuu_key,
        ngcnhat = EXCLUDED.ngcnhat,
        file_name = EXCLUDED.file_name,
        folder_url = EXCLUDED.folder_url,
        supplier_tax_status = EXCLUDED.supplier_tax_status,
        is_tu_choi_ke_khai = EXCLUDED.is_tu_choi_ke_khai,
        is_khong_du_dk_khau_tru = EXCLUDED.is_khong_du_dk_khau_tru,
        is_not_for_declaration = EXCLUDED.is_not_for_declaration,
        is_error_invoice = EXCLUDED.is_error_invoice,
        notes = EXCLUDED.notes,
        created_at = COALESCE(EXCLUDED.created_at, etax.invoices.created_at),
        updated_at = EXCLUDED.updated_at,
        metadata_json = EXCLUDED.metadata_json,
        synced_at_utc = NOW();
      `,
      [
        inv.id,
        normalized,
        direction,
        String(inv.khmshdon ?? ''),
        inv.khhdon || '',
        Number(inv.shdon ?? 0),
        invoiceDate,
        tdlap,
        inv.nky ?? null,
        inv.mhdon ?? null,
        inv.cqt ?? null,
        inv.cqtcks ?? null,
        inv.ladhddt != null ? Number(inv.ladhddt) : null,
        counterpartyTaxCode,
        counterpartyName,
        sellerTaxCode,
        sellerName,
        inv.nbdchi || '',
        inv.nbstkhoan || '',
        inv.nbtnhang || '',
        inv.nbsdthoai || '',
        inv.nbwebsite || '',
        buyerTaxCode,
        buyerName,
        inv.nmtnmua || '',
        inv.nmdchi || '',
        inv.nmstkhoan || '',
        inv.nmcmnd || '',
        Number(inv.tgtcthue ?? 0),
        Number(inv.tgtthue ?? 0),
        Number(inv.ttcktmai ?? 0),
        Number(inv.tgtphi ?? 0),
        Number(inv.tgtttbso ?? 0),
        inv.tgtttbchu || '',
        inv.thttoan || '',
        currencyCode,
        exchangeRate,
        Number(inv.tthai ?? 1),
        Number(inv.ttxly ?? 5),
        tchat,
        inv.khmshdgoc ?? null,
        inv.khhdgoc ?? null,
        inv.shdgoc != null ? Number(inv.shdgoc) : null,
        inv.relativeInvoiceGroupId ?? null,
        JSON.stringify(inv.relativeInvoices ?? []),
        inv.traCuuUrl ?? null,
        inv.traCuuKey ?? null,
        inv.ngcnhat ?? null,
        inv.fileName ?? null,
        inv.folderUrl ?? null,
        inv.trangThaiHoatDongNNT || '',
        Boolean(inv.isTuChoiKeKhai),
        Boolean(inv.isKhongDuDieuKienKhauTru),
        Boolean(inv.isNotForDeclaration),
        Boolean(inv.isErrorInvoice),
        inv.ghiChu ?? null,
        inv.createdAt || null,
        inv.updatedAt || null,
        JSON.stringify(inv)
      ]
    );

    const lines = Array.isArray(inv.lines) ? inv.lines : [];
    if (clearExistingLines && lines.length > 0) {
      await tx.query('DELETE FROM etax.invoice_items WHERE invoice_id = $1;', [inv.id]);
    }
    for (let idx = 0; idx < lines.length; idx++) {
      const l = lines[idx];
      const lineNo = Number(l.stt ?? idx + 1);
      const lineId = l.id && String(l.id).trim() ? String(l.id) : `${inv.id}:${idx + 1}`;
      await tx.query(
        `INSERT INTO etax.invoice_items (
          line_id, invoice_id, company_tax_code, line_number, tchat,
          item_code, item_name, unit_name, quantity, unit_price,
          discount_rate, discount_amount, line_amount,
          vat_rate_text, vat_rate_num, vat_amount,
          currency_code, exchange_rate, sort_order,
          extra_fields_json, special_fields_json, updated_at
        ) VALUES (
          $1, $2, $3, $4, $5,
          $6, $7, $8, $9, $10,
          $11, $12, $13,
          $14, $15, $16,
          $17, $18, $19,
          $20::jsonb, $21::jsonb, NOW()
        )
        ON CONFLICT (line_id) DO UPDATE SET
          line_number = EXCLUDED.line_number,
          tchat = EXCLUDED.tchat,
          item_code = EXCLUDED.item_code,
          item_name = EXCLUDED.item_name,
          unit_name = EXCLUDED.unit_name,
          quantity = EXCLUDED.quantity,
          unit_price = EXCLUDED.unit_price,
          discount_rate = EXCLUDED.discount_rate,
          discount_amount = EXCLUDED.discount_amount,
          line_amount = EXCLUDED.line_amount,
          vat_rate_text = EXCLUDED.vat_rate_text,
          vat_rate_num = EXCLUDED.vat_rate_num,
          vat_amount = EXCLUDED.vat_amount,
          currency_code = EXCLUDED.currency_code,
          exchange_rate = EXCLUDED.exchange_rate,
          sort_order = EXCLUDED.sort_order,
          extra_fields_json = EXCLUDED.extra_fields_json,
          special_fields_json = EXCLUDED.special_fields_json,
          updated_at = NOW();`,
        [
          lineId,
          inv.id,
          normalized,
          lineNo,
          Number(l.tchat ?? 1),
          l.mhhdvu || '',
          l.ten || '',
          l.dvtinh || '',
          Number(l.sluong ?? 0),
          Number(l.dgia ?? 0),
          Number(l.tlckhau ?? 0),
          Number(l.stckhau ?? 0),
          Number(l.thtien ?? 0),
          l.ltsuat || '',
          l.tsuat != null ? Number(l.tsuat) : null,
          Number(l.tthue ?? 0),
          (l.dvtte || currencyCode).trim() || 'VND',
          Number(l.tgia ?? exchangeRate) || 1,
          Number(l.sxep ?? idx + 1),
          JSON.stringify(l.ttkhac ?? []),
          JSON.stringify(l.tthhdtrung ?? [])
        ]
      );
    }
  }

  async updateLocalInvoiceFlag(
    taxCode: string,
    invoiceId: string,
    patch: Record<string, boolean>
  ): Promise<void> {
    const normalized = this.normalizeTaxCode(taxCode);
    if (!normalized || !invoiceId) return;
    const db = await this.ensureCompanyDb(normalized);
    const existing = await db.query<{ metadata_json: FdiSuiteInvoice }>(
      'SELECT metadata_json FROM etax.invoices WHERE company_tax_code = $1 AND id = $2;',
      [normalized, invoiceId]
    );
    if (!existing.rows.length) return;
    const inv = { ...existing.rows[0].metadata_json };
    if ('isRejectedForDeclaration' in patch) inv.isTuChoiKeKhai = Boolean(patch['isRejectedForDeclaration']);
    if ('isNotDeductible' in patch) inv.isKhongDuDieuKienKhauTru = Boolean(patch['isNotDeductible']);
    if ('isNotForDeclaration' in patch) inv.isNotForDeclaration = Boolean(patch['isNotForDeclaration']);

    await db.transaction(async (tx) => {
      await this.upsertSingleInvoiceInTx(tx, normalized, inv, false);
    });
    this.invalidateSyncCheck(normalized);
  }

  async upsertTaxDeclarations(
    taxCode: string,
    rows: PgliteTaxDeclarationRow[],
    replaceAll = false
  ): Promise<void> {
    const normalized = this.normalizeTaxCode(taxCode);
    if (!normalized || (!replaceAll && rows.length === 0)) return;
    const db = await this.ensureCompanyDb(normalized);
    await db.transaction(async (tx) => {
      if (replaceAll) {
        await tx.query('DELETE FROM etax.tax_notifications WHERE company_tax_code = $1;', [normalized]);
        await tx.query('DELETE FROM etax.tax_attachments WHERE company_tax_code = $1;', [normalized]);
        await tx.query('DELETE FROM etax.tax_declarations WHERE company_tax_code = $1;', [normalized]);
      }
      for (const raw of rows) {
        const item = this.normalizeDeclarationRow(raw);
        const filingDate = this.extractDateOnly(item.ngayNop);
        const notifications = item.notifications ?? [];
        const attachments = item.attachments ?? [];

        await tx.query(
          `INSERT INTO etax.tax_declarations (
            id, company_tax_code, to_khai_id, user_name, source, ten_tthc,
            ma_giao_dich, to_khai, ky_tinh_thue, loai_to_khai, lan_nop, lan_bo_sung,
            filing_date, ngay_nop, noi_nop, trang_thai, file_url, has_file,
            notification_count, attachment_count, updated_at, metadata_json, synced_at_utc
          ) VALUES (
            $1, $2, $3, $4, $5, $6,
            $7, $8, $9, $10, $11, $12,
            $13::date, $14::timestamptz, $15, $16, $17, $18,
            $19, $20, NOW(), $21::jsonb, NOW()
          )
          ON CONFLICT (id) DO UPDATE SET
            to_khai_id = EXCLUDED.to_khai_id,
            user_name = EXCLUDED.user_name,
            source = EXCLUDED.source,
            ten_tthc = EXCLUDED.ten_tthc,
            ma_giao_dich = EXCLUDED.ma_giao_dich,
            to_khai = EXCLUDED.to_khai,
            ky_tinh_thue = EXCLUDED.ky_tinh_thue,
            loai_to_khai = EXCLUDED.loai_to_khai,
            lan_nop = EXCLUDED.lan_nop,
            lan_bo_sung = EXCLUDED.lan_bo_sung,
            filing_date = EXCLUDED.filing_date,
            ngay_nop = EXCLUDED.ngay_nop,
            noi_nop = EXCLUDED.noi_nop,
            trang_thai = EXCLUDED.trang_thai,
            file_url = EXCLUDED.file_url,
            has_file = EXCLUDED.has_file,
            notification_count = EXCLUDED.notification_count,
            attachment_count = EXCLUDED.attachment_count,
            updated_at = NOW(),
            metadata_json = EXCLUDED.metadata_json,
            synced_at_utc = NOW();`,
          [
            item.id,
            normalized,
            item.toKhaiId || '',
            item.userName || normalized,
            item.source,
            item.tenTTHC || '',
            item.maGiaoDich || '',
            item.toKhai || '',
            item.kyTinhThue || '',
            item.loaiToKhai || '',
            item.lanNop || '',
            item.lanBoSung || '',
            filingDate,
            item.ngayNop || null,
            item.noiNop || '',
            item.trangThai || '',
            item.fileUrl || '',
            Boolean(item.hasFile || item.fileUrl),
            notifications.length,
            attachments.length,
            JSON.stringify(item)
          ]
        );

        if (!replaceAll) {
          await tx.query('DELETE FROM etax.tax_notifications WHERE declaration_id = $1;', [item.id]);
          await tx.query('DELETE FROM etax.tax_attachments WHERE declaration_id = $1;', [item.id]);
        }

        for (let i = 0; i < notifications.length; i++) {
          const tb = notifications[i];
          const tbId = tb.id && String(tb.id).trim() ? String(tb.id) : `${item.id}:tb:${i + 1}`;
          await tx.query(
            `INSERT INTO etax.tax_notifications (
              id, declaration_id, company_tax_code, stt, so_thong_bao, tieu_de, ngay_gui, nguoi_gui, file_url, has_file, updated_at
            ) VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, NOW())
            ON CONFLICT (id) DO UPDATE SET
              stt = EXCLUDED.stt,
              so_thong_bao = EXCLUDED.so_thong_bao,
              tieu_de = EXCLUDED.tieu_de,
              ngay_gui = EXCLUDED.ngay_gui,
              nguoi_gui = EXCLUDED.nguoi_gui,
              file_url = EXCLUDED.file_url,
              has_file = EXCLUDED.has_file,
              updated_at = NOW();`,
            [
              tbId,
              item.id,
              normalized,
              tb.stt || '',
              tb.soThongBao || '',
              tb.tieuDe || '',
              tb.ngayGui || '',
              tb.nguoiGui || '',
              tb.fileUrl || '',
              Boolean(tb.hasFile || tb.fileUrl)
            ]
          );
        }

        for (let i = 0; i < attachments.length; i++) {
          const att = attachments[i];
          const attId = att.id && String(att.id).trim() ? String(att.id) : `${item.id}:att:${i + 1}`;
          await tx.query(
            `INSERT INTO etax.tax_attachments (
              id, declaration_id, company_tax_code, ma_tep, ma_hso, ten_tep, dinh_dang_tep, noi_dung_tep, ecm_id, file_url, has_file, updated_at
            ) VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, NOW())
            ON CONFLICT (id) DO UPDATE SET
              ma_tep = EXCLUDED.ma_tep,
              ma_hso = EXCLUDED.ma_hso,
              ten_tep = EXCLUDED.ten_tep,
              dinh_dang_tep = EXCLUDED.dinh_dang_tep,
              noi_dung_tep = EXCLUDED.noi_dung_tep,
              ecm_id = EXCLUDED.ecm_id,
              file_url = EXCLUDED.file_url,
              has_file = EXCLUDED.has_file,
              updated_at = NOW();`,
            [
              attId,
              item.id,
              normalized,
              att.maTep || '',
              att.maHso || '',
              att.tenTep || '',
              att.dinhDangTep || '',
              att.noiDungTep ?? null,
              att.ecmId || '',
              att.fileUrl || '',
              Boolean(att.hasFile || att.fileUrl)
            ]
          );
        }
      }
    });
  }

  async upsertPaymentVouchers(
    taxCode: string,
    rows: PglitePaymentVoucherRow[],
    replaceAll = false
  ): Promise<void> {
    const normalized = this.normalizeTaxCode(taxCode);
    if (!normalized || (!replaceAll && rows.length === 0)) return;
    const db = await this.ensureCompanyDb(normalized);
    await db.transaction(async (tx) => {
      if (replaceAll) {
        await tx.query('DELETE FROM etax.payment_vouchers WHERE company_tax_code = $1;', [normalized]);
      }
      for (const g of rows) {
        const voucherDate = this.extractDateOnly(g.ngayLapGNT);
        const soTienRaw = String(g.soTien ?? '0');
        const soTienNum = Number(soTienRaw.replace(/[^\d.-]/g, '')) || 0;
        await tx.query(
          `INSERT INTO etax.payment_vouchers (
            id, company_tax_code, user_name, ma_giao_dich, ma_giao_dich_ds, lan_nop,
            so_gnt, so_chung_tu, so_tien, so_tien_num, loai_tien, trang_thai,
            voucher_date, ngay_lap_gnt, ngay_gui_gnt, ngay_nop_thue, ngay_nop_ds_chi_tiet,
            hinh_thuc_nop, ngan_hang, tai_khoan_ngan_hang, ctu_id, file_url, has_file,
            updated_at, metadata_json, synced_at_utc
          ) VALUES (
            $1, $2, $3, $4, $5, $6,
            $7, $8, $9, $10, $11, $12,
            $13::date, $14::timestamptz, $15, $16, $17,
            $18, $19, $20, $21, $22, $23,
            NOW(), $24::jsonb, NOW()
          )
          ON CONFLICT (id) DO UPDATE SET
            user_name = EXCLUDED.user_name,
            ma_giao_dich = EXCLUDED.ma_giao_dich,
            ma_giao_dich_ds = EXCLUDED.ma_giao_dich_ds,
            lan_nop = EXCLUDED.lan_nop,
            so_gnt = EXCLUDED.so_gnt,
            so_chung_tu = EXCLUDED.so_chung_tu,
            so_tien = EXCLUDED.so_tien,
            so_tien_num = EXCLUDED.so_tien_num,
            loai_tien = EXCLUDED.loai_tien,
            trang_thai = EXCLUDED.trang_thai,
            voucher_date = EXCLUDED.voucher_date,
            ngay_lap_gnt = EXCLUDED.ngay_lap_gnt,
            ngay_gui_gnt = EXCLUDED.ngay_gui_gnt,
            ngay_nop_thue = EXCLUDED.ngay_nop_thue,
            ngay_nop_ds_chi_tiet = EXCLUDED.ngay_nop_ds_chi_tiet,
            hinh_thuc_nop = EXCLUDED.hinh_thuc_nop,
            ngan_hang = EXCLUDED.ngan_hang,
            tai_khoan_ngan_hang = EXCLUDED.tai_khoan_ngan_hang,
            ctu_id = EXCLUDED.ctu_id,
            file_url = EXCLUDED.file_url,
            has_file = EXCLUDED.has_file,
            updated_at = NOW(),
            metadata_json = EXCLUDED.metadata_json,
            synced_at_utc = NOW();`,
          [
            g.id,
            normalized,
            g.userName || normalized,
            g.maGiaoDich || '',
            g.maGiaoDichDs || '',
            g.lanNop || '',
            g.soGnt || '',
            g.soChungTu || '',
            soTienRaw,
            soTienNum,
            g.loaiTien || 'VND',
            g.trangThai || '',
            voucherDate,
            g.ngayLapGNT || null,
            g.ngayGuiGNT || '',
            g.ngayNopThue || '',
            g.ngayNopDsChiTiet || '',
            g.hinhThucNop || '',
            g.nganHang || '',
            g.taiKhoanNganHang || '',
            g.ctuId ?? null,
            g.fileUrl || '',
            Boolean(g.hasFile || g.fileUrl),
            JSON.stringify(g)
          ]
        );
      }
    });
  }

  async upsertSuppliers(
    taxCode: string,
    rows: FdiSuiteSupplier[],
    replaceAll = false
  ): Promise<void> {
    const normalized = this.normalizeTaxCode(taxCode);
    if (!normalized || (!replaceAll && rows.length === 0)) return;
    const db = await this.ensureCompanyDb(normalized);
    await db.transaction(async (tx) => {
      if (replaceAll) {
        await tx.query('DELETE FROM etax.suppliers WHERE company_tax_code = $1;', [normalized]);
      }
      for (const s of rows) {
        if (!s.mst) continue;
        await tx.query(
          `INSERT INTO etax.suppliers (
            company_tax_code, mst, id, new_mst, name, international_name, short_name,
            address, status, status_checked, invoice_count, total_amount,
            created_at, updated_at, metadata_json, synced_at_utc
          ) VALUES (
            $1, $2, $3, $4, $5, $6, $7,
            $8, $9, $10, $11, $12,
            $13::timestamptz, $14::timestamptz, $15::jsonb, NOW()
          )
          ON CONFLICT (company_tax_code, mst) DO UPDATE SET
            id = COALESCE(NULLIF(EXCLUDED.id, ''), etax.suppliers.id),
            new_mst = EXCLUDED.new_mst,
            name = EXCLUDED.name,
            international_name = EXCLUDED.international_name,
            short_name = EXCLUDED.short_name,
            address = EXCLUDED.address,
            status = EXCLUDED.status,
            status_checked = EXCLUDED.status_checked,
            invoice_count = EXCLUDED.invoice_count,
            total_amount = EXCLUDED.total_amount,
            created_at = COALESCE(EXCLUDED.created_at, etax.suppliers.created_at),
            updated_at = EXCLUDED.updated_at,
            metadata_json = EXCLUDED.metadata_json,
            synced_at_utc = NOW();`,
          [
            normalized,
            s.mst.trim(),
            s.id || `${normalized}:${s.mst.trim()}`,
            s.newMst || '',
            s.name || '',
            s.internationalName || '',
            s.shortName || '',
            s.address || '',
            s.status || '',
            Boolean(s.statusChecked),
            Number(s.invoiceCount ?? 0),
            Number(s.totalAmount ?? 0),
            s.createdAt || null,
            s.updatedAt || null,
            JSON.stringify(s)
          ]
        );
      }
    });
  }

  async upsertSyncHistories(
    taxCode: string,
    rows: FdiSuiteHistory[],
    replaceAll = false
  ): Promise<void> {
    const normalized = this.normalizeTaxCode(taxCode);
    if (!normalized || (!replaceAll && rows.length === 0)) return;
    const db = await this.ensureCompanyDb(normalized);
    await db.transaction(async (tx) => {
      if (replaceAll) {
        await tx.query('DELETE FROM etax.sync_histories WHERE company_tax_code = $1;', [normalized]);
      }
      for (const h of rows) {
        if (!h.id) continue;
        await tx.query(
          `INSERT INTO etax.sync_histories (
            id, company_tax_code, date_from, date_to, description,
            total_document, synced_document, status, document_type, sync_type,
            created_at, metadata_json, synced_at_utc
          ) VALUES (
            $1, $2, $3::timestamptz, $4::timestamptz, $5,
            $6, $7, $8, $9, $10,
            $11::timestamptz, $12::jsonb, NOW()
          )
          ON CONFLICT (id) DO UPDATE SET
            date_from = EXCLUDED.date_from,
            date_to = EXCLUDED.date_to,
            description = EXCLUDED.description,
            total_document = EXCLUDED.total_document,
            synced_document = EXCLUDED.synced_document,
            status = EXCLUDED.status,
            document_type = EXCLUDED.document_type,
            sync_type = EXCLUDED.sync_type,
            created_at = EXCLUDED.created_at,
            metadata_json = EXCLUDED.metadata_json,
            synced_at_utc = NOW();`,
          [
            h.id,
            normalized,
            h.dateFrom || null,
            h.dateTo || null,
            h.description || '',
            Number(h.totalDocument ?? 0),
            Number(h.syncedDocument ?? 0),
            h.status || 'COMPLETED',
            h.documentTye || 'PURCHASE_INVOICE',
            h.type || 'HDDT',
            h.createdAt || null,
            JSON.stringify(h)
          ]
        );
      }
    });
  }

  private buildInvoiceWhere(
    normalized: string,
    filter: FdiSuiteFilter,
    tableAlias = ''
  ): { whereClause: string; params: unknown[] } {
    const p = tableAlias ? `${tableAlias}.` : '';
    const conditions: string[] = [
      `${p}company_tax_code = $1`,
      `${p}direction = $2::etax.invoice_direction`
    ];
    const params: unknown[] = [normalized, filter.type === 'PURCHASE' ? 'PURCHASE' : 'SOLD'];

    if (filter.from) {
      params.push(filter.from);
      conditions.push(`COALESCE(${p}invoice_date, (${p}tdlap AT TIME ZONE 'UTC')::date) >= $${params.length}::date`);
    }
    if (filter.to) {
      params.push(filter.to);
      conditions.push(`COALESCE(${p}invoice_date, (${p}tdlap AT TIME ZONE 'UTC')::date) <= $${params.length}::date`);
    }
    if (filter.partnerTaxCode?.trim()) {
      params.push(`%${filter.partnerTaxCode.trim()}%`);
      conditions.push(`${p}counterparty_tax_code ILIKE $${params.length}`);
    }
    if (filter.buyerCccd?.trim()) {
      params.push(`%${filter.buyerCccd.trim()}%`);
      conditions.push(`${p}buyer_cccd ILIKE $${params.length}`);
    }
    if (filter.invoiceState?.toString().trim()) {
      const st = Number(filter.invoiceState);
      if (!Number.isNaN(st)) {
        params.push(st);
        conditions.push(`${p}tthai = $${params.length}`);
      }
    }
    if (filter.processingStatus?.toString().trim()) {
      const ps = Number(filter.processingStatus);
      if (!Number.isNaN(ps)) {
        params.push(ps);
        conditions.push(`${p}ttxly = $${params.length}`);
      }
    }
    if (filter.templateCode?.toString().trim()) {
      params.push(String(filter.templateCode).trim());
      conditions.push(`${p}khmshdon = $${params.length}`);
    }
    if (filter.symbol?.trim()) {
      params.push(`%${filter.symbol.trim()}%`);
      conditions.push(`${p}khhdon ILIKE $${params.length}`);
    }
    if (filter.invoiceNumber?.toString().trim()) {
      const num = Number(String(filter.invoiceNumber).trim());
      if (!Number.isNaN(num)) {
        params.push(num);
        conditions.push(`${p}shdon = $${params.length}`);
      }
    }
    if (filter.onlyAuthorized) {
      conditions.push(`${p}tchat = 2`);
    }

    return { whereClause: conditions.join(' AND '), params };
  }

  async queryInvoices(
    taxCode: string,
    filter: FdiSuiteFilter
  ): Promise<{
    items: FdiSuiteInvoice[];
    total: number;
    totalPreTax: number;
    totalTax: number;
    totalAmount: number;
  }> {
    const normalized = this.normalizeTaxCode(taxCode);
    const db = await this.ensureCompanyDb(normalized);
    const { whereClause, params } = this.buildInvoiceWhere(normalized, filter);
    const orderClause = this.resolveOrderClause(filter.sortBy, filter.sortDir);

    const summaryRes = await db.query<{
      total: number;
      pre_tax: number;
      tax: number;
      amount: number;
    }>(
      `SELECT
        COUNT(*)::int AS total,
        COALESCE(SUM(amount_before_tax), 0)::float8 AS pre_tax,
        COALESCE(SUM(tax_amount), 0)::float8 AS tax,
        COALESCE(SUM(total_amount), 0)::float8 AS amount
       FROM etax.invoices
       WHERE ${whereClause};`,
      params
    );

    const limit = Math.max(1, Math.min(500, Number(filter.limit) || 100));
    const offset = Math.max(0, Number(filter.offset) || 0);
    const pageParams = [...params, limit, offset];

    const rowsRes = await db.query<{ metadata_json: FdiSuiteInvoice }>(
      `SELECT metadata_json
       FROM etax.invoices
       WHERE ${whereClause}
       ORDER BY ${orderClause}
       LIMIT $${pageParams.length - 1} OFFSET $${pageParams.length};`,
      pageParams
    );

    const summary = summaryRes.rows[0];
    return {
      items: rowsRes.rows.map((r) => r.metadata_json),
      total: Number(summary?.total ?? 0),
      totalPreTax: Number(summary?.pre_tax ?? 0),
      totalTax: Number(summary?.tax ?? 0),
      totalAmount: Number(summary?.amount ?? 0)
    };
  }

  async queryFlatLines(
    taxCode: string,
    filter: FdiSuiteFilter
  ): Promise<PgliteFlatLineRow[]> {
    const normalized = this.normalizeTaxCode(taxCode);
    const db = await this.ensureCompanyDb(normalized);
    const { whereClause, params } = this.buildInvoiceWhere(normalized, filter, 'i');

    const res = await db.query<{
      line_id: string;
      invoice_id: string;
      direction: string;
      khmshdon: string;
      khhdon: string;
      shdon: number;
      tdlap: string;
      partner_tax_code: string;
      partner_name: string;
      line_number: number;
      tchat: number;
      item_code: string;
      item_name: string;
      unit_name: string;
      quantity: number;
      unit_price: number;
      discount_rate: number;
      discount_amount: number;
      line_amount: number;
      vat_rate_text: string;
      vat_rate_num: number | null;
      vat_amount: number;
    }>(
      `SELECT
        l.line_id,
        l.invoice_id,
        i.direction::text AS direction,
        i.khmshdon,
        i.khhdon,
        i.shdon,
        i.tdlap::text AS tdlap,
        i.counterparty_tax_code AS partner_tax_code,
        i.counterparty_name AS partner_name,
        l.line_number,
        l.tchat,
        l.item_code,
        l.item_name,
        l.unit_name,
        l.quantity::float8 AS quantity,
        l.unit_price::float8 AS unit_price,
        l.discount_rate::float8 AS discount_rate,
        l.discount_amount::float8 AS discount_amount,
        l.line_amount::float8 AS line_amount,
        l.vat_rate_text,
        l.vat_rate_num::float8 AS vat_rate_num,
        l.vat_amount::float8 AS vat_amount
       FROM etax.invoice_items l
       INNER JOIN etax.invoices i
         ON i.id = l.invoice_id AND i.company_tax_code = l.company_tax_code
       WHERE ${whereClause}
       ORDER BY i.tdlap DESC, i.shdon DESC, l.line_number ASC
       LIMIT 5000;`,
      params
    );

    return res.rows.map((r) => ({
      id: r.line_id,
      invoiceId: r.invoice_id,
      invoiceType: r.direction,
      khmshdon: Number(r.khmshdon || 1),
      khhdon: r.khhdon,
      shdon: Number(r.shdon || 0),
      tdlap: r.tdlap,
      partnerTaxCode: r.partner_tax_code,
      partnerName: r.partner_name,
      stt: Number(r.line_number || 1),
      tchat: Number(r.tchat ?? 1),
      mhhdvu: r.item_code,
      ten: r.item_name,
      dvtinh: r.unit_name,
      sluong: Number(r.quantity || 0),
      dgia: Number(r.unit_price || 0),
      tlckhau: Number(r.discount_rate || 0),
      stckhau: Number(r.discount_amount || 0),
      thtien: Number(r.line_amount || 0),
      ltsuat: r.vat_rate_text,
      tsuat: r.vat_rate_num ?? undefined,
      tthue: Number(r.vat_amount || 0)
    }));
  }

  async queryTaxDeclarations(
    taxCode: string,
    query: { from?: string; to?: string; source?: string }
  ): Promise<PgliteTaxDeclarationRow[]> {
    const normalized = this.normalizeTaxCode(taxCode);
    const db = await this.ensureCompanyDb(normalized);
    const conditions = ['company_tax_code = $1'];
    const params: unknown[] = [normalized];

    if (query.source && query.source.toUpperCase() !== 'ALL') {
      const normSrc =
        query.source.toUpperCase().includes('TDT') || query.source.toUpperCase() === 'THUE_DIEN_TU'
          ? 'THUE_DIEN_TU'
          : 'DICH_VU_CONG';
      params.push(normSrc);
      conditions.push(`source = $${params.length}`);
    }
    if (query.from) {
      params.push(query.from);
      conditions.push(`filing_date >= $${params.length}::date`);
    }
    if (query.to) {
      params.push(query.to);
      conditions.push(`filing_date <= $${params.length}::date`);
    }

    const res = await db.query<{ metadata_json: PgliteTaxDeclarationRow }>(
      `SELECT metadata_json
       FROM etax.tax_declarations
       WHERE ${conditions.join(' AND ')}
       ORDER BY ngay_nop DESC NULLS LAST, id DESC;`,
      params
    );

    return res.rows.map((r) => this.normalizeDeclarationRow(r.metadata_json));
  }

  async queryPaymentVouchers(
    taxCode: string,
    query: { from?: string; to?: string }
  ): Promise<PglitePaymentVoucherRow[]> {
    const normalized = this.normalizeTaxCode(taxCode);
    const db = await this.ensureCompanyDb(normalized);
    const conditions = ['company_tax_code = $1'];
    const params: unknown[] = [normalized];

    if (query.from) {
      params.push(query.from);
      conditions.push(`voucher_date >= $${params.length}::date`);
    }
    if (query.to) {
      params.push(query.to);
      conditions.push(`voucher_date <= $${params.length}::date`);
    }

    const res = await db.query<{ metadata_json: PglitePaymentVoucherRow }>(
      `SELECT metadata_json
       FROM etax.payment_vouchers
       WHERE ${conditions.join(' AND ')}
       ORDER BY ngay_lap_gnt DESC NULLS LAST, id DESC;`,
      params
    );

    return res.rows.map((r) => r.metadata_json);
  }

  async querySuppliers(taxCode: string, search?: string): Promise<FdiSuiteSupplier[]> {
    const normalized = this.normalizeTaxCode(taxCode);
    const db = await this.ensureCompanyDb(normalized);
    const conditions = ['company_tax_code = $1'];
    const params: unknown[] = [normalized];

    if (search?.trim()) {
      params.push(`%${search.trim()}%`);
      conditions.push(
        `(mst ILIKE $${params.length} OR new_mst ILIKE $${params.length} OR name ILIKE $${params.length} OR short_name ILIKE $${params.length})`
      );
    }

    const res = await db.query<{ metadata_json: FdiSuiteSupplier }>(
      `SELECT metadata_json
       FROM etax.suppliers
       WHERE ${conditions.join(' AND ')}
       ORDER BY invoice_count DESC, total_amount DESC, mst ASC;`,
      params
    );

    return res.rows.map((r) => r.metadata_json);
  }

  async querySyncHistories(taxCode: string, syncType?: 'HDDT' | 'TDT'): Promise<FdiSuiteHistory[]> {
    const normalized = this.normalizeTaxCode(taxCode);
    const db = await this.ensureCompanyDb(normalized);
    const conditions = ['company_tax_code = $1'];
    const params: unknown[] = [normalized];
    if (syncType) {
      params.push(syncType);
      conditions.push(`sync_type = $${params.length}`);
    }

    const res = await db.query<{ metadata_json: FdiSuiteHistory }>(
      `SELECT metadata_json
       FROM etax.sync_histories
       WHERE ${conditions.join(' AND ')}
       ORDER BY created_at DESC NULLS LAST, id DESC;`,
      params
    );
    return res.rows.map((r) => r.metadata_json);
  }

  async getSchemaInventory(taxCode: string): Promise<Array<{ schemaName: string; tableName: string }>> {
    const normalized = this.normalizeTaxCode(taxCode);
    const db = await this.ensureCompanyDb(normalized);
    const res = await db.query<{ table_schema: string; table_name: string }>(
      `SELECT table_schema, table_name
       FROM information_schema.tables
       WHERE table_type = 'BASE TABLE'
         AND table_schema NOT IN ('pg_catalog', 'information_schema')
       ORDER BY table_schema ASC, table_name ASC;`
    );
    return res.rows.map((r) => ({ schemaName: r.table_schema, tableName: r.table_name }));
  }

  async refreshStats(taxCode: string): Promise<PgliteCompanyStats | null> {
    const normalized = this.normalizeTaxCode(taxCode);
    if (!normalized) {
      this.stats.set(null);
      return null;
    }

    const db = await this.ensureCompanyDb(normalized);
    const [countRes, verRes, catalogRes] = await Promise.all([
      db.query<{
        inv_cnt: number;
        line_cnt: number;
        tk_cnt: number;
        tb_cnt: number;
        att_cnt: number;
        gnt_cnt: number;
        sup_cnt: number;
        hist_cnt: number;
        last_sync: string | null;
      }>(
        `SELECT
          (SELECT COUNT(*)::int FROM etax.invoices WHERE company_tax_code = $1) AS inv_cnt,
          (SELECT COUNT(*)::int FROM etax.invoice_items WHERE company_tax_code = $1) AS line_cnt,
          (SELECT COUNT(*)::int FROM etax.tax_declarations WHERE company_tax_code = $1) AS tk_cnt,
          (SELECT COUNT(*)::int FROM etax.tax_notifications WHERE company_tax_code = $1) AS tb_cnt,
          (SELECT COUNT(*)::int FROM etax.tax_attachments WHERE company_tax_code = $1) AS att_cnt,
          (SELECT COUNT(*)::int FROM etax.payment_vouchers WHERE company_tax_code = $1) AS gnt_cnt,
          (SELECT COUNT(*)::int FROM etax.suppliers WHERE company_tax_code = $1) AS sup_cnt,
          (SELECT COUNT(*)::int FROM etax.sync_histories WHERE company_tax_code = $1) AS hist_cnt,
          (SELECT MAX(synced_at_utc)::text FROM etax.sync_watermarks WHERE company_tax_code = $1) AS last_sync;`,
        [normalized]
      ),
      db.query<{ ver: number }>(
        'SELECT COALESCE(MAX(version), 4)::int AS ver FROM public.schema_migrations;'
      ),
      db.query<{ schema_cnt: number; table_cnt: number; schemas_csv: string }>(
        `SELECT
          COUNT(DISTINCT table_schema)::int AS schema_cnt,
          COUNT(*)::int AS table_cnt,
          COALESCE(STRING_AGG(DISTINCT table_schema, ',' ORDER BY table_schema), '') AS schemas_csv
         FROM information_schema.tables
         WHERE table_type = 'BASE TABLE'
           AND table_schema IN ('core', 'etax', 'bank', 'amis', 'audit', 'cflow', 'portal');`
      )
    ]);

    const c = countRes.rows[0];
    const cat = catalogRes.rows[0];
    const result: PgliteCompanyStats = {
      taxCode: normalized,
      invoiceCount: Number(c?.inv_cnt ?? 0),
      lineCount: Number(c?.line_cnt ?? 0),
      declarationCount: Number(c?.tk_cnt ?? 0),
      notificationCount: Number(c?.tb_cnt ?? 0),
      attachmentCount: Number(c?.att_cnt ?? 0),
      paymentVoucherCount: Number(c?.gnt_cnt ?? 0),
      supplierCount: Number(c?.sup_cnt ?? 0),
      historyCount: Number(c?.hist_cnt ?? 0),
      schemaCount: Number(cat?.schema_cnt ?? 7),
      tableCount: Number(cat?.table_cnt ?? 29),
      activeSchemas: cat?.schemas_csv ? cat.schemas_csv.split(',').filter(Boolean) : [],
      schemaVersion: Number(verRes.rows[0]?.ver ?? 4),
      storageUri: this.storageUri(normalized),
      lastSyncedAtUtc: c?.last_sync ?? null
    };
    this.stats.set(result);
    return result;
  }

  async exportSnapshotBlob(taxCode: string): Promise<{ blob: Blob; fileName: string; rowCount: number }> {
    const normalized = this.normalizeTaxCode(taxCode);
    this.busy.set(true);
    try {
      const db = await this.ensureCompanyDb(normalized);
      const [invRes, tkRes, gntRes, supRes, histRes] = await Promise.all([
        db.query<{ metadata_json: FdiSuiteInvoice }>(
          'SELECT metadata_json FROM etax.invoices WHERE company_tax_code = $1 ORDER BY tdlap DESC, shdon DESC;',
          [normalized]
        ),
        db.query<{ metadata_json: PgliteTaxDeclarationRow }>(
          'SELECT metadata_json FROM etax.tax_declarations WHERE company_tax_code = $1 ORDER BY ngay_nop DESC;',
          [normalized]
        ),
        db.query<{ metadata_json: PglitePaymentVoucherRow }>(
          'SELECT metadata_json FROM etax.payment_vouchers WHERE company_tax_code = $1 ORDER BY ngay_lap_gnt DESC;',
          [normalized]
        ),
        db.query<{ metadata_json: FdiSuiteSupplier }>(
          'SELECT metadata_json FROM etax.suppliers WHERE company_tax_code = $1 ORDER BY mst ASC;',
          [normalized]
        ),
        db.query<{ metadata_json: FdiSuiteHistory }>(
          'SELECT metadata_json FROM etax.sync_histories WHERE company_tax_code = $1 ORDER BY created_at DESC;',
          [normalized]
        )
      ]);

      const invoices = invRes.rows.map((r) => r.metadata_json);
      const declarations = tkRes.rows.map((r) => r.metadata_json);
      const vouchers = gntRes.rows.map((r) => r.metadata_json);
      const suppliers = supRes.rows.map((r) => r.metadata_json);
      const histories = histRes.rows.map((r) => r.metadata_json);
      const totalCount =
        invoices.length + declarations.length + vouchers.length + suppliers.length + histories.length;
      const schemaVer = this.dbAppliedVersion.get(normalized) ?? 4;

      const envelope: ETaxSnapshotEnvelope = {
        envelopeVersion: 3,
        minSchemaVersion: schemaVer,
        moduleId: 'etax',
        companyTaxCode: normalized,
        createdAtUtc: new Date().toISOString(),
        rowCount: totalCount,
        rows: invoices,
        streams: {
          invoices: { operation: 'REPLACE_STREAM', rows: invoices },
          declarations: { operation: 'REPLACE_STREAM', rows: declarations },
          payment_vouchers: { operation: 'REPLACE_STREAM', rows: vouchers },
          suppliers: { operation: 'REPLACE_STREAM', rows: suppliers },
          sync_histories: { operation: 'REPLACE_STREAM', rows: histories }
        }
      };

      const jsonBytes = new TextEncoder().encode(JSON.stringify(envelope));
      let blob: Blob;
      let ext = 'json';
      if (typeof CompressionStream !== 'undefined') {
        const copy = new Uint8Array(jsonBytes.byteLength);
        copy.set(jsonBytes);
        const compressed = await new Response(
          new Blob([copy]).stream().pipeThrough(new CompressionStream('gzip'))
        ).blob();
        blob = new Blob([compressed], { type: 'application/gzip' });
        ext = 'json.gz';
      } else {
        blob = new Blob([jsonBytes], { type: 'application/json;charset=utf-8' });
      }

      const stamp = new Date().toISOString().slice(0, 10);
      return {
        blob,
        fileName: `ETax_PGlite_${normalized}_${stamp}.${ext}`,
        rowCount: totalCount
      };
    } finally {
      this.busy.set(false);
    }
  }

  async importSnapshotBlob(taxCode: string, file: File): Promise<{ importedCount: number }> {
    const normalized = this.normalizeTaxCode(taxCode);
    this.busy.set(true);
    try {
      let jsonText: string;
      if (file.name.toLowerCase().endsWith('.gz') && typeof DecompressionStream !== 'undefined') {
        jsonText = await new Response(
          file.stream().pipeThrough(new DecompressionStream('gzip'))
        ).text();
      } else {
        jsonText = await file.text();
      }

      const parsed = JSON.parse(jsonText) as Partial<ETaxSnapshotEnvelope>;
      if (
        parsed.companyTaxCode &&
        this.normalizeTaxCode(parsed.companyTaxCode) !== normalized
      ) {
        throw new Error(
          `Gói dữ liệu thuộc MST ${parsed.companyTaxCode}, không khớp công ty hiện tại (${normalized}).`
        );
      }

      const importedCount = await this.applyParsedEnvelope(normalized, parsed, 0);
      this.invalidateSyncCheck(normalized);
      return { importedCount };
    } finally {
      this.busy.set(false);
    }
  }

  async importCompressedBase64(
    taxCode: string,
    base64: string,
    expectedSha256?: string,
    sequenceNumber = 0
  ): Promise<{ importedCount: number }> {
    const normalized = this.normalizeTaxCode(taxCode);
    if (!normalized || !base64) return { importedCount: 0 };

    const binary = atob(base64);
    const bytes = new Uint8Array(binary.length);
    for (let i = 0; i < binary.length; i++) {
      bytes[i] = binary.charCodeAt(i);
    }

    if (expectedSha256) {
      await this.verifyPayloadSha256(bytes, expectedSha256);
    }

    let jsonText: string;
    if (typeof DecompressionStream !== 'undefined') {
      jsonText = await new Response(
        new Blob([bytes]).stream().pipeThrough(new DecompressionStream('gzip'))
      ).text();
    } else {
      jsonText = new TextDecoder().decode(bytes);
    }

    const parsed = JSON.parse(jsonText) as Partial<ETaxSnapshotEnvelope>;
    const importedCount = await this.applyParsedEnvelope(
      normalized,
      parsed,
      sequenceNumber || Number(parsed.latestSequence ?? 0)
    );
    return { importedCount };
  }

  private async applyParsedEnvelope(
    normalized: string,
    parsed: Partial<ETaxSnapshotEnvelope>,
    sequenceNumber: number
  ): Promise<number> {
    if (parsed.companyTaxCode && this.normalizeTaxCode(parsed.companyTaxCode) !== normalized) {
      throw new Error('Gói dữ liệu không thuộc mã số thuế đang mở.');
    }
    const db = await this.ensureCompanyDb(normalized, Number(parsed.minSchemaVersion ?? 0));
    let totalImported = 0;

    if (parsed.streams && typeof parsed.streams === 'object') {
      const streamOrder: Record<string, number> = {
        bank_accounts: 10,
        bank_statements: 11,
        bank_transactions: 12
      };
      const orderedEntries = Object.entries(parsed.streams).sort(
        ([a], [b]) => (streamOrder[a.toLowerCase()] ?? 0) - (streamOrder[b.toLowerCase()] ?? 0)
      );
      for (const [rawKey, payload] of orderedEntries) {
        if (!payload || !Array.isArray(payload.rows)) continue;
        const key = rawKey.toLowerCase() as ETaxStreamKey;
        const replace = (payload.operation || 'REPLACE_STREAM') === 'REPLACE_STREAM';
        await this.applyStreamRows(normalized, key, payload.rows, replace);
        totalImported += payload.rows.length;
        if (payload.revision) {
          const actualCounts = await this.readActualTableCounts(db, normalized);
          await this.writeWatermark(
            db,
            normalized,
            key,
            payload.revision,
            sequenceNumber,
            (actualCounts as Record<string, number>)[key] ?? payload.rows.length
          );
        }
      }
      await this.refreshStats(normalized);
      return totalImported;
    }

    if (!Array.isArray(parsed.rows)) {
      throw new Error('Tệp gói đồng bộ không hợp lệ (thiếu danh sách rows hoặc streams).');
    }

    const streamKey = ((parsed.streamKey as string) || 'invoices').toLowerCase() as ETaxStreamKey;
    const replace = parsed.operation === 'REPLACE_STREAM';
    await this.applyStreamRows(normalized, streamKey, parsed.rows, replace);
    totalImported = parsed.rows.length;

    if (parsed.revision) {
      const actualCounts = await this.readActualTableCounts(db, normalized);
      await this.writeWatermark(
        db,
        normalized,
        streamKey,
        parsed.revision,
        sequenceNumber,
        actualCounts[streamKey] ?? parsed.rows.length
      );
    }

    await this.refreshStats(normalized);
    return totalImported;
  }

  private async applyStreamRows(
    normalized: string,
    streamKey: ETaxStreamKey,
    rows: unknown[],
    replaceAll: boolean
  ): Promise<void> {
    switch (streamKey) {
      case 'invoices':
        await this.upsertInvoices(normalized, rows as FdiSuiteInvoice[], replaceAll);
        break;
      case 'declarations':
        await this.upsertTaxDeclarations(normalized, rows as PgliteTaxDeclarationRow[], replaceAll);
        break;
      case 'payment_vouchers':
        await this.upsertPaymentVouchers(normalized, rows as PglitePaymentVoucherRow[], replaceAll);
        break;
      case 'suppliers':
        await this.upsertSuppliers(normalized, rows as FdiSuiteSupplier[], replaceAll);
        break;
      case 'sync_histories':
        await this.upsertSyncHistories(normalized, rows as FdiSuiteHistory[], replaceAll);
        break;
      case 'bank_accounts':
        await this.upsertBankAccounts(normalized, rows as Record<string, any>[], replaceAll);
        break;
      case 'bank_statements':
        await this.upsertBankStatements(normalized, rows as Record<string, any>[], replaceAll);
        break;
      case 'bank_transactions':
        await this.upsertBankTransactions(normalized, rows as Record<string, any>[], replaceAll);
        break;
      case 'cflow_contracts':
        await this.upsertContracts(normalized, rows as Record<string, any>[], replaceAll);
        break;
      case 'cflow_milestones':
        await this.upsertContractMilestones(normalized, rows as Record<string, any>[], replaceAll);
        break;
    }
  }

  /**
   * Kiểm tra phiên bản gói đồng bộ trên Kho Google Drive; nếu phát hiện SHA-256 mới hơn
   * so với watermark cục bộ -> tự động kéo về và cập nhật vào PGlite trình duyệt.
   */
  async checkAndSyncBankFromDrive(
    taxCode: string,
    forceRefresh = false
  ): Promise<{ synced: boolean; importedCount: number; meta: DrivePgliteSnapshotMeta | null; localSha: string | null }> {
    const normalized = this.normalizeTaxCode(taxCode);
    if (!normalized || !this.canAccessDriveSnapshot(normalized)) {
      return { synced: false, importedCount: 0, meta: null, localSha: null };
    }
    const db = await this.ensureCompanyDb(normalized);
    let meta: DrivePgliteSnapshotMeta;
    try {
      meta = await firstValueFrom(
        this.http.get<DrivePgliteSnapshotMeta>(`${this.driveBaseUrl(normalized)}/pglite-snapshot/meta`, {
          params: forceRefresh ? { refresh: 'true' } : undefined
        })
      );
      this.driveSyncMeta.set(meta);
    } catch {
      return { synced: false, importedCount: 0, meta: null, localSha: null };
    }

    const driveWm = await this.readDriveSnapshotWatermark(db, normalized);
    const localSha = (driveWm?.revision || '').trim().toLowerCase() || null;
    const driveSha = (meta.sha256 || '').trim().toLowerCase();

    if (meta.available && driveSha && (forceRefresh || driveSha !== localSha)) {
      const pulled = await this.pullCompanySnapshotFromDrive(normalized, driveSha);
      if (pulled.importedCount > 0) {
        this.driveSyncNotice.set(`Đã đồng bộ phiên bản dữ liệu mới nhất từ Kho Drive (${pulled.importedCount} bản ghi).`);
      }
      return { synced: true, importedCount: pulled.importedCount, meta, localSha: pulled.sha256 || driveSha };
    }

    return { synced: false, importedCount: 0, meta, localSha };
  }

  private async ensureBankTables(db: PGlite): Promise<void> {
    await db.exec(`
      CREATE SCHEMA IF NOT EXISTS bank;
      CREATE TABLE IF NOT EXISTS bank.bank_accounts (
        id TEXT PRIMARY KEY,
        company_tax_code TEXT NOT NULL,
        bank_code TEXT NOT NULL DEFAULT '',
        bank_name TEXT NOT NULL DEFAULT '',
        account_number TEXT NOT NULL,
        account_holder TEXT NOT NULL DEFAULT '',
        currency_code TEXT NOT NULL DEFAULT 'VND',
        gl_account_code TEXT NOT NULL DEFAULT '1121',
        is_active BOOLEAN NOT NULL DEFAULT TRUE,
        extra_json JSONB NOT NULL DEFAULT '{}'::jsonb,
        source_type TEXT NOT NULL DEFAULT 'IMPORT',
        created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
        updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
      );
      CREATE TABLE IF NOT EXISTS bank.bank_statements (
        id TEXT PRIMARY KEY,
        company_tax_code TEXT NOT NULL,
        bank_account_id TEXT,
        bank_code TEXT NOT NULL DEFAULT '',
        account_number TEXT NOT NULL DEFAULT '',
        period_from DATE,
        period_to DATE,
        opening_balance NUMERIC(18, 2) NOT NULL DEFAULT 0,
        closing_balance NUMERIC(18, 2) NOT NULL DEFAULT 0,
        total_debit NUMERIC(18, 2) NOT NULL DEFAULT 0,
        total_credit NUMERIC(18, 2) NOT NULL DEFAULT 0,
        tx_count INTEGER NOT NULL DEFAULT 0,
        file_name TEXT NOT NULL DEFAULT '',
        drive_file_id TEXT,
        extra_json JSONB NOT NULL DEFAULT '{}'::jsonb,
        source_type TEXT NOT NULL DEFAULT 'EXCEL_IMPORT',
        created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
        updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
      );
      CREATE TABLE IF NOT EXISTS bank.bank_transactions (
        id TEXT PRIMARY KEY,
        statement_id TEXT NOT NULL REFERENCES bank.bank_statements(id) ON DELETE CASCADE,
        company_tax_code TEXT NOT NULL,
        account_number TEXT NOT NULL DEFAULT '',
        tx_date TIMESTAMPTZ NOT NULL,
        value_date DATE,
        ref_no TEXT NOT NULL DEFAULT '',
        debit_amount NUMERIC(18, 2) NOT NULL DEFAULT 0,
        credit_amount NUMERIC(18, 2) NOT NULL DEFAULT 0,
        running_balance NUMERIC(18, 2),
        currency_code TEXT NOT NULL DEFAULT 'VND',
        description TEXT NOT NULL DEFAULT '',
        counterparty_name TEXT NOT NULL DEFAULT '',
        counterparty_account TEXT NOT NULL DEFAULT '',
        counterparty_bank TEXT NOT NULL DEFAULT '',
        counterparty_tax_code TEXT NOT NULL DEFAULT '',
        matched_status TEXT NOT NULL DEFAULT 'UNMATCHED',
        debit_gl_account TEXT NOT NULL DEFAULT '',
        credit_gl_account TEXT NOT NULL DEFAULT '',
        extra_json JSONB NOT NULL DEFAULT '{}'::jsonb,
        source_type TEXT NOT NULL DEFAULT 'EXCEL_IMPORT',
        created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
        updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
      );
    `);
  }

  private async upsertBankAccounts(normalized: string, rows: Record<string, any>[], replaceAll: boolean): Promise<void> {
    const db = await this.ensureCompanyDb(normalized);
    await this.ensureBankTables(db);
    if (replaceAll) {
      await db.query(`DELETE FROM bank.bank_accounts WHERE company_tax_code = $1`, [normalized]);
    }
    for (const r of rows) {
      await db.query(
        `INSERT INTO bank.bank_accounts
          (id, company_tax_code, bank_code, bank_name, account_number, account_holder, currency_code, gl_account_code, is_active, extra_json, source_type, created_at, updated_at)
         VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10::jsonb,$11,$12,$13)
         ON CONFLICT (id) DO UPDATE SET
          bank_code = EXCLUDED.bank_code,
          bank_name = EXCLUDED.bank_name,
          account_holder = EXCLUDED.account_holder,
          currency_code = EXCLUDED.currency_code,
          gl_account_code = EXCLUDED.gl_account_code,
          extra_json = EXCLUDED.extra_json,
          updated_at = EXCLUDED.updated_at`,
        [
          r['id'],
          r['companyTaxCode'] || normalized,
          r['bankCode'] || '',
          r['bankName'] || '',
          r['accountNumber'] || '',
          r['accountHolder'] || '',
          r['currencyCode'] || 'VND',
          r['glAccountCode'] || '1121',
          r['isActive'] ?? true,
          typeof r['extraJson'] === 'string' ? r['extraJson'] : JSON.stringify(r['extraJson'] || {}),
          r['sourceType'] || 'EXCEL_IMPORT',
          r['createdAtUtc'] || new Date().toISOString(),
          r['updatedAtUtc'] || new Date().toISOString()
        ]
      );
    }
  }

  private async upsertBankStatements(normalized: string, rows: Record<string, any>[], replaceAll: boolean): Promise<void> {
    const db = await this.ensureCompanyDb(normalized);
    await this.ensureBankTables(db);
    if (replaceAll) {
      await db.query(`DELETE FROM bank.bank_statements WHERE company_tax_code = $1`, [normalized]);
    }
    for (const r of rows) {
      await db.query(
        `INSERT INTO bank.bank_statements
          (id, company_tax_code, bank_account_id, bank_code, account_number, period_from, period_to,
           opening_balance, closing_balance, total_debit, total_credit, tx_count, file_name, drive_file_id, extra_json, source_type, created_at, updated_at)
         VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15::jsonb,$16,$17,$18)
         ON CONFLICT (id) DO UPDATE SET
          opening_balance = EXCLUDED.opening_balance,
          closing_balance = EXCLUDED.closing_balance,
          total_debit = EXCLUDED.total_debit,
          total_credit = EXCLUDED.total_credit,
          tx_count = EXCLUDED.tx_count,
          file_name = EXCLUDED.file_name,
          drive_file_id = EXCLUDED.drive_file_id,
          extra_json = EXCLUDED.extra_json,
          updated_at = EXCLUDED.updated_at`,
        [
          r['id'],
          r['companyTaxCode'] || normalized,
          r['bankAccountId'] || null,
          r['bankCode'] || '',
          r['accountNumber'] || '',
          this.extractDateOnly(r['periodFrom']),
          this.extractDateOnly(r['periodTo']),
          Number(r['openingBalance'] ?? 0),
          Number(r['closingBalance'] ?? 0),
          Number(r['totalDebit'] ?? 0),
          Number(r['totalCredit'] ?? 0),
          Number(r['txCount'] ?? 0),
          r['fileName'] || '',
          r['driveFileId'] || null,
          typeof r['extraJson'] === 'string' ? r['extraJson'] : JSON.stringify(r['extraJson'] || {}),
          r['sourceType'] || 'EXCEL_IMPORT',
          r['createdAtUtc'] || new Date().toISOString(),
          r['updatedAtUtc'] || new Date().toISOString()
        ]
      );
    }
  }

  private async upsertBankTransactions(normalized: string, rows: Record<string, any>[], replaceAll: boolean): Promise<void> {
    const db = await this.ensureCompanyDb(normalized);
    await this.ensureBankTables(db);
    if (replaceAll) {
      await db.query(`DELETE FROM bank.bank_transactions WHERE company_tax_code = $1`, [normalized]);
    }
    for (const r of rows) {
      await db.query(
        `INSERT INTO bank.bank_transactions
          (id, statement_id, company_tax_code, account_number, tx_date, value_date, ref_no,
           debit_amount, credit_amount, running_balance, currency_code, description,
           counterparty_name, counterparty_account, counterparty_bank, counterparty_tax_code,
           matched_status, debit_gl_account, credit_gl_account, extra_json, source_type, created_at, updated_at)
         VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$16,$17,$18,$19,$20::jsonb,$21,$22,$23)
         ON CONFLICT (id) DO UPDATE SET
          debit_amount = EXCLUDED.debit_amount,
          credit_amount = EXCLUDED.credit_amount,
          running_balance = EXCLUDED.running_balance,
          description = EXCLUDED.description,
          counterparty_name = EXCLUDED.counterparty_name,
          matched_status = EXCLUDED.matched_status,
          updated_at = EXCLUDED.updated_at`,
        [
          r['id'],
          r['statementId'],
          r['companyTaxCode'] || normalized,
          r['accountNumber'] || '',
          r['txDate'] || new Date().toISOString(),
          this.extractDateOnly(r['valueDate']),
          r['refNo'] || '',
          Number(r['debitAmount'] ?? 0),
          Number(r['creditAmount'] ?? 0),
          r['runningBalance'] != null ? Number(r['runningBalance']) : null,
          r['currencyCode'] || 'VND',
          r['description'] || '',
          r['counterpartyName'] || '',
          r['counterpartyAccount'] || '',
          r['counterpartyBank'] || '',
          r['counterpartyTaxCode'] || '',
          r['matchedStatus'] || 'UNMATCHED',
          r['debitGlAccount'] || '',
          r['creditGlAccount'] || '',
          typeof r['extraJson'] === 'string' ? r['extraJson'] : JSON.stringify(r['extraJson'] || {}),
          r['sourceType'] || 'EXCEL_IMPORT',
          r['createdAtUtc'] || new Date().toISOString(),
          r['updatedAtUtc'] || new Date().toISOString()
        ]
      );
    }
  }

  private async ensureContractTables(db: PGlite): Promise<void> {
    await db.exec(`
      CREATE SCHEMA IF NOT EXISTS cflow;
      CREATE TABLE IF NOT EXISTS cflow.contracts (
        id TEXT PRIMARY KEY,
        company_tax_code TEXT NOT NULL,
        contract_no TEXT NOT NULL,
        contract_type TEXT NOT NULL DEFAULT 'SERVICE',
        counterparty_tax_code TEXT NOT NULL DEFAULT '',
        counterparty_name TEXT NOT NULL DEFAULT '',
        signed_date DATE,
        effective_from DATE,
        effective_to DATE,
        contract_value NUMERIC(18, 2) NOT NULL DEFAULT 0,
        currency_code TEXT NOT NULL DEFAULT 'VND',
        status TEXT NOT NULL DEFAULT 'ACTIVE',
        drive_file_id TEXT,
        extra_json JSONB NOT NULL DEFAULT '{}'::jsonb,
        source_type TEXT NOT NULL DEFAULT 'USER',
        created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
        updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
      );
      CREATE TABLE IF NOT EXISTS cflow.contract_milestones (
        id TEXT PRIMARY KEY,
        company_tax_code TEXT NOT NULL,
        contract_id TEXT NOT NULL,
        doc_type TEXT NOT NULL DEFAULT '',
        stage_name TEXT NOT NULL DEFAULT '',
        doc_date DATE,
        accepted_total NUMERIC(18, 2) NOT NULL DEFAULT 0,
        status TEXT NOT NULL DEFAULT '',
        drive_file_id TEXT,
        extra_json JSONB NOT NULL DEFAULT '{}'::jsonb,
        updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
      );
    `);
  }

  private async upsertContracts(normalized: string, rows: Record<string, any>[], replaceAll: boolean): Promise<void> {
    const db = await this.ensureCompanyDb(normalized);
    await this.ensureContractTables(db);
    if (replaceAll) await db.query(`DELETE FROM cflow.contracts WHERE company_tax_code = $1`, [normalized]);
    for (const r of rows) {
      await db.query(
        `INSERT INTO cflow.contracts
          (id, company_tax_code, contract_no, contract_type, counterparty_tax_code, counterparty_name, signed_date,
           contract_value, currency_code, status, drive_file_id, extra_json, source_type, created_at, updated_at)
         VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12::jsonb,'SERVER',$13,$14)
         ON CONFLICT (id) DO UPDATE SET
          contract_no = EXCLUDED.contract_no, contract_type = EXCLUDED.contract_type,
          counterparty_tax_code = EXCLUDED.counterparty_tax_code, counterparty_name = EXCLUDED.counterparty_name,
          signed_date = EXCLUDED.signed_date, contract_value = EXCLUDED.contract_value, status = EXCLUDED.status,
          drive_file_id = EXCLUDED.drive_file_id, extra_json = EXCLUDED.extra_json, updated_at = EXCLUDED.updated_at`,
        [
          r['id'], normalized, r['contractNo'] || '', r['contractType'] || '', r['partnerTaxCode'] || '', r['partnerName'] || '',
          this.extractDateOnly(r['contractDate']), Number(r['totalAmount'] ?? 0), r['currencyCode'] || 'VND', r['status'] || '',
          r['driveFileId'] || null, JSON.stringify(r),
          r['createdAtUtc'] || new Date().toISOString(), r['updatedAtUtc'] || new Date().toISOString()
        ]
      );
    }
  }

  private async upsertContractMilestones(normalized: string, rows: Record<string, any>[], replaceAll: boolean): Promise<void> {
    const db = await this.ensureCompanyDb(normalized);
    await this.ensureContractTables(db);
    if (replaceAll) await db.query(`DELETE FROM cflow.contract_milestones WHERE company_tax_code = $1`, [normalized]);
    for (const r of rows) {
      await db.query(
        `INSERT INTO cflow.contract_milestones
          (id, company_tax_code, contract_id, doc_type, stage_name, doc_date, accepted_total, status, drive_file_id, extra_json, updated_at)
         VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10::jsonb,$11)
         ON CONFLICT (id) DO UPDATE SET
          contract_id = EXCLUDED.contract_id, doc_type = EXCLUDED.doc_type, stage_name = EXCLUDED.stage_name,
          doc_date = EXCLUDED.doc_date, accepted_total = EXCLUDED.accepted_total, status = EXCLUDED.status,
          drive_file_id = EXCLUDED.drive_file_id, extra_json = EXCLUDED.extra_json, updated_at = EXCLUDED.updated_at`,
        [
          r['id'], normalized, r['contractId'] || '', r['docType'] || '', r['stageName'] || '', this.extractDateOnly(r['docDate']),
          Number(r['acceptedTotal'] ?? 0), r['status'] || '', r['driveFileId'] || null, JSON.stringify(r),
          r['updatedAtUtc'] || new Date().toISOString()
        ]
      );
    }
  }

  private normalizeDeclarationRow(raw: PgliteTaxDeclarationRow): PgliteTaxDeclarationRow {
    const src = (raw.source || 'DICH_VU_CONG').toUpperCase().includes('THUE_DIEN_TU')
      ? 'THUE_DIEN_TU'
      : 'DICH_VU_CONG';
    return {
      ...raw,
      source: src,
      notifications: raw.notifications ?? raw.thongBao ?? [],
      attachments: raw.attachments ?? raw.toKhaiAttachments ?? []
    };
  }

  private extractDateOnly(value?: string | null): string | null {
    if (!value) return null;
    const m = /^(\d{4}-\d{2}-\d{2})/.exec(String(value).trim());
    return m ? m[1] : null;
  }

  private async verifyPayloadSha256(bytes: Uint8Array, expectedSha256: string): Promise<void> {
    if (typeof crypto === 'undefined' || !crypto.subtle) return;
    const copy = new Uint8Array(bytes.byteLength);
    copy.set(bytes);
    const digest = await crypto.subtle.digest('SHA-256', copy);
    const actualHex = Array.from(new Uint8Array(digest))
      .map((b) => b.toString(16).padStart(2, '0'))
      .join('');
    if (actualHex.toLowerCase() !== expectedSha256.trim().toLowerCase()) {
      throw new Error('Mã băm SHA-256 của gói đồng bộ không khớp.');
    }
  }

  async clearCompanyDb(taxCode: string): Promise<void> {
    const normalized = this.normalizeTaxCode(taxCode);
    if (!normalized) return;
    const db = await this.ensureCompanyDb(normalized);
    await db.transaction(async (tx) => {
      await tx.query('DELETE FROM etax.invoice_items WHERE company_tax_code = $1;', [normalized]);
      await tx.query('DELETE FROM etax.invoices WHERE company_tax_code = $1;', [normalized]);
      await tx.query('DELETE FROM etax.invoice_relation_groups WHERE company_tax_code = $1;', [normalized]);
      await tx.query('DELETE FROM etax.tax_notifications WHERE company_tax_code = $1;', [normalized]);
      await tx.query('DELETE FROM etax.tax_attachments WHERE company_tax_code = $1;', [normalized]);
      await tx.query('DELETE FROM etax.tax_declarations WHERE company_tax_code = $1;', [normalized]);
      await tx.query('DELETE FROM etax.payment_vouchers WHERE company_tax_code = $1;', [normalized]);
      await tx.query('DELETE FROM etax.suppliers WHERE company_tax_code = $1;', [normalized]);
      await tx.query('DELETE FROM etax.sync_histories WHERE company_tax_code = $1;', [normalized]);
      await tx.query('DELETE FROM etax.sync_watermarks WHERE company_tax_code = $1;', [normalized]);
      if ((this.dbAppliedVersion.get(normalized) ?? 0) >= 4) {
        await tx.query('DELETE FROM core.sync_watermarks WHERE company_tax_code = $1;', [normalized]);
      }
    });
    this.invalidateSyncCheck(normalized);
    await this.refreshStats(normalized);
  }

  private resolveOrderClause(sortBy?: string, sortDir?: 'asc' | 'desc'): string {
    const dir = sortDir === 'asc' ? 'ASC' : 'DESC';
    switch ((sortBy || '').toLowerCase()) {
      case 'shdon':
        return `shdon ${dir}, id ASC`;
      case 'khhdon':
        return `khhdon ${dir}, id ASC`;
      case 'tdlap':
        return `tdlap ${dir}, shdon ${dir}, id ASC`;
      case 'partnertaxcode':
        return `counterparty_tax_code ${dir}, id ASC`;
      case 'tgtcthue':
        return `amount_before_tax ${dir}, id ASC`;
      case 'tgtthue':
        return `tax_amount ${dir}, id ASC`;
      case 'tgtttbso':
        return `total_amount ${dir}, id ASC`;
      case 'tthai':
        return `tthai ${dir}, id ASC`;
      default:
        return 'tdlap DESC, shdon DESC, id ASC';
    }
  }
}
