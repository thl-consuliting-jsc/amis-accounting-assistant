import { Injectable, inject, signal } from '@angular/core';
import type { PGlite } from '@electric-sql/pglite';
import type { FdiSuiteFilter, FdiSuiteInvoice } from '../../features/etax/etax-api.service';
import { ArchitectureSyncService, ClientSqlMigration } from '../architecture/architecture-sync.service';

export interface PgliteCompanyStats {
  taxCode: string;
  invoiceCount: number;
  schemaVersion: number;
  storageUri: string;
  lastSyncedAtUtc: string | null;
}

interface ETaxSnapshotEnvelope {
  envelopeVersion: number;
  minSchemaVersion: number;
  moduleId: 'etax';
  companyTaxCode: string;
  createdAtUtc: string;
  rowCount: number;
  rows: FdiSuiteInvoice[];
}

const FALLBACK_ETAX_MIGRATION_V1: ClientSqlMigration = {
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
};

@Injectable({ providedIn: 'root' })
export class PgliteVaultService {
  private readonly architectureSync = inject(ArchitectureSyncService);
  private readonly dbs = new Map<string, Promise<PGlite>>();

  readonly stats = signal<PgliteCompanyStats | null>(null);
  readonly busy = signal(false);
  readonly lastError = signal<string | null>(null);

  private normalizeTaxCode(taxCode: string): string {
    return (taxCode || '').trim().toUpperCase();
  }

  private storageUri(taxCode: string): string {
    return `idb://thl-etax-${this.normalizeTaxCode(taxCode)}`;
  }

  async ensureCompanyDb(taxCode: string): Promise<PGlite> {
    const normalized = this.normalizeTaxCode(taxCode);
    if (!normalized) {
      throw new Error('Thiếu mã số thuế để mở kho PGlite cục bộ.');
    }

    const existing = this.dbs.get(normalized);
    if (existing) {
      return existing;
    }

    const initPromise = this.openAndMigrate(normalized).catch((err) => {
      this.dbs.delete(normalized);
      throw err;
    });
    this.dbs.set(normalized, initPromise);
    return initPromise;
  }

