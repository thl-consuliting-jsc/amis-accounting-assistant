using System.Text.Json;
using AmisAssistant.Server.Modules.CFlow.Contracts;
using AmisAssistant.Server.Modules.CFlow.Domain;
using Npgsql;

namespace AmisAssistant.Server.Modules.CFlow.Infrastructure;

/// <summary>
/// Lưu trữ 6 bảng lõi của phân hệ Hợp đồng &amp; Công trình (schema cflow.* trên PostgreSQL):
/// projects, project_aliases, contracts, contract_milestones, document_project_links, ai_training_samples.
/// </summary>
public sealed class PostgresCFlowRepository(string connectionString) : ICFlowRepository
{
    public async Task RunBatchAsync(Func<ICFlowRepository,Task> action, CancellationToken ct)
    {
        await EnsureSchemaAsync(ct);
        if (!new NpgsqlConnectionStringBuilder(connectionString).Enlist)
            throw new ArgumentException("Cấu hình PostgreSQL chưa bật giao dịch theo lô.");
        using var scope = new System.Transactions.TransactionScope(
            System.Transactions.TransactionScopeOption.Required,
            System.Transactions.TransactionScopeAsyncFlowOption.Enabled);
        await action(this);
        scope.Complete();
    }

    private volatile bool _schemaReady;
    private readonly SemaphoreSlim _schemaLock = new(1, 1);

    public string BackendName => "POSTGRES";

