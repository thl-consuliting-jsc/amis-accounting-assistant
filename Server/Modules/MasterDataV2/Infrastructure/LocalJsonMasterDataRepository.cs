using System.Text.Json;
using System.Text.RegularExpressions;
using AmisAssistant.Server.Modules.MasterDataV2.Application;
using AmisAssistant.Server.Modules.MasterDataV2.Contracts;

namespace AmisAssistant.Server.Modules.MasterDataV2.Infrastructure;

public sealed class LocalJsonMasterDataRepository : IMasterDataRepository
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private readonly string _filePath;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private sealed class StoreRoot
    {
        public Dictionary<string, CompanyStore> Companies { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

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

    public LocalJsonMasterDataRepository(string? filePath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath)
            ? Path.Combine(AppContext.BaseDirectory, "Data", "master_data_v2.json")
            : filePath;
    }

    private async Task<StoreRoot> LoadAsync(CancellationToken ct)
    {
        if (!File.Exists(_filePath)) return new StoreRoot();
        var json = await File.ReadAllTextAsync(_filePath, ct);
        return string.IsNullOrWhiteSpace(json)
            ? new StoreRoot()
            : JsonSerializer.Deserialize<StoreRoot>(json, JsonOpts) ?? new StoreRoot();
    }

    private async Task SaveAsync(StoreRoot root, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        var tmp = _filePath + ".tmp";
        await File.WriteAllTextAsync(tmp, JsonSerializer.Serialize(root, JsonOpts), ct);
        File.Move(tmp, _filePath, overwrite: true);
    }

    private static CompanyStore GetOrCreate(StoreRoot root, string taxCode)
    {
        var key = taxCode.Trim();
        if (!root.Companies.TryGetValue(key, out var store))
        {
            store = new CompanyStore();
            root.Companies[key] = store;
        }
        return store;
    }

    public async Task<MasterSnapshotDto> GetSnapshotAsync(string companyTaxCode, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var root = await LoadAsync(ct);
            var key = companyTaxCode.Trim();
            root.Companies.TryGetValue(key, out var c);
            c ??= new CompanyStore();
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
        finally { _gate.Release(); }
    }

    public async Task<MasterUpsertStats> ApplyImportAsync(string companyTaxCode, ParsedMasterImport parsed, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var root = await LoadAsync(ct);
            var c = GetOrCreate(root, companyTaxCode);
            int ins = 0, upd = 0, prom = 0, total = 0;

            switch (parsed.Kind)
            {
                case MasterImportKind.A1Accounts:
                    foreach (var item in parsed.Accounts)
                    {
                        var idx = c.Accounts.FindIndex(x => x.AccountNumber.Equals(item.AccountNumber, StringComparison.OrdinalIgnoreCase));
                        if (idx >= 0)
                        {
                            if (c.Accounts[idx].SyncStatus == MasterSyncStatus.PendingAmis) prom++;
                            c.Accounts[idx] = item;
                            upd++;
                        }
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
                        if (idx >= 0)
                        {
                            if (c.Partners[idx].SyncStatus == MasterSyncStatus.PendingAmis) prom++;
                            c.Partners[idx] = item;
                            upd++;
                        }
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
                        if (idx >= 0)
                        {
                            if (c.Projects[idx].SyncStatus == MasterSyncStatus.PendingAmis) prom++;
                            c.Projects[idx] = item;
                            upd++;
                        }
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

            c.LastUpdatedAtUtc = DateTime.UtcNow;
            await SaveAsync(root, ct);
            return new MasterUpsertStats(ins, upd, prom, total);
        }
        finally { _gate.Release(); }
    }

    public async Task<MasterPartnerDto> UpsertPartnerAsync(string companyTaxCode, UpsertPartnerRequest req, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var root = await LoadAsync(ct);
            var c = GetOrCreate(root, companyTaxCode);
            var kind = NormalizePartnerKind(req.Kind);
            var tax = (req.TaxCodeOrIdentity ?? "").Trim();
            var code = (req.AmisCode ?? "").Trim();

            if (string.IsNullOrEmpty(code))
            {
                // Quy ước đã chốt: Doanh nghiệp có MST -> dùng MST làm mã; cá nhân -> sinh mã nối tiếp KH/NCC/NV
                if (kind != MasterPartnerKind.Employee && !string.IsNullOrEmpty(tax))
                    code = tax;
                else
                    code = NextSequentialCode(c.Partners.Where(p => p.Kind == kind).Select(p => p.AmisCode),
                        kind == MasterPartnerKind.Customer ? "KH" : kind == MasterPartnerKind.Supplier ? "NCC" : "NV");
            }

            var status = req.SyncStatus == MasterSyncStatus.SyncedAmis ? MasterSyncStatus.SyncedAmis : MasterSyncStatus.PendingAmis;
            var now = DateTime.UtcNow;
            var dto = new MasterPartnerDto(
                Kind: kind,
                AmisCode: code,
                Name: req.Name.Trim(),
                TaxCodeOrIdentity: tax,
                Address: (req.Address ?? "").Trim(),
                Phone: (req.Phone ?? "").Trim(),
                Department: (req.Department ?? "").Trim(),
                BankAccount: (req.BankAccount ?? "").Trim(),
                BankName: (req.BankName ?? "").Trim(),
                Status: "Đang sử dụng",
                SyncStatus: status,
                SourceBatch: "MANUAL",
                UpdatedAtUtc: now);

            var idx = c.Partners.FindIndex(x => x.Kind == kind && x.AmisCode.Equals(code, StringComparison.OrdinalIgnoreCase));
            if (req.FailIfExists) MasterMatching.EnsureNewPartner(c.Partners, kind, code, tax);
            if (idx >= 0) c.Partners[idx] = dto;
            else c.Partners.Add(dto);

            c.LastUpdatedAtUtc = now;
            await SaveAsync(root, ct);
            return dto;
        }
        finally { _gate.Release(); }
    }

    public async Task<MasterProjectDto> UpsertProjectAsync(string companyTaxCode, UpsertProjectRequest req, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var root = await LoadAsync(ct);
            var c = GetOrCreate(root, companyTaxCode);
            var code = (req.ProjectCode ?? "").Trim();
            if (string.IsNullOrEmpty(code))
                code = NextSequentialCode(c.Projects.Select(p => p.ProjectCode), "CT");

            var status = req.SyncStatus == MasterSyncStatus.SyncedAmis ? MasterSyncStatus.SyncedAmis : MasterSyncStatus.PendingAmis;
            var now = DateTime.UtcNow;
            var dto = new MasterProjectDto(
                ProjectCode: code,
                ProjectName: req.ProjectName.Trim(),
                ProjectType: (req.ProjectType ?? "").Trim(),
                Status: string.IsNullOrWhiteSpace(req.Status) ? "Đang thực hiện" : req.Status.Trim(),
                StartDate: (req.StartDate ?? "").Trim(),
                EndDate: (req.EndDate ?? "").Trim(),
                Budget: req.Budget ?? 0m,
                SyncStatus: status,
                SourceBatch: "MANUAL",
                UpdatedAtUtc: now);

            if (req.FailIfExists) MasterMatching.EnsureNewProject(c.Projects, code);
            var idx = c.Projects.FindIndex(x => x.ProjectCode.Equals(code, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) c.Projects[idx] = dto;
            else c.Projects.Add(dto);

            c.LastUpdatedAtUtc = now;
            await SaveAsync(root, ct);
            return dto;
        }
        finally { _gate.Release(); }
    }

    public async Task<MasterAccountingRuleDto> UpsertRuleAsync(string companyTaxCode, UpsertRuleRequest req, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var root = await LoadAsync(ct);
            var c = GetOrCreate(root, companyTaxCode);
            var code = (req.RuleCode ?? "").Trim();
            if (string.IsNullOrEmpty(code))
                code = NextSequentialCode(c.Rules.Select(r => r.RuleCode), "QT");

            var now = DateTime.UtcNow;
            var dto = new MasterAccountingRuleDto(
                RuleCode: code,
                GroupName: string.IsNullOrWhiteSpace(req.GroupName) ? "Khác" : req.GroupName.Trim(),
                TransactionName: req.TransactionName.Trim(),
                DetectionHint: (req.DetectionHint ?? "").Trim(),
                AmisVoucherType: (req.AmisVoucherType ?? "").Trim(),
                DebitAccount: req.DebitAccount.Trim(),
                CreditAccount: req.CreditAccount.Trim(),
                PartnerType: (req.PartnerType ?? "").Trim(),
                Keywords: (req.Keywords ?? "").Trim(),
                Notes: (req.Notes ?? "").Trim(),
                IsTemplate: false,
                IsActive: req.IsActive ?? true,
                UpdatedAtUtc: now);

            if (req.FailIfExists) MasterMatching.EnsureNewRule(c.Rules, code);
            var idx = c.Rules.FindIndex(x => x.RuleCode.Equals(code, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) c.Rules[idx] = dto;
            else c.Rules.Add(dto);

            c.LastUpdatedAtUtc = now;
            await SaveAsync(root, ct);
            return dto;
        }
        finally { _gate.Release(); }
    }

    public async Task<bool> DeleteRuleAsync(string companyTaxCode, string ruleCode, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var root = await LoadAsync(ct);
            var c = GetOrCreate(root, companyTaxCode);
            if (c.Rules.RemoveAll(r => r.RuleCode.Equals(ruleCode.Trim(), StringComparison.OrdinalIgnoreCase)) == 0) return false;
            c.LastUpdatedAtUtc = DateTime.UtcNow;
            await SaveAsync(root, ct);
            return true;
        }
        finally { _gate.Release(); }
    }

    public async Task<int> SeedDefaultRulesAsync(string companyTaxCode, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var root = await LoadAsync(ct);
            var c = GetOrCreate(root, companyTaxCode);
            var now = DateTime.UtcNow;
            int added = 0;

            foreach (var tpl in DefaultThlRules(now))
            {
                if (!c.Rules.Any(r => r.RuleCode.Equals(tpl.RuleCode, StringComparison.OrdinalIgnoreCase)))
                {
                    c.Rules.Add(tpl);
                    added++;
                }
            }

            if (added > 0)
            {
                c.LastUpdatedAtUtc = now;
                await SaveAsync(root, ct);
            }
            return added;
        }
        finally { _gate.Release(); }
    }

    public async Task<(List<MasterPartnerDto> Partners, List<MasterProjectDto> Projects)> GetPendingDeltasAsync(
        string companyTaxCode,
        IReadOnlyCollection<string>? partnerCodes = null,
        IReadOnlyCollection<string>? projectCodes = null,
        DateTime? before = null,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var root = await LoadAsync(ct);
            root.Companies.TryGetValue(companyTaxCode.Trim(), out var c);
            if (c == null) return ([], []);

            var pFilter = partnerCodes is { Count: > 0 } ? new HashSet<string>(partnerCodes, StringComparer.OrdinalIgnoreCase) : null;
            var prFilter = projectCodes is { Count: > 0 } ? new HashSet<string>(projectCodes, StringComparer.OrdinalIgnoreCase) : null;

            var partners = c.Partners
                .Where(p => p.SyncStatus == MasterSyncStatus.PendingAmis && MasterMatching.InDelta(p.UpdatedAtUtc, before) && (pFilter == null || pFilter.Contains(p.AmisCode)))
                .ToList();
            var projects = c.Projects
                .Where(p => p.SyncStatus == MasterSyncStatus.PendingAmis && MasterMatching.InDelta(p.UpdatedAtUtc, before) && (prFilter == null || prFilter.Contains(p.ProjectCode)))
                .ToList();

            return (partners, projects);
        }
        finally { _gate.Release(); }
    }

    public async Task<ConfirmAmisDeltaResultDto> ConfirmPendingDeltasAsync(
        string companyTaxCode,
        string period,
        string confirmedBy,
        IReadOnlyCollection<string>? partnerCodes,
        IReadOnlyCollection<string>? projectCodes,
        string? driveFileName,
        bool driveArchived,
        DateTime? before = null,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var root = await LoadAsync(ct);
            var c = GetOrCreate(root, companyTaxCode);
            var now = DateTime.UtcNow;
            var batch = $"DELTA_{period}";
            var pFilter = partnerCodes is { Count: > 0 } ? new HashSet<string>(partnerCodes, StringComparer.OrdinalIgnoreCase) : null;
            var prFilter = projectCodes is { Count: > 0 } ? new HashSet<string>(projectCodes, StringComparer.OrdinalIgnoreCase) : null;

            int promotedPartners = 0;
            for (int i = 0; i < c.Partners.Count; i++)
            {
                var p = c.Partners[i];
                if (p.SyncStatus == MasterSyncStatus.PendingAmis && MasterMatching.InDelta(p.UpdatedAtUtc, before) && (pFilter == null || pFilter.Contains(p.AmisCode)))
                {
                    c.Partners[i] = p with { SyncStatus = MasterSyncStatus.SyncedAmis, SourceBatch = batch, UpdatedAtUtc = now };
                    promotedPartners++;
                }
            }

            int promotedProjects = 0;
            for (int i = 0; i < c.Projects.Count; i++)
            {
                var pr = c.Projects[i];
                if (pr.SyncStatus == MasterSyncStatus.PendingAmis && MasterMatching.InDelta(pr.UpdatedAtUtc, before) && (prFilter == null || prFilter.Contains(pr.ProjectCode)))
                {
                    c.Projects[i] = pr with { SyncStatus = MasterSyncStatus.SyncedAmis, SourceBatch = batch, UpdatedAtUtc = now };
                    promotedProjects++;
                }
            }

            if (promotedPartners > 0 || promotedProjects > 0)
            {
                c.DeltaHistory.Add(new MasterDeltaHistoryDto(
                    BatchId: Guid.NewGuid().ToString("N")[..10],
                    Period: period,
                    PromotedPartners: promotedPartners,
                    PromotedProjects: promotedProjects,
                    ConfirmedBy: confirmedBy,
                    DriveFileName: driveFileName,
                    ConfirmedAtUtc: now));
                c.LastUpdatedAtUtc = now;
                await SaveAsync(root, ct);
            }

            return new ConfirmAmisDeltaResultDto(period, promotedPartners, promotedProjects, driveFileName, driveArchived, now);
        }
        finally { _gate.Release(); }
    }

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

    internal static List<MasterAccountingRuleDto> DefaultThlRulesStatic(DateTime now) => DefaultThlRules(now);

    private static List<MasterAccountingRuleDto> DefaultThlRules(DateTime now) =>
    [
        new("BH01", "Bán hàng", "Doanh thu dịch vụ / quyết toán công trình", "HĐ bán ra quyết toán, cung cấp dịch vụ", "Bán dịch vụ (DV)", "131", "5113", "Khách hàng", "QUYET TOAN, THI CONG, DICH VU", "Mẫu chuẩn TT133 xây dựng THL", true, true, now),
        new("BH02", "Bán hàng", "Thuế GTGT đầu ra", "Đi kèm hóa đơn bán ra chịu thuế", "Bán dịch vụ (DV)", "131", "33311", "Khách hàng", "VAT DAU RA, THUE GTGT", "Mẫu chuẩn TT133 xây dựng THL", true, true, now),
        new("BH03", "Ngân hàng", "Thu tiền khách hàng qua ngân hàng", "Sao kê ghi Có từ khách hàng", "Thu tiền gửi (BC)", "1121", "131", "Khách hàng", "THANH TOAN, TAM UNG, HD", "Mẫu chuẩn TT133 xây dựng THL", true, true, now),
        new("GV03", "Mua hàng", "Vật tư mua đưa thẳng ra công trình", "HĐ mua vào vật tư, sắt thép, gỗ, thiết bị gắn mã công trình A3", "Mua dịch vụ / Hàng hóa", "1541", "331", "Nhà cung cấp", "VAT TU, SAT THEP, GO, SON, DEN, BIEN HIEU, THIET BI", "Bắt buộc gắn mã công trình A3", true, true, now),
        new("GV04", "Mua hàng", "Nhân công khoán / thầu phụ thi công", "HĐ mua vào nhân công, thầu phụ, thi công gắn mã công trình A3", "Mua dịch vụ", "1542", "331", "Nhà cung cấp", "NHAN CONG, THAU PHU, THI CONG, LAP DAT, PHA DO", "Bắt buộc gắn mã công trình A3; cá nhân khấu trừ 331/3335", true, true, now),
        new("GV07", "Mua hàng", "Chi phí chung công trình (thuê máy, vận chuyển, kiểm định)", "HĐ vận chuyển, cẩu, thuê máy, kiểm định gắn mã công trình A3", "Mua dịch vụ", "1543", "331", "Nhà cung cấp", "VAN CHUYEN, THUE MAY, KIEM DINH, CAU, XE TAI", "Bắt buộc gắn mã công trình A3", true, true, now),
        new("GV08", "Khóa sổ", "Tập hợp chi phí dở dang cuối kỳ", "Cuối tháng kết chuyển 1541/1542/1543 sang 1545 theo công trình", "Chứng từ NVK", "1545", "1541", "Công trình", "TAP HOP GIA THANH", "Theo từng mã công trình A3", true, true, now),
        new("GV09", "Khóa sổ", "Kết chuyển giá vốn khi xuất HĐ nghiệm thu/quyết toán", "Đúng ngày xuất HĐ bán ra", "Chứng từ NVK", "632", "1545", "Công trình", "KET CHUYEN GIA VON", "Cấm ghi thẳng 632/331 hoặc 632/152", true, true, now),
        new("CP01", "Mua hàng", "Chi phí văn phòng không thuộc công trình", "HĐ điện, nước, cước internet, văn phòng phẩm, phần mềm", "Mua dịch vụ", "6422", "331", "Nhà cung cấp", "DIEN, NUOC, INTERNET, VPP, PHAN MEM, DIEN THOAI, KE TOAN", "Không gắn mã công trình; gắn DC nếu dùng chung", true, true, now),
        new("CP02", "Mua hàng", "Chi phí quảng cáo & tiếp thị trực tuyến", "HĐ Google Ads, Facebook Ads, Zalo Business, quảng cáo", "Mua dịch vụ", "64217", "331", "Nhà cung cấp", "QUANG CAO, GOOGLE ADS, ZALO BUSINESS, MARKETING, FACEBOOK", "Chi phí bán hàng / quảng cáo dùng chung DC", true, true, now),
        new("CP03", "Mua hàng", "Sách, in ấn, khắc dấu & tài liệu văn phòng", "HĐ in tài liệu, mua sách, khắc dấu, bao thư, giấy photo", "Mua dịch vụ", "64223", "331", "Nhà cung cấp", "IN TAI LIEU, IN AN, KHAC DAU, BAO THU, GIAY PHOTO, SACH", "Đồ dùng văn phòng dùng chung DC", true, true, now),
        new("CP04", "Mua hàng", "Dịch vụ mua ngoài, tiếp khách, vận chuyển & thuê văn phòng", "HĐ ăn uống, cước Grab, thuê văn phòng, thuê máy chủ VPS, tên miền, vé máy bay, tư vấn", "Mua dịch vụ", "64227", "331", "Nhà cung cấp", "DICH VU AN UONG, CUOC PHI VAN CHUYEN, CUOC VAN CHUYEN, THUE VAN PHONG, THUE MAY CHU, VPS, TEN MIEN, VE MAY BAY, PHONG NGHI, DICH VU TU VAN, VIEN THONG", "Dịch vụ mua ngoài quản lý dùng chung DC", true, true, now),
        new("TC01", "Mua hàng", "Chi phí lãi vay phải trả", "HĐ lãi vay theo hợp đồng vay vốn", "Mua dịch vụ", "6352", "331", "Nhà cung cấp", "LAI VAY THANG, LAI VAY QUY, HOP DONG VAY", "Chi phí tài chính KCT", true, true, now),
        new("TC02", "Bán hàng", "Doanh thu lãi cho vay", "HĐ đầu ra thu lãi cho vay theo hợp đồng nguyên tắc", "Bán dịch vụ (DV)", "131", "5153", "Khách hàng", "LAI VAY THANG, LAI CHO VAY, HDNT", "Doanh thu tài chính không chịu thuế (5153)", true, true, now),
        new("TH02", "Thuế", "Phân bổ thuế GTGT đầu vào dùng chung", "HĐ dùng chung (DC) khi có doanh thu không chịu thuế 5153", "Chứng từ NVK", "64228", "1331", "Thuế", "PHAN BO VAT, KHONG DUOC KHAU TRU", "Tính tự động tại tab PB VAT", true, true, now),
        new("NH01", "Ngân hàng", "Phí dịch vụ ngân hàng", "Sao kê ghi Nợ phí chuyển khoản, quản lý TK, SMS", "Chi tiền gửi (UNC)", "6422", "1121", "Ngân hàng", "PHI CHUYEN KHOAN, PHI QUAN LY, SMS", "Mẫu chuẩn TT133 xây dựng THL", true, true, now),
        new("NH02", "Ngân hàng", "Lãi tiền gửi / lãi cho vay", "Sao kê ghi Có lãi tiền gửi không kỳ hạn / lãi cho vay", "Thu tiền gửi (BC)", "1121", "515", "Ngân hàng", "LAI TIEN GUI, TRA LAI, LAI VAY", "Mẫu chuẩn TT133 xây dựng THL", true, true, now),
        new("NH03", "Ngân hàng", "Thanh toán tiền cho nhà cung cấp", "Sao kê ghi Nợ chuyển khoản trả NCC", "Chi tiền gửi (UNC)", "331", "1121", "Nhà cung cấp", "THANH TOAN, TRA TIEN, TT HD", "Mẫu chuẩn TT133 xây dựng THL", true, true, now),
        new("LG01", "Lương & BHXH", "Hạch toán chi phí lương bộ phận quản lý", "Bảng lương tháng Bước 3", "Chứng từ NVK", "6422", "334", "Nhân viên", "LUONG, BANG LUONG", "Mẫu chuẩn TT133 xây dựng THL", true, true, now),
        new("LG02", "Lương & BHXH", "Khấu trừ thuế TNCN phải nộp", "Bảng lương / khoán nhân công cá nhân", "Chứng từ NVK", "331", "3335", "Nhân viên", "THUE TNCN, KHAU TRU TNCN", "Mẫu chuẩn TT133 xây dựng THL", true, true, now)
    ];
}