  private async openAndMigrate(taxCode: string): Promise<PGlite> {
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
      fetch('assets/pglite/pglite.data').then((res) => {
        if (!res.ok) throw new Error(`Không tải được pglite.data (HTTP ${res.status}).`);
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

    const appliedRes = await db.query<{ version: number }>(
      'SELECT version FROM public.schema_migrations ORDER BY version ASC;'
    );
    const appliedVersions = new Set(appliedRes.rows.map((r) => Number(r.version)));

    const serverMigrations = this.architectureSync
      .pendingMigrations()
      .filter((m) => m.moduleId === 'etax');
    const migrations = serverMigrations.length > 0 ? serverMigrations : [FALLBACK_ETAX_MIGRATION_V1];

    for (const migration of migrations.sort((a, b) => a.version - b.version)) {
      if (appliedVersions.has(migration.version)) continue;
      await db.exec(migration.postgresSql);
      await db.query(
        'INSERT INTO public.schema_migrations (version, module_id, name) VALUES ($1, $2, $3) ON CONFLICT (version) DO NOTHING;',
        [migration.version, migration.moduleId, migration.name]
      );
    }

    return db;
  }

  async upsertInvoices(taxCode: string, invoices: FdiSuiteInvoice[]): Promise<void> {
    const normalized = this.normalizeTaxCode(taxCode);
    if (!normalized || invoices.length === 0) return;

    try {
      const db = await this.ensureCompanyDb(normalized);
      await db.transaction(async (tx) => {
        for (const inv of invoices) {
          const direction = inv.invoiceType === 'PURCHASE' ? 'PURCHASE' : 'SOLD';
          const counterpartyTaxCode =
            direction === 'PURCHASE' ? inv.nbmst || '' : inv.nmmst || '';
          const counterpartyName =
            direction === 'PURCHASE' ? inv.nbten || '' : inv.nmten || '';
          const tdlap = inv.tdlap || new Date().toISOString();

          await tx.query(
            `
            INSERT INTO etax.invoices (
              id, company_tax_code, direction, khmshdon, khhdon, shdon, tdlap,
              counterparty_tax_code, counterparty_name, amount_before_tax, tax_amount,
              total_amount, tthai, is_not_for_declaration, metadata_json, synced_at_utc
            ) VALUES (
              $1, $2, $3::etax.invoice_direction, $4, $5, $6, $7::timestamptz,
              $8, $9, $10, $11, $12, $13, $14, $15::jsonb, NOW()
            )
            ON CONFLICT (id) DO UPDATE SET
              direction = EXCLUDED.direction,
              khmshdon = EXCLUDED.khmshdon,
              khhdon = EXCLUDED.khhdon,
              shdon = EXCLUDED.shdon,
              tdlap = EXCLUDED.tdlap,
              counterparty_tax_code = EXCLUDED.counterparty_tax_code,
              counterparty_name = EXCLUDED.counterparty_name,
              amount_before_tax = EXCLUDED.amount_before_tax,
              tax_amount = EXCLUDED.tax_amount,
              total_amount = EXCLUDED.total_amount,
              tthai = EXCLUDED.tthai,
              is_not_for_declaration = EXCLUDED.is_not_for_declaration,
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
              tdlap,
              counterpartyTaxCode,
              counterpartyName,
              Number(inv.tgtcthue ?? 0),
              Number(inv.tgtthue ?? 0),
              Number(inv.tgtttbso ?? 0),
              Number(inv.tthai ?? 1),
              Boolean(inv.isNotForDeclaration),
              JSON.stringify(inv)
            ]
          );
        }
      });

      await this.refreshStats(normalized);
      this.lastError.set(null);
    } catch (err) {
      this.lastError.set(err instanceof Error ? err.message : 'Lỗi ghi dữ liệu vào PGlite cục bộ.');
    }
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

    const conditions: string[] = ['company_tax_code = $1', 'direction = $2::etax.invoice_direction'];
    const params: unknown[] = [normalized, filter.type === 'PURCHASE' ? 'PURCHASE' : 'SOLD'];

    if (filter.from) {
      params.push(`${filter.from}T00:00:00Z`);
      conditions.push(`tdlap >= $${params.length}::timestamptz`);
    }
    if (filter.to) {
      params.push(`${filter.to}T23:59:59.999Z`);
      conditions.push(`tdlap <= $${params.length}::timestamptz`);
    }
    if (filter.partnerTaxCode?.trim()) {
      params.push(`%${filter.partnerTaxCode.trim()}%`);
      conditions.push(`counterparty_tax_code ILIKE $${params.length}`);
    }
    if (filter.symbol?.trim()) {
      params.push(`%${filter.symbol.trim()}%`);
      conditions.push(`khhdon ILIKE $${params.length}`);
    }
    if (filter.invoiceNumber?.trim()) {
      const num = Number(filter.invoiceNumber.trim());
      if (!Number.isNaN(num)) {
        params.push(num);
        conditions.push(`shdon = $${params.length}`);
      }
    }

    const whereClause = conditions.join(' AND ');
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

  async refreshStats(taxCode: string): Promise<PgliteCompanyStats | null> {
    const normalized = this.normalizeTaxCode(taxCode);
    if (!normalized) {
      this.stats.set(null);
      return null;
    }

    const db = await this.ensureCompanyDb(normalized);
    const [countRes, verRes] = await Promise.all([
      db.query<{ cnt: number; last_sync: string | null }>(
        'SELECT COUNT(*)::int AS cnt, MAX(synced_at_utc)::text AS last_sync FROM etax.invoices WHERE company_tax_code = $1;',
        [normalized]
      ),
      db.query<{ ver: number }>(
        'SELECT COALESCE(MAX(version), 1)::int AS ver FROM public.schema_migrations;'
      )
    ]);

    const result: PgliteCompanyStats = {
      taxCode: normalized,
      invoiceCount: Number(countRes.rows[0]?.cnt ?? 0),
      schemaVersion: Number(verRes.rows[0]?.ver ?? 1),
      storageUri: this.storageUri(normalized),
      lastSyncedAtUtc: countRes.rows[0]?.last_sync ?? null
    };
    this.stats.set(result);
    return result;
  }

  async exportSnapshotBlob(taxCode: string): Promise<{ blob: Blob; fileName: string; rowCount: number }> {
    const normalized = this.normalizeTaxCode(taxCode);
    this.busy.set(true);
    try {
      const db = await this.ensureCompanyDb(normalized);
      const res = await db.query<{ metadata_json: FdiSuiteInvoice }>(
        'SELECT metadata_json FROM etax.invoices WHERE company_tax_code = $1 ORDER BY tdlap DESC, shdon DESC;',
        [normalized]
      );
      const rows = res.rows.map((r) => r.metadata_json);
      const envelope: ETaxSnapshotEnvelope = {
        envelopeVersion: 1,
        minSchemaVersion: 1,
        moduleId: 'etax',
        companyTaxCode: normalized,
        createdAtUtc: new Date().toISOString(),
        rowCount: rows.length,
        rows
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
        rowCount: rows.length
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
        const decompressed = await new Response(
          file.stream().pipeThrough(new DecompressionStream('gzip'))
        ).text();
        jsonText = decompressed;
      } else {
        jsonText = await file.text();
      }

      const parsed = JSON.parse(jsonText) as Partial<ETaxSnapshotEnvelope>;
      if (!Array.isArray(parsed.rows)) {
        throw new Error('Tệp gói đồng bộ không hợp lệ (thiếu danh sách rows).');
      }
      if (
        parsed.companyTaxCode &&
        this.normalizeTaxCode(parsed.companyTaxCode) !== normalized
      ) {
        throw new Error(
          `Gói dữ liệu thuộc MST ${parsed.companyTaxCode}, không khớp công ty hiện tại (${normalized}).`
        );
      }

      await this.upsertInvoices(normalized, parsed.rows);
      return { importedCount: parsed.rows.length };
    } finally {
      this.busy.set(false);
    }
  }

  async importCompressedBase64(taxCode: string, base64: string): Promise<{ importedCount: number }> {
    const normalized = this.normalizeTaxCode(taxCode);
    if (!normalized || !base64) return { importedCount: 0 };

    const binary = atob(base64);
    const bytes = new Uint8Array(binary.length);
    for (let i = 0; i < binary.length; i++) {
      bytes[i] = binary.charCodeAt(i);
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
    if (!Array.isArray(parsed.rows) || parsed.rows.length === 0) {
      return { importedCount: 0 };
    }

    await this.upsertInvoices(normalized, parsed.rows);
    return { importedCount: parsed.rows.length };
  }

  async clearCompanyDb(taxCode: string): Promise<void> {
    const normalized = this.normalizeTaxCode(taxCode);
    if (!normalized) return;
    const db = await this.ensureCompanyDb(normalized);
    await db.query('DELETE FROM etax.invoices WHERE company_tax_code = $1;', [normalized]);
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
