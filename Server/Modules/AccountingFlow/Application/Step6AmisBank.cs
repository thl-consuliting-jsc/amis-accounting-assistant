using AmisAssistant.Server.Modules.AccountingFlow.Contracts;
using AmisAssistant.Server.Modules.Bank.Contracts;
using FdiEInvoice.Core.Models;
using static AmisAssistant.Server.Modules.AccountingFlow.Contracts.Step5SourceType;

namespace AmisAssistant.Server.Modules.AccountingFlow.Application;

public sealed partial class Step6ExportService
{
    private sealed record BankLine(Step5EntryDto Entry, BankTransactionRowDto? Tx, string Account, string Gl)
    {
        public string Ref => Tx?.RefNo ?? "";
        public string Text { get; } = Words(Entry.Description);
        public bool IsFee => Has(Text, "PHI GIAO DICH", "PHI DICH VU", "PHI THE", "PHI THANH TOAN", "VAT", "FEE");
        public bool IsCard => Has(Text, "THE", "CARD", "POS", "VISA", "MASTERCARD");
        public bool Internal => Has(Text, "CHUYEN TIEN NOI BO", "CHUYEN KHOAN NOI BO", "CHUYEN NOI BO", "CTNB")
            || Has(Words(Entry.AmisVoucherType), "NOI BO")
            || (Entry.DebitAccount.StartsWith("112") && Entry.CreditAccount.StartsWith("112"));
    }

    private static bool Pairable(BankLine paid, BankLine received)
    {
        if (paid.Account == "" || received.Account == "" || paid.Account == received.Account ||
            paid.Tx == null || received.Tx == null || paid.Tx.CurrencyCode != received.Tx.CurrencyCode ||
            paid.IsFee || received.IsFee || paid.Entry.TotalAmount <= 0) return false;
        bool Matches(BankLine a, BankLine b) =>
            a.Tx!.CounterpartyAccount == b.Account || (b.Account.Length >= 6 && Has(a.Text, b.Account));
        // Explicit postings must agree on both legs. A description cannot override the accountant.
        bool Compatible(BankLine b) => Automatic(b.Entry) ||
            (b.Entry.DebitAccount == received.Gl && b.Entry.CreditAccount == paid.Gl);
        if (!Compatible(paid) || !Compatible(received)) return false;
        if ((!string.IsNullOrWhiteSpace(paid.Tx.CounterpartyAccount) && paid.Tx.CounterpartyAccount != received.Account)
            || (!string.IsNullOrWhiteSpace(received.Tx.CounterpartyAccount) && received.Tx.CounterpartyAccount != paid.Account))
            return false;
        return Matches(paid, received) || Matches(received, paid) ||
            (paid.Internal && received.Internal) ||
            ((paid.Internal || received.Internal) && paid.Ref.Length > 0 && paid.Ref == received.Ref);
    }

