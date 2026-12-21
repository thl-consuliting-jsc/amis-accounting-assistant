using System.Text.Json;
using AmisAssistant.Server.Modules.CFlow.Contracts;
using AmisAssistant.Server.Modules.CFlow.Domain;

namespace AmisAssistant.Server.Modules.CFlow.Infrastructure;

public sealed class LocalJsonCFlowRepository : ICFlowRepository
{
    private readonly string _filePath;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private sealed class StoreState
    {
        public Dictionary<string, ProjectRowDto> Projects { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, ProjectAliasRowDto> Aliases { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, ContractRowDto> Contracts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, ContractMilestoneRowDto> Milestones { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, DocumentProjectLinkRowDto> Links { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, AiTrainingSampleRowDto> TrainingSamples { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public LocalJsonCFlowRepository(string? filePath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath)
            ? Path.Combine(AppContext.BaseDirectory, "Data", "cflow_contracts_store.json")
            : filePath;
    }

    public string BackendName => "LOCAL_JSON";

    public Task EnsureSchemaAsync(CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        return Task.CompletedTask;
    }

    public async Task<IReadOnlyList<ProjectRowDto>> GetProjectsAsync(string companyTaxCode, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var st = await LoadAsync(ct);
            return st.Projects.Values
                .Where(p => Eq(p.CompanyTaxCode, companyTaxCode))
                .OrderByDescending(p => p.Year).ThenBy(p => p.ProjectCode, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        finally { _gate.Release(); }
    }

    public async Task UpsertProjectAsync(ProjectRowDto project, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var st = await LoadAsync(ct);
            st.Projects[$"{project.CompanyTaxCode}:{project.ProjectCode}"] = project;
            await SaveAsync(st, ct);
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<ProjectAliasRowDto>> GetProjectAliasesAsync(string companyTaxCode, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var st = await LoadAsync(ct);
            return st.Aliases.Values.Where(a => Eq(a.CompanyTaxCode, companyTaxCode)).ToList();
        }
        finally { _gate.Release(); }
    }

    public async Task UpsertProjectAliasAsync(ProjectAliasRowDto alias, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var st = await LoadAsync(ct);
            st.Aliases[alias.Id] = alias;
            await SaveAsync(st, ct);
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<ContractRowDto>> GetContractsAsync(string companyTaxCode, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var st = await LoadAsync(ct);
            return st.Contracts.Values
                .Where(c => Eq(c.CompanyTaxCode, companyTaxCode))
                .OrderByDescending(c => c.ContractDate ?? c.CreatedAtUtc)
                .ToList();
        }
        finally { _gate.Release(); }
    }

    public async Task<ContractRowDto?> FindContractByNoAsync(string companyTaxCode, string normalizedContractNo, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(normalizedContractNo)) return null;
        await _gate.WaitAsync(ct);
        try
        {
            var st = await LoadAsync(ct);
            return st.Contracts.Values.FirstOrDefault(c =>
                Eq(c.CompanyTaxCode, companyTaxCode) &&
                Eq(ContractValidator.NormalizeContractNo(c.ContractNo), normalizedContractNo));
        }
        finally { _gate.Release(); }
    }

    public async Task UpsertContractAsync(ContractRowDto contract, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var st = await LoadAsync(ct);
            st.Contracts[contract.Id] = contract;
            await SaveAsync(st, ct);
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<ContractMilestoneRowDto>> GetMilestonesAsync(string companyTaxCode, string? contractId = null, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var st = await LoadAsync(ct);
            return st.Milestones.Values
                .Where(m => Eq(m.CompanyTaxCode, companyTaxCode) && (string.IsNullOrWhiteSpace(contractId) || Eq(m.ContractId, contractId)))
                .OrderByDescending(m => m.DocDate ?? m.CreatedAtUtc)
                .ToList();
        }
        finally { _gate.Release(); }
    }

    public async Task UpsertMilestoneAsync(ContractMilestoneRowDto milestone, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var st = await LoadAsync(ct);
            st.Milestones[milestone.Id] = milestone;
            await SaveAsync(st, ct);
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<DocumentProjectLinkRowDto>> GetLinksAsync(string companyTaxCode, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var st = await LoadAsync(ct);
            return st.Links.Values.Where(l => Eq(l.CompanyTaxCode, companyTaxCode)).ToList();
        }
        finally { _gate.Release(); }
    }

    public async Task UpsertLinkAsync(DocumentProjectLinkRowDto link, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var st = await LoadAsync(ct);
            st.Links[link.Id] = link;
            await SaveAsync(st, ct);
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<AiTrainingSampleRowDto>> GetTrainingSamplesAsync(string companyTaxCode, bool onlyVerified = false, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var st = await LoadAsync(ct);
            return st.TrainingSamples.Values
                .Where(s => Eq(s.CompanyTaxCode, companyTaxCode) && (!onlyVerified || s.IsVerified))
                .OrderByDescending(s => s.VerifiedAtUtc ?? s.CreatedAtUtc)
                .ToList();
        }
        finally { _gate.Release(); }
    }

    public async Task UpsertTrainingSampleAsync(AiTrainingSampleRowDto sample, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var st = await LoadAsync(ct);
            st.TrainingSamples[sample.SampleId] = sample;
            await SaveAsync(st, ct);
        }
        finally { _gate.Release(); }
    }

    private StoreState? snapshot;

    public async Task RunBatchAsync(Func<ICFlowRepository,Task> action, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var state = File.Exists(_filePath)
                ? JsonSerializer.Deserialize<StoreState>(await File.ReadAllTextAsync(_filePath,ct))
                    ?? throw new InvalidDataException("Không đọc được kho hợp đồng.")
                : new StoreState();
            await action(new LocalJsonCFlowRepository(_filePath) { snapshot=state });
            await SaveAsync(state,ct);
        }
        finally { _gate.Release(); }
    }

    private async Task<StoreState> LoadAsync(CancellationToken ct)
    {
        if (snapshot!=null) return snapshot;
        await EnsureSchemaAsync(ct);
        if (!File.Exists(_filePath)) return new StoreState();
        try
        {
            var json = await File.ReadAllTextAsync(_filePath, ct);
            return JsonSerializer.Deserialize<StoreState>(json) ?? new StoreState();
        }
        catch
        {
            return new StoreState();
        }
    }

    private async Task SaveAsync(StoreState state, CancellationToken ct)
    {
        if (snapshot!=null) return;
        await EnsureSchemaAsync(ct);
        var tmp = _filePath + ".tmp";
        await File.WriteAllTextAsync(tmp, JsonSerializer.Serialize(state), ct);
        File.Move(tmp, _filePath, overwrite: true);
    }

    private static bool Eq(string? a, string? b) =>
        string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
}
