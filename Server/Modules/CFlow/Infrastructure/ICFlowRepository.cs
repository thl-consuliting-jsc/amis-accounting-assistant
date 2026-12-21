using AmisAssistant.Server.Modules.CFlow.Contracts;

namespace AmisAssistant.Server.Modules.CFlow.Infrastructure;

public interface ICFlowRepository
{
    Task RunBatchAsync(Func<ICFlowRepository,Task> action, CancellationToken ct);
    string BackendName { get; }
    Task EnsureSchemaAsync(CancellationToken ct = default);

    Task<IReadOnlyList<ProjectRowDto>> GetProjectsAsync(string companyTaxCode, CancellationToken ct = default);
    Task UpsertProjectAsync(ProjectRowDto project, CancellationToken ct = default);

    Task<IReadOnlyList<ProjectAliasRowDto>> GetProjectAliasesAsync(string companyTaxCode, CancellationToken ct = default);
    Task UpsertProjectAliasAsync(ProjectAliasRowDto alias, CancellationToken ct = default);

    Task<IReadOnlyList<ContractRowDto>> GetContractsAsync(string companyTaxCode, CancellationToken ct = default);
    Task<ContractRowDto?> FindContractByNoAsync(string companyTaxCode, string normalizedContractNo, CancellationToken ct = default);
    Task UpsertContractAsync(ContractRowDto contract, CancellationToken ct = default);

    Task<IReadOnlyList<ContractMilestoneRowDto>> GetMilestonesAsync(string companyTaxCode, string? contractId = null, CancellationToken ct = default);
    Task UpsertMilestoneAsync(ContractMilestoneRowDto milestone, CancellationToken ct = default);

    Task<IReadOnlyList<DocumentProjectLinkRowDto>> GetLinksAsync(string companyTaxCode, CancellationToken ct = default);
    Task UpsertLinkAsync(DocumentProjectLinkRowDto link, CancellationToken ct = default);

    Task<IReadOnlyList<AiTrainingSampleRowDto>> GetTrainingSamplesAsync(string companyTaxCode, bool onlyVerified = false, CancellationToken ct = default);
    Task UpsertTrainingSampleAsync(AiTrainingSampleRowDto sample, CancellationToken ct = default);
}