    public async Task EnsureSchemaAsync(CancellationToken ct = default)
    {
        if (_schemaReady) return;
        await _schemaLock.WaitAsync(ct);
        try
        {
            if (_schemaReady) return;
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE SCHEMA IF NOT EXISTS cflow;

                CREATE TABLE IF NOT EXISTS cflow.projects (
                    company_tax_code TEXT NOT NULL,
                    project_code TEXT NOT NULL,
                    project_name TEXT NOT NULL DEFAULT '',
                    customer_tax_code TEXT NOT NULL DEFAULT '',
                    customer_name TEXT NOT NULL DEFAULT '',
                    site_address TEXT NOT NULL DEFAULT '',
                    year INTEGER NOT NULL DEFAULT 2026,
                    status TEXT NOT NULL DEFAULT 'dang thi cong',
                    opening_wip_154 NUMERIC(18, 2) NOT NULL DEFAULT 0,
                    notes TEXT NOT NULL DEFAULT '',
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    PRIMARY KEY (company_tax_code, project_code)
                );

                CREATE TABLE IF NOT EXISTS cflow.project_aliases (
                    id TEXT PRIMARY KEY,
                    company_tax_code TEXT NOT NULL,
                    project_code TEXT NOT NULL,
                    alias_text TEXT NOT NULL,
                    source TEXT NOT NULL DEFAULT 'AUTO_LEARNED',
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );
                CREATE INDEX IF NOT EXISTS idx_cflow_aliases_company ON cflow.project_aliases (company_tax_code, project_code);

                CREATE TABLE IF NOT EXISTS cflow.contracts (
                    id TEXT PRIMARY KEY,
                    company_tax_code TEXT NOT NULL,
                    project_code TEXT NOT NULL DEFAULT '',
                    direction TEXT NOT NULL DEFAULT 'PURCHASE',
                    doc_type TEXT NOT NULL DEFAULT 'HDKT',
                    contract_no TEXT NOT NULL DEFAULT '',
                    contract_type TEXT NOT NULL DEFAULT 'Thi công',
                    contract_date DATE,
                    partner_tax_code TEXT NOT NULL DEFAULT '',
                    partner_name TEXT NOT NULL DEFAULT '',
                    partner_bank_account TEXT NOT NULL DEFAULT '',
                    partner_bank_name TEXT NOT NULL DEFAULT '',
                    site_address TEXT NOT NULL DEFAULT '',
                    pre_tax_amount NUMERIC(18, 2) NOT NULL DEFAULT 0,
                    vat_rate NUMERIC(6, 2) NOT NULL DEFAULT 0,
                    vat_amount NUMERIC(18, 2) NOT NULL DEFAULT 0,
                    total_amount NUMERIC(18, 2) NOT NULL DEFAULT 0,
                    currency_code TEXT NOT NULL DEFAULT 'VND',
                    payment_terms TEXT NOT NULL DEFAULT '',
                    warranty_months INTEGER,
                    status TEXT NOT NULL DEFAULT 'NEEDS_REVIEW',
                    drive_file_id TEXT,
                    file_name TEXT NOT NULL DEFAULT '',
                    file_sha256 TEXT NOT NULL DEFAULT '',
                    engine_used TEXT NOT NULL DEFAULT 'LOCAL_RULE',
                    confidence TEXT NOT NULL DEFAULT 'LOW',
                    ai_raw_json JSONB NOT NULL DEFAULT '{}'::jsonb,
                    warnings_json JSONB NOT NULL DEFAULT '[]'::jsonb,
                    approved_by TEXT,
                    approved_at TIMESTAMPTZ,
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );
                CREATE INDEX IF NOT EXISTS idx_cflow_contracts_company ON cflow.contracts (company_tax_code, project_code, contract_no);

                CREATE TABLE IF NOT EXISTS cflow.contract_milestones (
                    id TEXT PRIMARY KEY,
                    contract_id TEXT NOT NULL,
                    company_tax_code TEXT NOT NULL,
                    doc_type TEXT NOT NULL DEFAULT 'BBNT',
                    stage_name TEXT NOT NULL DEFAULT '',
                    doc_date DATE,
                    due_date DATE,
                    accepted_pre_tax NUMERIC(18, 2) NOT NULL DEFAULT 0,
                    accepted_vat NUMERIC(18, 2) NOT NULL DEFAULT 0,
                    accepted_total NUMERIC(18, 2) NOT NULL DEFAULT 0,
                    linked_invoice_id TEXT,
                    linked_bank_tx_id TEXT,
                    drive_file_id TEXT,
                    file_name TEXT NOT NULL DEFAULT '',
                    status TEXT NOT NULL DEFAULT 'APPROVED',
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );
                CREATE INDEX IF NOT EXISTS idx_cflow_milestones_company ON cflow.contract_milestones (company_tax_code, contract_id);

                CREATE TABLE IF NOT EXISTS cflow.document_project_links (
                    id TEXT PRIMARY KEY,
                    company_tax_code TEXT NOT NULL,
                    project_code TEXT NOT NULL,
                    contract_id TEXT,
                    source_type TEXT NOT NULL,
                    source_id TEXT NOT NULL,
                    bucket TEXT NOT NULL,
                    amount NUMERIC(18, 2) NOT NULL DEFAULT 0,
                    vat_amount NUMERIC(18, 2) NOT NULL DEFAULT 0,
                    match_source TEXT NOT NULL DEFAULT 'MANUAL',
                    confidence TEXT NOT NULL DEFAULT 'HIGH',
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );
                CREATE INDEX IF NOT EXISTS idx_cflow_links_company ON cflow.document_project_links (company_tax_code, project_code, bucket);

                CREATE TABLE IF NOT EXISTS cflow.ai_training_samples (
                    sample_id TEXT PRIMARY KEY,
                    company_tax_code TEXT NOT NULL,
                    doc_type TEXT NOT NULL DEFAULT 'HDKT',
                    file_name TEXT NOT NULL DEFAULT '',
                    drive_file_id TEXT,
                    file_sha256 TEXT NOT NULL DEFAULT '',
                    local_ocr_text TEXT NOT NULL DEFAULT '',
                    teacher_output_json JSONB NOT NULL DEFAULT '{}'::jsonb,
                    approved_output_json JSONB NOT NULL DEFAULT '{}'::jsonb,
                    corrected_fields JSONB NOT NULL DEFAULT '[]'::jsonb,
                    engine_used TEXT NOT NULL DEFAULT 'LOCAL_RULE',
                    is_verified BOOLEAN NOT NULL DEFAULT FALSE,
                    verified_by TEXT,
                    verified_at TIMESTAMPTZ,
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );
                CREATE INDEX IF NOT EXISTS idx_cflow_samples_company ON cflow.ai_training_samples (company_tax_code, is_verified, doc_type);
                """;
            await cmd.ExecuteNonQueryAsync(ct);
            _schemaReady = true;
        }
        finally { _schemaLock.Release(); }
    }

    public async Task<IReadOnlyList<ProjectRowDto>> GetProjectsAsync(string companyTaxCode, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct);
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT project_code, company_tax_code, project_name, customer_tax_code, customer_name,
                   site_address, year, status, opening_wip_154, notes, created_at, updated_at
            FROM cflow.projects
            WHERE company_tax_code = @mst
            ORDER BY year DESC, project_code ASC;
            """;
        cmd.Parameters.AddWithValue("@mst", companyTaxCode);
        var rows = new List<ProjectRowDto>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            rows.Add(new ProjectRowDto(
                r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                r.GetString(5), r.GetInt32(6), r.GetString(7), r.GetDecimal(8), r.GetString(9),
                r.GetDateTime(10), r.GetDateTime(11)));
        }
        return rows;
    }

