using System.Text.Json.Nodes;
using AmisAssistant.Server.Modules.CFlow.Infrastructure;
using AmisAssistant.Server.Modules.FdiEInvoice.Contracts;
using AmisAssistant.Server.Modules.Identity.Infrastructure;

namespace AmisAssistant.Server.Modules.CFlow.Application;

public sealed class ContractSnapshotStreams(ICFlowRepository repo) : IDriveSnapshotStreams
{
    public async Task<IReadOnlyDictionary<string, JsonObject>> BuildAsync(string taxCode, CancellationToken ct)
    {
        // Chữ đọc từ bản scan rất dài và chỉ dùng để dạy AI, không cần trên trình duyệt.
        var contracts = (await repo.GetContractsAsync(taxCode, ct)).Select(c => c with { AiRawJson = "{}" }).ToList();
        return new Dictionary<string, JsonObject>
        {
            [ETaxClientStreamKeys.Contracts] = SnapshotStream.Replace(contracts),
            [ETaxClientStreamKeys.ContractMilestones] = SnapshotStream.Replace(await repo.GetMilestonesAsync(taxCode, null, ct))
        };
    }
}
