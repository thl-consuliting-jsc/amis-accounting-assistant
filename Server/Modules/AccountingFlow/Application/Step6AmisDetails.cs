using System.Text.RegularExpressions;
using AmisAssistant.Server.Modules.AccountingFlow.Contracts;
using AmisAssistant.Server.Modules.Bank.Contracts;
using AmisAssistant.Server.Modules.MasterDataV2.Application;
using FdiEInvoice.Core.Models;
using static AmisAssistant.Server.Modules.AccountingFlow.Contracts.Step5SourceType;

namespace AmisAssistant.Server.Modules.AccountingFlow.Application;

public sealed partial class Step6ExportService
{
    private sealed record AmisDetails(byte[] Receipts, byte[] Payments, byte[] Transfers, byte[] Purchases, byte[] Tools);

    private sealed class ExportRules
    {
        public string ToolAccount { get; set; } = "242";
        public string ToolExpenseAccount { get; set; } = "";
        public string ToolUnit { get; set; } = "";
        public int ToolMonths { get; set; } = 12;
        public string[]? ToolKeywords { get; set; }
        public static readonly string[] DefaultToolKeywords =
            ["BAN PHIM", "KEYBOARD", "CHUOT", "MOUSE", "MAN HINH", "MONITOR", "LAPTOP", "MAY TINH", "MAY IN", "TAI NGHE", "GHE"];
    }

    private async Task<AmisDetails> BuildAmisDetailsAsync(string mst, int year, int month,
        List<Step5EntryDto> active, CancellationToken ct)
    {
        var rules = configuration?.GetSection($"AmisExport:Companies:{mst}").Get<ExportRules>() ?? new();
        rules.ToolKeywords = (rules.ToolKeywords ?? ExportRules.DefaultToolKeywords).Select(Words).ToArray();
        var purchases = active.Where(e => e.SourceType == InvoicePurchase).ToList();
        var pending = purchases.Select(e => e.SourceId).ToHashSet();
        var invoices = new Dictionary<string, FdiInvoiceEntity>();
        var start = new DateTime(year, month, 1);
        if (invoiceRepo != null && pending.Count > 0)
        {
            var filter = new InvoiceFilter { CompanyTaxCode = mst, InvoiceType = "PURCHASE",
                DateFrom = start, DateTo = start.AddMonths(1).AddDays(-1), Limit = 500 };
            while (pending.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var (page, count) = await invoiceRepo.QueryInvoicesAsync(filter, includeLines: true);
                foreach (var inv in page)
                    if (inv.CompanyTaxCode == mst && inv.InvoiceType == "PURCHASE" && pending.Remove(inv.Id))
                        invoices.Add(inv.Id, inv);
                filter.Offset += page.Count;
                if (page.Count == 0 || filter.Offset >= count) break;
            }
        }

        var master = await masterRepo.GetSnapshotAsync(mst, ct);
        var accounts = new Dictionary<string, string>();
        var transactions = new Dictionary<string, BankTransactionRowDto>();
        if (bankRepo != null)
        {
            foreach (var acc in await bankRepo.GetAccountsAsync(mst, ct))
                if (acc.CompanyTaxCode == mst && acc.AccountNumber.Length > 0)
                    accounts[acc.AccountNumber] = acc.GlAccountCode;
            foreach (var tx in await bankRepo.GetTransactionsAsync(mst, year: year, month: month, limit: 5000, ct: ct))
                if (tx.CompanyTaxCode == mst) transactions[tx.Id] = tx;
        }
        foreach (var acc in master.BankAccounts.Where(a => a.AccountNumber.Length > 0))
        {
            accounts[acc.AccountNumber] = First(acc.GlAccount, accounts.GetValueOrDefault(acc.AccountNumber));
        }

        var banks = new List<BankLine>();
        foreach (var e in active.Where(x => x.SourceType is BankIn or BankOut))
        {
            var tx = transactions.GetValueOrDefault(e.SourceId);
            var account = tx?.AccountNumber ?? "";
            var gl = accounts.GetValueOrDefault(account);
            var current = e.SourceType == BankIn ? e.DebitAccount : e.CreditAccount;
            if (!Automatic(e) || !string.IsNullOrEmpty(e.SourceType == BankIn ? tx?.DebitGlAccount : tx?.CreditGlAccount)
                || current != "1121") gl = current;
            banks.Add(new(e, tx, account, First(gl, current)));
        }

        var receipts = new List<Step5EntryDto>();
        var payments = new List<Step5EntryDto>();
        var services = new List<Step5EntryDto>();
        using var transfers = new AmisSheet("Chuyen tien noi bo", 8, TransferHeaders, 9);
        using var tools = new AmisSheet("Ghi tang CCDC", 3, ToolHeaders, 7, 8, 10);
        WriteBankRows(banks, purchases, invoices, transfers, receipts, payments);
        WritePurchases(purchases, invoices, rules, services, tools, year, month);
        return new(RenderBankVoucherWorkbook("Phieu thu tien gui", receipts),
            RenderBankVoucherWorkbook("Phieu chi tien gui", payments), transfers.Bytes(),
            RenderInvoiceVoucherWorkbook("Mua dich vu", services), tools.Bytes());
    }

    private static bool Automatic(Step5EntryDto e) =>
        e.Status != Step5EntryStatus.ManuallyEdited && e.MatchOrigin is "DEFAULT" or "BUILTIN" or "";

    private static string First(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "";
    private static string Words(string? text) => Regex.Replace(AmisMasterExcelParser.Norm(text), "[^A-Z0-9]+", " ").Trim();
    private static bool Has(string text, params string[] phrases) =>
        phrases.Any(p => p.Length > 0 && (" " + text + " ").Contains(" " + p + " ", StringComparison.Ordinal));
}
