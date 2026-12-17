using AmisAssistant.Server.BuildingBlocks.Architecture;

namespace AmisAssistant.Server.Modules.FdiEInvoice.Manifest;

/// <summary>
/// Phân hệ mẫu số 01: etax (Hóa đơn điện tử & Kê khai Thuế).
/// Mọi phân hệ kế toán phát triển tiếp theo đều theo đúng khuôn mẫu IModuleDescriptor + IClientMigrationProvider.
/// </summary>
public sealed class ETaxModuleDescriptor : IModuleDescriptor, IClientMigrationProvider
{
    public const string Id = "etax";

    public string ModuleId => Id;
    public string DisplayName => "Hóa đơn điện tử & Thuế (eTax)";
    public string Version => "2.0.0";
    public int RequiredClientSchemaVersion => 1;

    public IReadOnlyList<string> Capabilities { get; } = new[]
    {
        "PURCHASE_REGULAR",
        "PURCHASE_SCO",
        "SOLD_REGULAR",
        "SOLD_SCO",
        "TAX_TO_KHAI_DVC",
        "TAX_TO_KHAI_TDT",
        "TAX_GIAY_NOP_TIEN",
        "SUPPLIER_RISK_AUDIT",
        "CLIENT_PGLITE_SYNC"
    };

    public IReadOnlyList<ClientSqlMigration> GetMigrations() => new[]
    {
        new ClientSqlMigration(
            Version: 1,
            ModuleId: Id,
            Name: "001_etax_pglite_init",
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
")
    };
}
