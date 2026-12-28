using System.Text.RegularExpressions;
using AmisAssistant.Server.Modules.AccountingFlow.Contracts;
using AmisAssistant.Server.Modules.Bank.Contracts;
using AmisAssistant.Server.Modules.MasterDataV2.Application;
using FdiEInvoice.Core.Models;
using static AmisAssistant.Server.Modules.AccountingFlow.Contracts.Step5SourceType;

namespace AmisAssistant.Server.Modules.AccountingFlow.Application;

public sealed partial class Step6ExportService
{
    private sealed record AmisDetails(byte[] Receipts, byte[] Payments, byte[] Transfers, byte[] Purchases, byte[] Tools,
        byte[] Sales, byte[] Journal);

    private sealed class ExportRules
    {
        public string ToolAccount { get; set; } = "242";
        public string ToolExpenseAccount { get; set; } = "64223";
        public string ServiceCode { get; set; } = "DV001";
        public string SaleItemCode { get; set; } = "TV";
        public string ToolUnit { get; set; } = "";
        public int ToolMonths { get; set; } = 12;
        public string[]? ToolKeywords { get; set; }
        public static readonly string[] DefaultToolKeywords =
            ["BAN PHIM", "KEYBOARD", "CHUOT", "MOUSE", "MAN HINH", "MONITOR", "LAPTOP", "MAY TINH", "MAY IN", "TAI NGHE", "GHE"];
    }

    private async Task<AmisDetails> BuildAmisDetailsAsync(string mst, int year, int month,
        List<Step5EntryDto> active, Step5PeriodSnapshotDto snap, CancellationToken ct)
    {
        var rules = configuration?.GetSection($"AmisExport:Companies:{mst}").Get<ExportRules>() ?? new();
        rules.ToolKeywords = (rules.ToolKeywords ?? ExportRules.DefaultToolKeywords).Select(Words).ToArray();
        var purchases = active.Where(e => e.SourceType == InvoicePurchase).ToList();
        var sold = active.Where(e => e.SourceType == InvoiceSold).ToList();
        var invoices = new Dictionary<string, FdiInvoiceEntity>();
        var start = new DateTime(year, month, 1);
        foreach (var (type, entries) in new[] { ("PURCHASE", purchases), ("SOLD", sold) })
        {
            var pending = entries.Select(e => e.SourceId).ToHashSet();
            if (invoiceRepo == null || pending.Count == 0) continue;
            var filter = new InvoiceFilter { CompanyTaxCode = mst, InvoiceType = type,
                DateFrom = start, DateTo = start.AddMonths(1).AddDays(-1), Limit = 500 };
            while (pending.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var (page, count) = await invoiceRepo.QueryInvoicesAsync(filter, includeLines: true);
                foreach (var inv in page)
                    if (inv.CompanyTaxCode == mst && inv.InvoiceType == type && pending.Remove(inv.Id))
                        invoices[inv.Id] = inv;
                filter.Offset += page.Count;
                if (page.Count == 0 || filter.Offset >= count) break;
            }
        }

        var master = await masterRepo.GetSnapshotAsync(mst, ct);
        var accounts = new Dictionary<string, string>();
        var bankNames = new Dictionary<string, string>();
        var transactions = new Dictionary<string, BankTransactionRowDto>();
        if (bankRepo != null)
        {
            foreach (var acc in await bankRepo.GetAccountsAsync(mst, ct))
                if (acc.CompanyTaxCode == mst && acc.AccountNumber.Length > 0)
                {
                    accounts[acc.AccountNumber] = acc.GlAccountCode;
                    bankNames[acc.AccountNumber] = First(acc.BankName, acc.BankCode);
                }
            foreach (var tx in await bankRepo.GetTransactionsAsync(mst, year: year, month: month, limit: Step5ClassificationService.MaxRows, ct: ct))
                if (tx.CompanyTaxCode == mst) transactions[tx.Id] = tx;
        }
        foreach (var acc in master.BankAccounts.Where(a => a.AccountNumber.Length > 0))
        {
            accounts[acc.AccountNumber] = First(acc.GlAccount, accounts.GetValueOrDefault(acc.AccountNumber));
            bankNames[acc.AccountNumber] = First(acc.BankName, bankNames.GetValueOrDefault(acc.AccountNumber));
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
            banks.Add(new(e, tx, account, First(gl, current), bankNames.GetValueOrDefault(account, "")));
        }
        banks = FlagMixedLedgerAccounts(banks);

        var receipts = new List<BankVoucher>();
        var payments = new List<BankVoucher>();
        using var transfers = new AmisSheet("Chuyen tien noi bo",
            $"CHUYỂN TIỀN NỘI BỘ THÁNG {month:D2}/{year} – nhập tay trong AMIS: Tiền gửi > Chi tiền ▾ > Chuyển tiền nội bộ (Nợ TK nhận / Có TK chuyển)",
            2, TransferHeaders);
        WriteBankRows(banks, purchases, invoices, transfers, receipts, payments);
        var (services, tools) = RenderPurchases(purchases, invoices, rules, year, month);
        return new(RenderReceipts(NumberVouchers(receipts, true, month)),
            RenderPayments(NumberVouchers(payments, false, month)), transfers.Bytes(), services, tools,
            RenderSales(sold.Where(e => !IsLoanInterest(e)).ToList(), invoices, rules, month),
            RenderJournal(sold.Where(IsLoanInterest).ToList(), active.Where(e => e.SourceType == Payroll).ToList(), snap));
    }

    private static bool Automatic(Step5EntryDto e) =>
        e.Status != Step5EntryStatus.ManuallyEdited && e.MatchOrigin is "DEFAULT" or "BUILTIN" or "";

    private static string First(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "";
    private static string Words(string? text) => Regex.Replace(AmisMasterExcelParser.Norm(text), "[^A-Z0-9]+", " ").Trim();
    private static bool Has(string text, params string[] phrases) =>
        phrases.Any(p => p.Length > 0 && (" " + text + " ").Contains(" " + p + " ", StringComparison.Ordinal));
}