    private static void WriteBankRows(List<BankLine> banks, List<Step5EntryDto> purchases,
        Dictionary<string, FdiInvoiceEntity> invoices, AmisSheet transfers, List<Step5EntryDto> receipts, List<Step5EntryDto> payments)
    {
        var byAmount = banks.Where(x => x.Entry.SourceType == BankIn)
            .ToLookup(x => (x.Entry.DocDate, x.Entry.TotalAmount));
        var pairs = (from paid in banks where paid.Entry.SourceType == BankOut
                     from received in byAmount[(paid.Entry.DocDate, paid.Entry.TotalAmount)]
                     where Pairable(paid, received) select (paid, received)).ToList();
        var possible = pairs.SelectMany(p => new[] { p.paid, p.received }).ToLookup(x => x.Entry.EntryId);
        var matched = new HashSet<string>();
        foreach (var (paid, received) in pairs)
        {
            if (possible[paid.Entry.EntryId].Count() != 1 || possible[received.Entry.EntryId].Count() != 1) continue;
            matched.Add(paid.Entry.EntryId);
            matched.Add(received.Entry.EntryId);
            transfers.Add(paid.Entry.DocDate, received.Entry.DocDate, paid.Entry.DocNumber, paid.Account,
                received.Account, $"{paid.Entry.Description} / {received.Entry.Description}", received.Gl,
                paid.Gl, paid.Entry.TotalAmount, First(paid.Entry.ProjectCode, received.Entry.ProjectCode),
                received.Entry.DocNumber);
        }

        var feeCandidates = purchases.Select(e => (Entry: e, Text: Words(e.Description + " " +
            string.Join(" ", invoices.GetValueOrDefault(e.SourceId)?.Lines.Select(l => l.Ten) ?? []))))
            .Where(f => f.Entry.TotalAmount > 0 && Has(f.Text, "PHI", "FEE") && Has(f.Text, "THE", "CARD", "POS", "VISA", "MASTERCARD"))
            .ToLookup(f => f.Entry.DocDate);
        var paymentsByDay = banks.Where(b => b.Entry.SourceType == BankOut).ToLookup(b => b.Entry.DocDate);
        var candidates = new List<(BankLine Bank, Step5EntryDto Fee)>();
        foreach (var b in banks.Where(x => x.Entry.SourceType == BankOut && x.IsCard && !x.IsFee
                     && !x.Internal && !matched.Contains(x.Entry.EntryId)
                     && x.Entry.Status != Step5EntryStatus.ManuallyEdited && x.Entry.MatchOrigin != "MANUAL"
                     && (x.Tx?.CurrencyCode is null or "" or "VND")))
        {
            var e = b.Entry;
            foreach (var f in feeCandidates[e.DocDate])
            {
                if (string.IsNullOrWhiteSpace(f.Entry.PartnerCode) || string.IsNullOrWhiteSpace(f.Entry.CreditAccount) ||
                    f.Entry.TotalAmount >= e.TotalAmount || !FeeReferenceMatches(b, f.Text)) continue;
                if (paymentsByDay[e.DocDate].Any(x => x.Account == b.Account && (x.IsFee || Has(x.Text, "PHI")) && x != b &&
                    ((b.Ref.Length > 0 && x.Ref == b.Ref) || x.Entry.TotalAmount == f.Entry.TotalAmount ||
                    x.Text.Contains(b.Text, StringComparison.Ordinal)))) continue;
                candidates.Add((b, f.Entry));
            }
        }
        var byBank = candidates.ToLookup(x => x.Bank.Entry.EntryId);
        var byFee = candidates.ToLookup(x => x.Fee.EntryId);
        foreach (var b in banks)
        {
            var e = b.Entry;
            if (matched.Contains(e.EntryId)) continue;
            var note = b.Internal || possible.Contains(e.EntryId) ? "Chưa ghép được chuyển nội bộ, kiểm tra trước khi nhập" : "";
            if (e.SourceType == BankIn)
            {
                receipts.Add(e with { DebitAccount = b.Gl, Description = Annotate(e.Description, note) });
                continue;
            }

            void Pay(decimal amount, string code, string name, string debit, string description, string warning) =>
                payments.Add(e with { PartnerCode = code, PartnerName = name, DebitAccount = debit,
                    CreditAccount = b.Gl, TotalAmount = amount, Description = Annotate(description, warning) });

            var options = byBank[e.EntryId].ToArray();
            if (options.Length == 1 && byFee[options[0].Fee.EntryId].Count() == 1)
            {
                var fee = options[0].Fee;
                Pay(e.TotalAmount - fee.TotalAmount, e.PartnerCode, e.PartnerName, e.DebitAccount, e.Description, note);
                Pay(fee.TotalAmount, fee.PartnerCode, fee.PartnerName, fee.CreditAccount,
                    $"Phí dịch vụ thẻ theo hóa đơn số {First(fee.InvoiceNo, fee.DocNumber)}", "");
            }
            else Pay(e.TotalAmount, e.PartnerCode, e.PartnerName, e.DebitAccount, e.Description,
                First(note, Automatic(e) && b.IsCard && !b.IsFee ? "Kiểm tra phí thẻ, giữ nguyên số tiền sao kê" : ""));
        }
    }

    private static string Annotate(string text, string note) => note == "" ? text : $"{text} [{note}]";

    private static bool FeeReferenceMatches(BankLine b, string fee)
    {
        if (b.Ref.Length >= 4 && Has(fee, Words(b.Ref))) return true;
        string[] stop = ["THANH", "TOAN", "GIAO", "DICH", "HANG", "TIEN", "NGAN", "NGAY", "DUNG",
            "QUOC", "NGOAI", "CARD", "VISA", "MASTERCARD", "DEBIT", "CREDIT", "PURCHASE", "SERVICE", "BANK"];
        return b.Text.Split(' ').Any(t => t.Length >= 4 && t.Any(char.IsLetter) && !stop.Contains(t) && Has(fee, t));
    }
}