    public async Task UpsertProjectAsync(ProjectRowDto p, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct);
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO cflow.projects (
                company_tax_code, project_code, project_name, customer_tax_code, customer_name,
                site_address, year, status, opening_wip_154, notes, created_at, updated_at
            ) VALUES (
                @mst, @code, @name, @cmst, @cname, @addr, @yr, @st, @wip, @notes, @ca, @ua
            )
            ON CONFLICT (company_tax_code, project_code) DO UPDATE SET
                project_name = EXCLUDED.project_name,
                customer_tax_code = EXCLUDED.customer_tax_code,
                customer_name = EXCLUDED.customer_name,
                site_address = EXCLUDED.site_address,
                year = EXCLUDED.year,
                status = EXCLUDED.status,
                opening_wip_154 = EXCLUDED.opening_wip_154,
                notes = EXCLUDED.notes,
                updated_at = EXCLUDED.updated_at;
            """;
        cmd.Parameters.AddWithValue("@mst", p.CompanyTaxCode);
        cmd.Parameters.AddWithValue("@code", p.ProjectCode);
        cmd.Parameters.AddWithValue("@name", p.ProjectName);
        cmd.Parameters.AddWithValue("@cmst", p.CustomerTaxCode);
        cmd.Parameters.AddWithValue("@cname", p.CustomerName);
        cmd.Parameters.AddWithValue("@addr", p.SiteAddress);
        cmd.Parameters.AddWithValue("@yr", p.Year);
        cmd.Parameters.AddWithValue("@st", p.Status);
        cmd.Parameters.AddWithValue("@wip", p.OpeningWip154);
        cmd.Parameters.AddWithValue("@notes", p.Notes);
        cmd.Parameters.AddWithValue("@ca", p.CreatedAtUtc);
        cmd.Parameters.AddWithValue("@ua", p.UpdatedAtUtc);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<ProjectAliasRowDto>> GetProjectAliasesAsync(string companyTaxCode, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct);
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, company_tax_code, project_code, alias_text, source, created_at FROM cflow.project_aliases WHERE company_tax_code = @mst;";
        cmd.Parameters.AddWithValue("@mst", companyTaxCode);
        var rows = new List<ProjectAliasRowDto>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            rows.Add(new ProjectAliasRowDto(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetDateTime(5)));
        return rows;
    }

    public async Task UpsertProjectAliasAsync(ProjectAliasRowDto a, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct);
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO cflow.project_aliases (id, company_tax_code, project_code, alias_text, source, created_at)
            VALUES (@id, @mst, @code, @txt, @src, @ca)
            ON CONFLICT (id) DO UPDATE SET project_code = EXCLUDED.project_code, alias_text = EXCLUDED.alias_text;
            """;
        cmd.Parameters.AddWithValue("@id", a.Id);
        cmd.Parameters.AddWithValue("@mst", a.CompanyTaxCode);
        cmd.Parameters.AddWithValue("@code", a.ProjectCode);
        cmd.Parameters.AddWithValue("@txt", a.AliasText);
        cmd.Parameters.AddWithValue("@src", a.Source);
        cmd.Parameters.AddWithValue("@ca", a.CreatedAtUtc);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<ContractRowDto>> GetContractsAsync(string companyTaxCode, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct);
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, company_tax_code, project_code, direction, doc_type, contract_no, contract_type,
                   contract_date, partner_tax_code, partner_name, partner_bank_account, partner_bank_name,
                   site_address, pre_tax_amount, vat_rate, vat_amount, total_amount, currency_code,
                   payment_terms, warranty_months, status, drive_file_id, file_name, file_sha256,
                   engine_used, confidence, ai_raw_json::text, warnings_json::text, approved_by, approved_at,
                   created_at, updated_at
            FROM cflow.contracts
            WHERE company_tax_code = @mst
            ORDER BY COALESCE(contract_date::timestamptz, created_at) DESC;
            """;
        cmd.Parameters.AddWithValue("@mst", companyTaxCode);
        var rows = new List<ContractRowDto>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) rows.Add(ReadContract(r));
        return rows;
    }

    public async Task<ContractRowDto?> FindContractByNoAsync(string companyTaxCode, string normalizedContractNo, CancellationToken ct = default)
    {
        var all = await GetContractsAsync(companyTaxCode, ct);
        return all.FirstOrDefault(c =>
            string.Equals(ContractValidator.NormalizeContractNo(c.ContractNo), normalizedContractNo, StringComparison.OrdinalIgnoreCase));
    }

    public async Task UpsertContractAsync(ContractRowDto c, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct);
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO cflow.contracts (
                id, company_tax_code, project_code, direction, doc_type, contract_no, contract_type,
                contract_date, partner_tax_code, partner_name, partner_bank_account, partner_bank_name,
                site_address, pre_tax_amount, vat_rate, vat_amount, total_amount, currency_code,
                payment_terms, warranty_months, status, drive_file_id, file_name, file_sha256,
                engine_used, confidence, ai_raw_json, warnings_json, approved_by, approved_at,
                created_at, updated_at
            ) VALUES (
                @id, @mst, @pcode, @dir, @dtype, @cno, @ctype,
                @cdate, @pmst, @pname, @pacc, @pbank,
                @addr, @pre, @vrate, @vat, @tot, @cur,
                @pterms, @warr, @st, @dfid, @fname, @sha,
                @eng, @conf, @raw::jsonb, @warn::jsonb, @aby, @aat,
                @ca, @ua
            )
            ON CONFLICT (id) DO UPDATE SET
                project_code = EXCLUDED.project_code,
                direction = EXCLUDED.direction,
                doc_type = EXCLUDED.doc_type,
                contract_no = EXCLUDED.contract_no,
                contract_type = EXCLUDED.contract_type,
                contract_date = EXCLUDED.contract_date,
                partner_tax_code = EXCLUDED.partner_tax_code,
                partner_name = EXCLUDED.partner_name,
                partner_bank_account = EXCLUDED.partner_bank_account,
                partner_bank_name = EXCLUDED.partner_bank_name,
                site_address = EXCLUDED.site_address,
                pre_tax_amount = EXCLUDED.pre_tax_amount,
                vat_rate = EXCLUDED.vat_rate,
                vat_amount = EXCLUDED.vat_amount,
                total_amount = EXCLUDED.total_amount,
                payment_terms = EXCLUDED.payment_terms,
                warranty_months = EXCLUDED.warranty_months,
                status = EXCLUDED.status,
                approved_by = EXCLUDED.approved_by,
                approved_at = EXCLUDED.approved_at,
                updated_at = EXCLUDED.updated_at;
            """;
        cmd.Parameters.AddWithValue("@id", c.Id);
        cmd.Parameters.AddWithValue("@mst", c.CompanyTaxCode);
        cmd.Parameters.AddWithValue("@pcode", c.ProjectCode);
        cmd.Parameters.AddWithValue("@dir", c.Direction);
        cmd.Parameters.AddWithValue("@dtype", c.DocType);
        cmd.Parameters.AddWithValue("@cno", c.ContractNo);
        cmd.Parameters.AddWithValue("@ctype", c.ContractType);
        cmd.Parameters.AddWithValue("@cdate", (object?)c.ContractDate?.Date ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@pmst", c.PartnerTaxCode);
        cmd.Parameters.AddWithValue("@pname", c.PartnerName);
        cmd.Parameters.AddWithValue("@pacc", c.PartnerBankAccount);
        cmd.Parameters.AddWithValue("@pbank", c.PartnerBankName);
        cmd.Parameters.AddWithValue("@addr", c.SiteAddress);
        cmd.Parameters.AddWithValue("@pre", c.PreTaxAmount);
        cmd.Parameters.AddWithValue("@vrate", c.VatRate);
        cmd.Parameters.AddWithValue("@vat", c.VatAmount);
        cmd.Parameters.AddWithValue("@tot", c.TotalAmount);
        cmd.Parameters.AddWithValue("@cur", c.CurrencyCode);
        cmd.Parameters.AddWithValue("@pterms", c.PaymentTerms);
        cmd.Parameters.AddWithValue("@warr", (object?)c.WarrantyMonths ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@st", c.Status);
        cmd.Parameters.AddWithValue("@dfid", (object?)c.DriveFileId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@fname", c.FileName);
        cmd.Parameters.AddWithValue("@sha", c.FileSha256);
        cmd.Parameters.AddWithValue("@eng", c.EngineUsed);
        cmd.Parameters.AddWithValue("@conf", c.Confidence);
        cmd.Parameters.AddWithValue("@raw", string.IsNullOrWhiteSpace(c.AiRawJson) ? "{}" : c.AiRawJson);
        cmd.Parameters.AddWithValue("@warn", string.IsNullOrWhiteSpace(c.WarningsJson) ? "[]" : c.WarningsJson);
        cmd.Parameters.AddWithValue("@aby", (object?)c.ApprovedBy ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@aat", (object?)c.ApprovedAtUtc ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@ca", c.CreatedAtUtc);
        cmd.Parameters.AddWithValue("@ua", c.UpdatedAtUtc);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<ContractMilestoneRowDto>> GetMilestonesAsync(string companyTaxCode, string? contractId = null, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct);
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, contract_id, company_tax_code, doc_type, stage_name, doc_date, due_date,
                   accepted_pre_tax, accepted_vat, accepted_total, linked_invoice_id, linked_bank_tx_id,
                   drive_file_id, file_name, status, created_at, updated_at
            FROM cflow.contract_milestones
            WHERE company_tax_code = @mst AND (@cid IS NULL OR contract_id = @cid)
            ORDER BY COALESCE(doc_date::timestamptz, created_at) DESC;
            """;
        cmd.Parameters.AddWithValue("@mst", companyTaxCode);
        cmd.Parameters.AddWithValue("@cid", (object?)contractId ?? DBNull.Value);
        var rows = new List<ContractMilestoneRowDto>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            rows.Add(new ContractMilestoneRowDto(
                r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                r.IsDBNull(5) ? null : r.GetDateTime(5), r.IsDBNull(6) ? null : r.GetDateTime(6),
                r.GetDecimal(7), r.GetDecimal(8), r.GetDecimal(9),
                r.IsDBNull(10) ? null : r.GetString(10), r.IsDBNull(11) ? null : r.GetString(11),
                r.IsDBNull(12) ? null : r.GetString(12), r.GetString(13), r.GetString(14),
                r.GetDateTime(15), r.GetDateTime(16)));
        }
        return rows;
    }

    public async Task UpsertMilestoneAsync(ContractMilestoneRowDto m, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct);
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO cflow.contract_milestones (
                id, contract_id, company_tax_code, doc_type, stage_name, doc_date, due_date,
                accepted_pre_tax, accepted_vat, accepted_total, linked_invoice_id, linked_bank_tx_id,
                drive_file_id, file_name, status, created_at, updated_at
            ) VALUES (
                @id, @cid, @mst, @dtype, @sname, @ddate, @due,
                @pre, @vat, @tot, @inv, @tx, @dfid, @fname, @st, @ca, @ua
            )
            ON CONFLICT (id) DO UPDATE SET
                stage_name = EXCLUDED.stage_name,
                doc_date = EXCLUDED.doc_date,
                due_date = EXCLUDED.due_date,
                accepted_pre_tax = EXCLUDED.accepted_pre_tax,
                accepted_vat = EXCLUDED.accepted_vat,
                accepted_total = EXCLUDED.accepted_total,
                status = EXCLUDED.status,
                updated_at = EXCLUDED.updated_at;
            """;
        cmd.Parameters.AddWithValue("@id", m.Id);
        cmd.Parameters.AddWithValue("@cid", m.ContractId);
        cmd.Parameters.AddWithValue("@mst", m.CompanyTaxCode);
        cmd.Parameters.AddWithValue("@dtype", m.DocType);
        cmd.Parameters.AddWithValue("@sname", m.StageName);
        cmd.Parameters.AddWithValue("@ddate", (object?)m.DocDate?.Date ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@due", (object?)m.DueDate?.Date ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@pre", m.AcceptedPreTax);
        cmd.Parameters.AddWithValue("@vat", m.AcceptedVat);
        cmd.Parameters.AddWithValue("@tot", m.AcceptedTotal);
        cmd.Parameters.AddWithValue("@inv", (object?)m.LinkedInvoiceId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@tx", (object?)m.LinkedBankTxId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@dfid", (object?)m.DriveFileId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@fname", m.FileName);
        cmd.Parameters.AddWithValue("@st", m.Status);
        cmd.Parameters.AddWithValue("@ca", m.CreatedAtUtc);
        cmd.Parameters.AddWithValue("@ua", m.UpdatedAtUtc);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<DocumentProjectLinkRowDto>> GetLinksAsync(string companyTaxCode, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct);
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, company_tax_code, project_code, contract_id, source_type, source_id,
                   bucket, amount, vat_amount, match_source, confidence, created_at
            FROM cflow.document_project_links
            WHERE company_tax_code = @mst;
            """;
        cmd.Parameters.AddWithValue("@mst", companyTaxCode);
        var rows = new List<DocumentProjectLinkRowDto>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            rows.Add(new DocumentProjectLinkRowDto(
                r.GetString(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3),
                r.GetString(4), r.GetString(5), r.GetString(6), r.GetDecimal(7), r.GetDecimal(8),
                r.GetString(9), r.GetString(10), r.GetDateTime(11)));
        }
        return rows;
    }

    public async Task UpsertLinkAsync(DocumentProjectLinkRowDto l, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct);
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO cflow.document_project_links (
                id, company_tax_code, project_code, contract_id, source_type, source_id,
                bucket, amount, vat_amount, match_source, confidence, created_at
            ) VALUES (
                @id, @mst, @pcode, @cid, @stype, @sid, @bkt, @amt, @vat, @msrc, @conf, @ca
            )
            ON CONFLICT (id) DO UPDATE SET
                project_code = EXCLUDED.project_code,
                contract_id = EXCLUDED.contract_id,
                bucket = EXCLUDED.bucket,
                amount = EXCLUDED.amount,
                vat_amount = EXCLUDED.vat_amount;
            """;
        cmd.Parameters.AddWithValue("@id", l.Id);
        cmd.Parameters.AddWithValue("@mst", l.CompanyTaxCode);
        cmd.Parameters.AddWithValue("@pcode", l.ProjectCode);
        cmd.Parameters.AddWithValue("@cid", (object?)l.ContractId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@stype", l.SourceType);
        cmd.Parameters.AddWithValue("@sid", l.SourceId);
        cmd.Parameters.AddWithValue("@bkt", l.Bucket);
        cmd.Parameters.AddWithValue("@amt", l.Amount);
        cmd.Parameters.AddWithValue("@vat", l.VatAmount);
        cmd.Parameters.AddWithValue("@msrc", l.MatchSource);
        cmd.Parameters.AddWithValue("@conf", l.Confidence);
        cmd.Parameters.AddWithValue("@ca", l.CreatedAtUtc);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<AiTrainingSampleRowDto>> GetTrainingSamplesAsync(string companyTaxCode, bool onlyVerified = false, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct);
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT sample_id, company_tax_code, doc_type, file_name, drive_file_id, file_sha256,
                   local_ocr_text, teacher_output_json::text, approved_output_json::text,
                   corrected_fields::text, engine_used, is_verified, verified_by, verified_at, created_at
            FROM cflow.ai_training_samples
            WHERE company_tax_code = @mst AND (@onlyVer = FALSE OR is_verified = TRUE)
            ORDER BY COALESCE(verified_at, created_at) DESC;
            """;
        cmd.Parameters.AddWithValue("@mst", companyTaxCode);
        cmd.Parameters.AddWithValue("@onlyVer", onlyVerified);
        var rows = new List<AiTrainingSampleRowDto>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var corrected = JsonSerializer.Deserialize<List<string>>(r.GetString(9)) ?? [];
            rows.Add(new AiTrainingSampleRowDto(
                r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3),
                r.IsDBNull(4) ? null : r.GetString(4), r.GetString(5), r.GetString(6),
                r.GetString(7), r.GetString(8), corrected, r.GetString(10),
                r.GetBoolean(11), r.IsDBNull(12) ? null : r.GetString(12),
                r.IsDBNull(13) ? null : r.GetDateTime(13), r.GetDateTime(14)));
        }
        return rows;
    }

    public async Task UpsertTrainingSampleAsync(AiTrainingSampleRowDto s, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct);
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO cflow.ai_training_samples (
                sample_id, company_tax_code, doc_type, file_name, drive_file_id, file_sha256,
                local_ocr_text, teacher_output_json, approved_output_json, corrected_fields,
                engine_used, is_verified, verified_by, verified_at, created_at
            ) VALUES (
                @id, @mst, @dtype, @fname, @dfid, @sha, @ocr, @tjson::jsonb, @ajson::jsonb,
                @cfields::jsonb, @eng, @ver, @vby, @vat, @ca
            )
            ON CONFLICT (sample_id) DO UPDATE SET
                approved_output_json = EXCLUDED.approved_output_json,
                corrected_fields = EXCLUDED.corrected_fields,
                is_verified = EXCLUDED.is_verified,
                verified_by = EXCLUDED.verified_by,
                verified_at = EXCLUDED.verified_at;
            """;
        cmd.Parameters.AddWithValue("@id", s.SampleId);
        cmd.Parameters.AddWithValue("@mst", s.CompanyTaxCode);
        cmd.Parameters.AddWithValue("@dtype", s.DocType);
        cmd.Parameters.AddWithValue("@fname", s.FileName);
        cmd.Parameters.AddWithValue("@dfid", (object?)s.DriveFileId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@sha", s.FileSha256);
        cmd.Parameters.AddWithValue("@ocr", s.LocalOcrText);
        cmd.Parameters.AddWithValue("@tjson", string.IsNullOrWhiteSpace(s.TeacherOutputJson) ? "{}" : s.TeacherOutputJson);
        cmd.Parameters.AddWithValue("@ajson", string.IsNullOrWhiteSpace(s.ApprovedOutputJson) ? "{}" : s.ApprovedOutputJson);
        cmd.Parameters.AddWithValue("@cfields", JsonSerializer.Serialize(s.CorrectedFields));
        cmd.Parameters.AddWithValue("@eng", s.EngineUsed);
        cmd.Parameters.AddWithValue("@ver", s.IsVerified);
        cmd.Parameters.AddWithValue("@vby", (object?)s.VerifiedBy ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@vat", (object?)s.VerifiedAtUtc ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@ca", s.CreatedAtUtc);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static ContractRowDto ReadContract(NpgsqlDataReader r) => new(
        r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6),
        r.IsDBNull(7) ? null : r.GetDateTime(7), r.GetString(8), r.GetString(9), r.GetString(10), r.GetString(11),
        r.GetString(12), r.GetDecimal(13), r.GetDecimal(14), r.GetDecimal(15), r.GetDecimal(16), r.GetString(17),
        r.GetString(18), r.IsDBNull(19) ? null : r.GetInt32(19), r.GetString(20),
        r.IsDBNull(21) ? null : r.GetString(21), r.GetString(22), r.GetString(23),
        r.GetString(24), r.GetString(25), r.GetString(26), r.GetString(27),
        r.IsDBNull(28) ? null : r.GetString(28), r.IsDBNull(29) ? null : r.GetDateTime(29),
        r.GetDateTime(30), r.GetDateTime(31));
}
