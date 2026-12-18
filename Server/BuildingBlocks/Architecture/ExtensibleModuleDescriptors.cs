namespace AmisAssistant.Server.BuildingBlocks.Architecture;

/// <summary>
/// Phân hệ nền tảng (core) & bộ khung đa phân hệ mở rộng theo ADR-001:
/// core, bank, amis, audit, cflow, portal.
/// Cung cấp Migration v4 để khởi tạo đầy đủ các schema và bảng mở rộng tại PGlite máy khách
/// khớp 1-1 với bản main(server) trên HUNG_DB4.
/// </summary>
public sealed class CorePlatformModuleDescriptor : IModuleDescriptor, IClientMigrationProvider
{
    public const string Id = "core";

    public string ModuleId => Id;
    public string DisplayName => "Nền tảng Hồ sơ công ty & Quản trị đa phân hệ (Core)";
    public string Version => "2.2.0";
    public int RequiredClientSchemaVersion => 4;

    public IReadOnlyList<string> Capabilities { get; } =
    [
        "COMPANY_PROFILE",
        "MODULE_STATE_REGISTRY",
        "UNIFIED_SYNC_WATERMARKS",
        "EXTENSIBLE_TASK_WORKSPACES",
        "LIVE_MASTER_SCHEMA_SYNC"
    ];

    public IReadOnlyList<ClientSqlMigration> GetMigrations() =>
    [
        new ClientSqlMigration(
            Version: 4,
            ModuleId: Id,
            Name: "004_multi_module_extensible_foundation",
            Description: "Khởi tạo đầy đủ 6 schema mở rộng (core, bank, amis, audit, cflow, portal) và các bảng nghiệp vụ chuẩn ADR-001 khớp với HUNG_DB4 main(server).",
            PostgresSql: @"
-- ============================================================================
-- 1. SCHEMA: core (Hồ sơ công ty, trạng thái phân hệ, watermark đa phân hệ & kho tác vụ)
-- ============================================================================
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

-- ============================================================================
-- 2. SCHEMA: bank (Sao kê ngân hàng & Đối chiếu dòng tiền)
-- ============================================================================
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

CREATE INDEX IF NOT EXISTS idx_bank_accounts_company
    ON bank.bank_accounts (company_tax_code, bank_code, account_number);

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

CREATE INDEX IF NOT EXISTS idx_bank_statements_company_period
    ON bank.bank_statements (company_tax_code, period_from DESC, account_number);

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

CREATE INDEX IF NOT EXISTS idx_bank_tx_company_date
    ON bank.bank_transactions (company_tax_code, tx_date DESC, account_number);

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

CREATE INDEX IF NOT EXISTS idx_bank_recon_company_target
    ON bank.reconciliations (company_tax_code, target_module, target_entity_id);

-- ============================================================================
-- 3. SCHEMA: amis (Danh mục đối tượng, Quy tắc định khoản & Chứng từ MISA AMIS)
-- ============================================================================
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

CREATE INDEX IF NOT EXISTS idx_amis_partners_company_mst
    ON amis.partner_mappings (company_tax_code, tax_code, partner_code);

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

CREATE INDEX IF NOT EXISTS idx_amis_rules_company_priority
    ON amis.accounting_rules (company_tax_code, is_active, priority ASC);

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

CREATE INDEX IF NOT EXISTS idx_amis_voucher_lines_company_date
    ON amis.voucher_lines (company_tax_code, accounting_date DESC, batch_id);

-- ============================================================================
-- 4. SCHEMA: audit (Kiểm soát rủi ro Thuế, Hóa đơn & Đối chiếu chéo)
-- ============================================================================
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

CREATE INDEX IF NOT EXISTS idx_audit_findings_company_status
    ON audit.risk_findings (company_tax_code, resolution_status, severity);

-- ============================================================================
-- 5. SCHEMA: cflow (Hợp đồng kinh tế & Dự kiến dòng tiền)
-- ============================================================================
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

CREATE INDEX IF NOT EXISTS idx_cflow_forecasts_company_date
    ON cflow.cash_forecasts (company_tax_code, expected_date ASC);

-- ============================================================================
-- 6. SCHEMA: portal (Cổng khách hàng & Yêu cầu bổ sung chứng từ)
-- ============================================================================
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
")
    ];
}

public sealed class BankModuleDescriptor : IModuleDescriptor
{
    public string ModuleId => "bank";
    public string DisplayName => "Sao kê Ngân hàng & Đối chiếu dòng tiền (Bank)";
    public string Version => "2.0.0";
    public int RequiredClientSchemaVersion => 4;
    public IReadOnlyList<string> Capabilities { get; } =
        ["BANK_ACCOUNTS", "EXCEL_STATEMENT_IMPORT", "TRANSACTION_LEDGER", "INVOICE_RECONCILIATION"];
}

public sealed class AmisModuleDescriptor : IModuleDescriptor
{
    public string ModuleId => "amis";
    public string DisplayName => "Quy tắc định khoản & Chứng từ MISA AMIS (AMIS)";
    public string Version => "2.0.0";
    public int RequiredClientSchemaVersion => 4;
    public IReadOnlyList<string> Capabilities { get; } =
        ["PARTNER_CATALOG", "ACCOUNTING_RULES", "VOUCHER_GENERATION", "AMIS_EXCEL_EXPORT"];
}

public sealed class AuditModuleDescriptor : IModuleDescriptor
{
    public string ModuleId => "audit";
    public string DisplayName => "Kiểm soát rủi ro Thuế & Hóa đơn (Audit)";
    public string Version => "2.0.0";
    public int RequiredClientSchemaVersion => 4;
    public IReadOnlyList<string> Capabilities { get; } =
        ["SUPPLIER_TAX_STATUS_RISK", "VAT_DECLARATION_CROSSCHECK", "DEDUCTIBILITY_AUDIT"];
}

public sealed class CashflowModuleDescriptor : IModuleDescriptor
{
    public string ModuleId => "cflow";
    public string DisplayName => "Hợp đồng & Dự kiến Thu Chi (Cashflow)";
    public string Version => "2.0.0";
    public int RequiredClientSchemaVersion => 4;
    public IReadOnlyList<string> Capabilities { get; } =
        ["CONTRACT_MANAGEMENT", "CASH_FLOW_FORECAST"];
}

public sealed class PortalModuleDescriptor : IModuleDescriptor
{
    public string ModuleId => "portal";
    public string DisplayName => "Cổng khách hàng & Trao đổi chứng từ (Portal)";
    public string Version => "2.0.0";
    public int RequiredClientSchemaVersion => 4;
    public IReadOnlyList<string> Capabilities { get; } =
        ["DOCUMENT_REQUESTS", "CLIENT_COLLABORATION_NOTES"];
}
