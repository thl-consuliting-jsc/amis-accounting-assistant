using System.Text.Json.Nodes;
using AmisAssistant.Server.Modules.Bank.Infrastructure;
using AmisAssistant.Server.Modules.FdiEInvoice.Contracts;
using AmisAssistant.Server.Modules.Identity.Infrastructure;

namespace AmisAssistant.Server.Modules.Bank.Application;

public sealed class BankSnapshotStreams(IBankStatementRepository repo) : IDriveSnapshotStreams
{
    public async Task<IReadOnlyDictionary<string, JsonObject>> BuildAsync(string taxCode, CancellationToken ct)
    {
        var snap = await repo.BuildSyncSnapshotAsync(taxCode, ct);
        return new Dictionary<string, JsonObject>
        {
            [ETaxClientStreamKeys.BankAccounts] = SnapshotStream.Replace(snap.Accounts, snap.Revision),
            [ETaxClientStreamKeys.BankStatements] = SnapshotStream.Replace(snap.Statements, snap.Revision),
            [ETaxClientStreamKeys.BankTransactions] = SnapshotStream.Replace(snap.Transactions, snap.Revision)
        };
    }
}
