using System.Text.Json;
using System.Text.RegularExpressions;
using AmisAssistant.Server.Modules.MasterDataV2.Application;
using AmisAssistant.Server.Modules.MasterDataV2.Contracts;
using Npgsql;

namespace AmisAssistant.Server.Modules.MasterDataV2.Infrastructure;

/// <summary>
/// Lưu trữ dữ liệu nền Nhóm A (A1–A5) và lịch sử Delta AMIS trên PostgreSQL (schema master.*)
/// cùng cơ chế kết nối FdiEInvoicePostgres giống phân hệ ETax / CFlow / Bank.
/// </summary>
public sealed class PostgresMasterDataRepository(string connectionString) : IMasterDataRepository
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };
    private volatile bool _schemaReady;
    private readonly SemaphoreSlim _schemaLock = new(1, 1);

    private sealed class CompanyStore
    {
        public List<MasterAccountDto> Accounts { get; set; } = [];
        public List<MasterPartnerDto> Partners { get; set; } = [];
        public List<MasterProjectDto> Projects { get; set; } = [];
        public List<MasterBankAccountDto> BankAccounts { get; set; } = [];
        public List<MasterFixedAssetDto> FixedAssets { get; set; } = [];
        public List<MasterAccountingRuleDto> Rules { get; set; } = [];
        public List<MasterLedgerHintDto> LedgerHints { get; set; } = [];
        public List<MasterDeltaHistoryDto> DeltaHistory { get; set; } = [];
        public DateTime? LastUpdatedAtUtc { get; set; }
    }

    private async Task EnsureSchemaAsync(CancellationToken ct)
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
                CREATE SCHEMA IF NOT EXISTS master;

                CREATE TABLE IF NOT EXISTS master.company_snapshots (
                    company_tax_code TEXT PRIMARY KEY,
                    payload_json JSONB NOT NULL DEFAULT '{}'::jsonb,
                    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );
                """;
            await cmd.ExecuteNonQueryAsync(ct);
            _schemaReady = true;
        }
        finally { _schemaLock.Release(); }
    }

    private async Task<CompanyStore> LoadCompanyAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string taxCode, bool forUpdate, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = forUpdate
            ? "SELECT payload_json::text FROM master.company_snapshots WHERE company_tax_code = @mst FOR UPDATE;"
            : "SELECT payload_json::text FROM master.company_snapshots WHERE company_tax_code = @mst;";
        cmd.Parameters.AddWithValue("@mst", taxCode);
        var raw = await cmd.ExecuteScalarAsync(ct) as string;
        if (string.IsNullOrWhiteSpace(raw)) return new CompanyStore();
        return JsonSerializer.Deserialize<CompanyStore>(raw, JsonOpts) ?? new CompanyStore();
    }

    private static async Task SaveCompanyAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string taxCode, CompanyStore store, CancellationToken ct)
    {
        store.LastUpdatedAtUtc = DateTime.UtcNow;
        var json = JsonSerializer.Serialize(store, JsonOpts);
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO master.company_snapshots (company_tax_code, payload_json, updated_at)
            VALUES (@mst, @json::jsonb, NOW())
            ON CONFLICT (company_tax_code)
            DO UPDATE SET payload_json = EXCLUDED.payload_json, updated_at = NOW();
            """;
        cmd.Parameters.AddWithValue("@mst", taxCode);
        cmd.Parameters.AddWithValue("@json", json);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task<T> MutateAsync<T>(string taxCode, Func<CompanyStore, T> mutator, CancellationToken ct)
    {
        var key = taxCode.Trim();
        await EnsureSchemaAsync(ct);
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await using (var ensure = conn.CreateCommand())
        {
            ensure.Transaction = tx;
            ensure.CommandText = """
                INSERT INTO master.company_snapshots (company_tax_code, payload_json, updated_at)
                VALUES (@mst, '{}'::jsonb, NOW())
                ON CONFLICT (company_tax_code) DO NOTHING;
                """;
            ensure.Parameters.AddWithValue("@mst", key);
            await ensure.ExecuteNonQueryAsync(ct);
        }

        var store = await LoadCompanyAsync(conn, tx, key, forUpdate: true, ct);
        var result = mutator(store);
        await SaveCompanyAsync(conn, tx, key, store, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    public async Task<MasterSnapshotDto> GetSnapshotAsync(string companyTaxCode, CancellationToken ct = default)
    {
        var key = companyTaxCode.Trim();
        await EnsureSchemaAsync(ct);
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        var c = await LoadCompanyAsync(conn, null, key, forUpdate: false, ct);

        var pendingCount =
            c.Partners.Count(p => p.SyncStatus == MasterSyncStatus.PendingAmis) +
            c.Projects.Count(p => p.SyncStatus == MasterSyncStatus.PendingAmis) +
            c.Accounts.Count(a => a.SyncStatus == MasterSyncStatus.PendingAmis) +
            c.BankAccounts.Count(b => b.SyncStatus == MasterSyncStatus.PendingAmis);

        return new MasterSnapshotDto(
            CompanyTaxCode: key,
            Accounts: c.Accounts.OrderBy(x => x.AccountNumber, StringComparer.Ordinal).ToList(),
            Partners: c.Partners.OrderBy(x => x.Kind).ThenBy(x => x.AmisCode, StringComparer.OrdinalIgnoreCase).ToList(),
            Projects: c.Projects.OrderBy(x => x.ProjectCode, StringComparer.OrdinalIgnoreCase).ToList(),
            BankAccounts: c.BankAccounts.OrderBy(x => x.AccountNumber, StringComparer.OrdinalIgnoreCase).ToList(),
            FixedAssets: c.FixedAssets.OrderBy(x => x.AssetCode, StringComparer.OrdinalIgnoreCase).ToList(),
            Rules: c.Rules.OrderBy(x => x.GroupName).ThenBy(x => x.RuleCode, StringComparer.OrdinalIgnoreCase).ToList(),
            LedgerHints: c.LedgerHints.OrderByDescending(x => x.Occurrences).ToList(),
            DeltaHistory: c.DeltaHistory.OrderByDescending(x => x.ConfirmedAtUtc).ToList(),
            PendingAmisCount: pendingCount,
            LastUpdatedAtUtc: c.LastUpdatedAtUtc);
    }

    public Task<MasterUpsertStats> ApplyImportAsync(string companyTaxCode, ParsedMasterImport parsed, CancellationToken ct = default) =>
        MutateAsync(companyTaxCode, c =>
        {
            int ins = 0, upd = 0, prom = 0, total = 0;
            switch (parsed.Kind)
            {
                case MasterImportKind.A1Accounts:
                    foreach (var item in parsed.Accounts)
                    {
                        var idx = c.Accounts.FindIndex(x => x.AccountNumber.Equals(item.AccountNumber, StringComparison.OrdinalIgnoreCase));
                        if (idx >= 0) { if (c.Accounts[idx].SyncStatus == MasterSyncStatus.PendingAmis) prom++; c.Accounts[idx] = item; upd++; }
                        else { c.Accounts.Add(item); ins++; }
                    }
                    total = c.Accounts.Count;
                    break;
                case MasterImportKind.A2Customers:
                case MasterImportKind.A2Suppliers:
                case MasterImportKind.A2Employees:
                    foreach (var item in parsed.Partners)
                    {
                        var idx = MasterMatching.FindImported(c.Partners, item);
                        if (idx >= 0) { if (c.Partners[idx].SyncStatus == MasterSyncStatus.PendingAmis) prom++; c.Partners[idx] = item; upd++; }
                        else { c.Partners.Add(item); ins++; }
                    }
                    total = c.Partners.Count(p => p.Kind.Equals(parsed.Partners.FirstOrDefault()?.Kind ?? "", StringComparison.OrdinalIgnoreCase));
                    if (total == 0) total = c.Partners.Count;
                    MasterMatching.WarnSharedTaxCodes(c.Partners, parsed);
                    break;
                case MasterImportKind.A3Projects:
                    foreach (var item in parsed.Projects)
                    {
                        var idx = c.Projects.FindIndex(x => x.ProjectCode.Equals(item.ProjectCode, StringComparison.OrdinalIgnoreCase));
                        if (idx >= 0) { if (c.Projects[idx].SyncStatus == MasterSyncStatus.PendingAmis) prom++; c.Projects[idx] = item; upd++; }
                        else { c.Projects.Add(item); ins++; }
                    }
                    total = c.Projects.Count;
                    break;
                case MasterImportKind.A4Banks:
                    foreach (var item in parsed.BankAccounts)
                    {
                        var idx = c.BankAccounts.FindIndex(x => x.AccountNumber.Equals(item.AccountNumber, StringComparison.OrdinalIgnoreCase));
                        if (idx >= 0)
                        {
                            if (c.BankAccounts[idx].SyncStatus == MasterSyncStatus.PendingAmis) prom++;
                            c.BankAccounts[idx] = item with { GlAccount = string.IsNullOrWhiteSpace(c.BankAccounts[idx].GlAccount) ? item.GlAccount : c.BankAccounts[idx].GlAccount };
                            upd++;
                        }
                        else { c.BankAccounts.Add(item); ins++; }
                    }
                    total = c.BankAccounts.Count;
                    break;
                case MasterImportKind.A4FixedAssets:
                    foreach (var item in parsed.FixedAssets)
                    {
                        var idx = c.FixedAssets.FindIndex(x => x.AssetCode.Equals(item.AssetCode, StringComparison.OrdinalIgnoreCase));
                        if (idx >= 0) { c.FixedAssets[idx] = item; upd++; }
                        else { c.FixedAssets.Add(item); ins++; }
                    }
                    total = c.FixedAssets.Count;
                    break;
                case MasterImportKind.A5Rules:
                    foreach (var item in parsed.Rules)
                    {
                        var idx = c.Rules.FindIndex(x => x.RuleCode.Equals(item.RuleCode, StringComparison.OrdinalIgnoreCase));
                        if (idx >= 0) { c.Rules[idx] = item; upd++; }
                        else { c.Rules.Add(item); ins++; }
                    }
                    total = c.Rules.Count;
                    break;
                case MasterImportKind.A5LedgerHistory:
                    foreach (var item in parsed.LedgerHints)
                    {
                        var idx = c.LedgerHints.FindIndex(x => x.PatternKey.Equals(item.PatternKey, StringComparison.Ordinal));
                        if (idx >= 0) { c.LedgerHints[idx] = item; upd++; }
                        else { c.LedgerHints.Add(item); ins++; }
                    }
                    total = c.LedgerHints.Count;
                    break;
            }
            return new MasterUpsertStats(ins, upd, prom, total);
        }, ct);

    public Task<MasterPartnerDto> UpsertPartnerAsync(string companyTaxCode, UpsertPartnerRequest req, CancellationToken ct = default) =>
        MutateAsync(companyTaxCode, c =>
        {
            var kind = NormalizePartnerKind(req.Kind);
            var tax = (req.TaxCodeOrIdentity ?? "").Trim();
            var code = (req.AmisCode ?? "").Trim();
            if (string.IsNullOrEmpty(code))
            {
                code = kind != MasterPartnerKind.Employee && !string.IsNullOrEmpty(tax)
                    ? tax
                    : NextSequentialCode(c.Partners.Where(p => p.Kind == kind).Select(p => p.AmisCode),
                        kind == MasterPartnerKind.Customer ? "KH" : kind == MasterPartnerKind.Supplier ? "NCC" : "NV");
            }
            var dto = new MasterPartnerDto(
                kind, code, req.Name.Trim(), tax, (req.Address ?? "").Trim(), (req.Phone ?? "").Trim(),
                (req.Department ?? "").Trim(), (req.BankAccount ?? "").Trim(), (req.BankName ?? "").Trim(),
                "Đang sử dụng",
                req.SyncStatus == MasterSyncStatus.SyncedAmis ? MasterSyncStatus.SyncedAmis : MasterSyncStatus.PendingAmis,
                "MANUAL", DateTime.UtcNow);
            var idx = c.Partners.FindIndex(x => x.Kind == kind && x.AmisCode.Equals(code, StringComparison.OrdinalIgnoreCase));
            if (req.FailIfExists) MasterMatching.EnsureNewPartner(c.Partners, kind, code, tax);
            if (idx >= 0) c.Partners[idx] = dto; else c.Partners.Add(dto);
            return dto;
        }, ct);

    public Task<MasterProjectDto> UpsertProjectAsync(string companyTaxCode, UpsertProjectRequest req, CancellationToken ct = default) =>
        MutateAsync(companyTaxCode, c =>
        {
            var code = (req.ProjectCode ?? "").Trim();
            if (string.IsNullOrEmpty(code))
                code = NextSequentialCode(c.Projects.Select(p => p.ProjectCode), "CT");
            var dto = new MasterProjectDto(
                code, req.ProjectName.Trim(), (req.ProjectType ?? "").Trim(),
                string.IsNullOrWhiteSpace(req.Status) ? "Đang thực hiện" : req.Status.Trim(),
                (req.StartDate ?? "").Trim(), (req.EndDate ?? "").Trim(), req.Budget ?? 0m,
                req.SyncStatus == MasterSyncStatus.SyncedAmis ? MasterSyncStatus.SyncedAmis : MasterSyncStatus.PendingAmis,
                "MANUAL", DateTime.UtcNow);
            if (req.FailIfExists) MasterMatching.EnsureNewProject(c.Projects, code);
            var idx = c.Projects.FindIndex(x => x.ProjectCode.Equals(code, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) c.Projects[idx] = dto; else c.Projects.Add(dto);
            return dto;
        }, ct);

    public Task<MasterAccountingRuleDto> UpsertRuleAsync(string companyTaxCode, UpsertRuleRequest req, CancellationToken ct = default) =>
        MutateAsync(companyTaxCode, c =>
        {
            var code = (req.RuleCode ?? "").Trim();
            if (string.IsNullOrEmpty(code))
                code = NextSequentialCode(c.Rules.Select(r => r.RuleCode), "QT");
            var dto = new MasterAccountingRuleDto(
                code, string.IsNullOrWhiteSpace(req.GroupName) ? "Khác" : req.GroupName.Trim(),
                req.TransactionName.Trim(), (req.DetectionHint ?? "").Trim(), (req.AmisVoucherType ?? "").Trim(),
                req.DebitAccount.Trim(), req.CreditAccount.Trim(), (req.PartnerType ?? "").Trim(),
                (req.Keywords ?? "").Trim(), (req.Notes ?? "").Trim(), false, req.IsActive ?? true, DateTime.UtcNow);
            if (req.FailIfExists) MasterMatching.EnsureNewRule(c.Rules, code);
            var idx = c.Rules.FindIndex(x => x.RuleCode.Equals(code, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) c.Rules[idx] = dto; else c.Rules.Add(dto);
            return dto;
        }, ct);

    public Task<bool> DeleteRuleAsync(string companyTaxCode, string ruleCode, CancellationToken ct = default) =>
        MutateAsync(companyTaxCode, c =>
            c.Rules.RemoveAll(r => r.RuleCode.Equals(ruleCode.Trim(), StringComparison.OrdinalIgnoreCase)) > 0, ct);

    public Task<int> SeedDefaultRulesAsync(string companyTaxCode, CancellationToken ct = default) =>
        MutateAsync(companyTaxCode, c =>
        {
            int added = 0;
            foreach (var tpl in LocalJsonMasterDataRepository.DefaultThlRulesStatic(DateTime.UtcNow))
            {
                if (!c.Rules.Any(r => r.RuleCode.Equals(tpl.RuleCode, StringComparison.OrdinalIgnoreCase)))
                {
                    c.Rules.Add(tpl);
                    added++;
                }
            }
            return added;
        }, ct);

    public async Task<(List<MasterPartnerDto> Partners, List<MasterProjectDto> Projects)> GetPendingDeltasAsync(
        string companyTaxCode,
        IReadOnlyCollection<string>? partnerCodes = null,
        IReadOnlyCollection<string>? projectCodes = null,
        DateTime? before = null,
        CancellationToken ct = default)
    {
        var snap = await GetSnapshotAsync(companyTaxCode, ct);
        var pFilter = partnerCodes is { Count: > 0 } ? new HashSet<string>(partnerCodes, StringComparer.OrdinalIgnoreCase) : null;
        var prFilter = projectCodes is { Count: > 0 } ? new HashSet<string>(projectCodes, StringComparer.OrdinalIgnoreCase) : null;
        return (
            snap.Partners.Where(p => p.SyncStatus == MasterSyncStatus.PendingAmis && MasterMatching.InDelta(p.UpdatedAtUtc, before) && (pFilter == null || pFilter.Contains(p.AmisCode))).ToList(),
            snap.Projects.Where(p => p.SyncStatus == MasterSyncStatus.PendingAmis && MasterMatching.InDelta(p.UpdatedAtUtc, before) && (prFilter == null || prFilter.Contains(p.ProjectCode))).ToList()
        );
    }

    public Task<ConfirmAmisDeltaResultDto> ConfirmPendingDeltasAsync(
        string companyTaxCode,
        string period,
        string confirmedBy,
        IReadOnlyCollection<string>? partnerCodes,
        IReadOnlyCollection<string>? projectCodes,
        string? driveFileName,
        bool driveArchived,
        DateTime? before = null,
        CancellationToken ct = default) =>
        MutateAsync(companyTaxCode, c =>
        {
            var now = DateTime.UtcNow;
            var batch = $"DELTA_{period}";
            var pFilter = partnerCodes is { Count: > 0 } ? new HashSet<string>(partnerCodes, StringComparer.OrdinalIgnoreCase) : null;
            var prFilter = projectCodes is { Count: > 0 } ? new HashSet<string>(projectCodes, StringComparer.OrdinalIgnoreCase) : null;
            int pp = 0, prp = 0;

            for (int i = 0; i < c.Partners.Count; i++)
            {
                var p = c.Partners[i];
                if (p.SyncStatus == MasterSyncStatus.PendingAmis && MasterMatching.InDelta(p.UpdatedAtUtc, before) && (pFilter == null || pFilter.Contains(p.AmisCode)))
                {
                    c.Partners[i] = p with { SyncStatus = MasterSyncStatus.SyncedAmis, SourceBatch = batch, UpdatedAtUtc = now };
                    pp++;
                }
            }
            for (int i = 0; i < c.Projects.Count; i++)
            {
                var pr = c.Projects[i];
                if (pr.SyncStatus == MasterSyncStatus.PendingAmis && MasterMatching.InDelta(pr.UpdatedAtUtc, before) && (prFilter == null || prFilter.Contains(pr.ProjectCode)))
                {
                    c.Projects[i] = pr with { SyncStatus = MasterSyncStatus.SyncedAmis, SourceBatch = batch, UpdatedAtUtc = now };
                    prp++;
                }
            }
            if (pp > 0 || prp > 0)
                c.DeltaHistory.Add(new MasterDeltaHistoryDto(Guid.NewGuid().ToString("N")[..10], period, pp, prp, confirmedBy, driveFileName, now));
            return new ConfirmAmisDeltaResultDto(period, pp, prp, driveFileName, driveArchived, now);
        }, ct);

    private static string NormalizePartnerKind(string? raw) =>
        (raw ?? "").Trim().ToUpperInvariant() switch
        {
            "CUSTOMER" or "KH" => MasterPartnerKind.Customer,
            "EMPLOYEE" or "NV" => MasterPartnerKind.Employee,
            _ => MasterPartnerKind.Supplier
        };

    private static string NextSequentialCode(IEnumerable<string> existing, string prefix)
    {
        int max = 0;
        var rx = new Regex($"^{Regex.Escape(prefix)}(\\d+)$", RegexOptions.IgnoreCase);
        foreach (var code in existing)
        {
            var m = rx.Match(code ?? "");
            if (m.Success && int.TryParse(m.Groups[1].Value, out var n) && n > max) max = n;
        }
        return $"{prefix}{(max + 1):D5}";
    }
}
