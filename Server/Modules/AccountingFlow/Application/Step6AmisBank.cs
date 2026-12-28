using AmisAssistant.Server.Modules.AccountingFlow.Contracts;
using AmisAssistant.Server.Modules.Bank.Contracts;
using FdiEInvoice.Core.Models;
using static AmisAssistant.Server.Modules.AccountingFlow.Contracts.Step5SourceType;

namespace AmisAssistant.Server.Modules.AccountingFlow.Application;

public sealed partial class Step6ExportService
{
    private sealed record BankVoucher(Step5EntryDto Entry, BankLine Bank, string Note);

    private sealed record BankLine(Step5EntryDto Entry, BankTransactionRowDto? Tx, string Account, string Gl, string BankName = "", bool MixedGl = false)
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
        Dictionary<string, FdiInvoiceEntity> invoices, AmisSheet transfers, List<BankVoucher> receipts, List<BankVoucher> payments)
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
            transfers.Add(("Ngày", AmisDate(paid.Entry.DocDate)), ("Số tiền", paid.Entry.TotalAmount),
                ("Chiều", $"{paid.Account} → {received.Account}"),
                ("Nội dung bên chuyển", Cut(paid.Entry.Description)), ("Nội dung bên nhận", Cut(received.Entry.Description)),
                ("Bút toán bên chuyển", paid.Entry.DocNumber), ("Bút toán bên nhận", received.Entry.DocNumber),
                ("Diễn giải đề xuất", $"Chuyển tiền nội bộ từ {First(paid.BankName, "TK")} {paid.Account} sang {First(received.BankName, "TK")} {received.Account}"),
                ("TK Nợ", received.Gl), ("TK Có", paid.Gl), (Project, First(paid.Entry.ProjectCode, received.Entry.ProjectCode)));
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
                receipts.Add(new(e with { DebitAccount = b.Gl }, b, note));
                continue;
            }

            void Pay(decimal amount, string code, string name, string debit, string description, string warning) =>
                payments.Add(new(e with { PartnerCode = code, PartnerName = name, DebitAccount = debit,
                    CreditAccount = b.Gl, TotalAmount = amount, Description = description }, b, warning));

            var options = byBank[e.EntryId].ToArray();
            if (options.Length == 1 && byFee[options[0].Fee.EntryId].Count() == 1)
            {
                var fee = options[0].Fee;
                Pay(e.TotalAmount - fee.TotalAmount, e.PartnerCode, e.PartnerName, e.DebitAccount, e.Description, note);
                Pay(fee.TotalAmount, fee.PartnerCode, fee.PartnerName, fee.CreditAccount,
                    $"Phí dịch vụ thẻ theo hóa đơn số {First(fee.InvoiceNo, fee.DocNumber)}", "");
            }
            else if (e.MatchedRuleCode == "AUTO_BHXH" && e.Status != Step5EntryStatus.ManuallyEdited && SplitInsurance(e.TotalAmount) is { } parts)
                foreach (var (account, amount) in parts) Pay(amount, e.PartnerCode, e.PartnerName, account, e.Description, note);
            else Pay(e.TotalAmount, e.PartnerCode, e.PartnerName, e.DebitAccount, e.Description,
                First(note, Automatic(e) && b.IsCard && !b.IsFee ? "Kiểm tra phí thẻ, giữ nguyên số tiền sao kê" : ""));
        }
    }

    /// <summary>
    /// Tách tiền nộp BHXH theo tỷ lệ 25,5% BHXH, 4,5% BHYT, 2% BHTN. Chỉ tách khi lương đóng bảo hiểm suy ra là số chẵn nghìn,
    /// nếu lẻ là có tiền phạt hoặc truy thu thì để nguyên cho kế toán.
    /// </summary>
    private static (string Account, decimal Amount)[]? SplitInsurance(decimal total)
    {
        var salary = total / 0.32m;
        return salary > 0 && salary % 1000m == 0m ? [("3383", salary * 0.255m), ("3384", salary * 0.045m), ("3385", salary * 0.02m)] : null;
    }

    /// <summary>Flags bank accounts posted to more than one ledger account. The accountant decides which one is right.</summary>
    private static List<BankLine> FlagMixedLedgerAccounts(List<BankLine> banks)
    {
        var mixed = banks.Where(b => b.Account != "").GroupBy(b => b.Account)
            .Where(g => g.Select(b => b.Gl).Distinct().Count() > 1).Select(g => g.Key).ToHashSet();
        return banks.Select(b => b with { MixedGl = mixed.Contains(b.Account) }).ToList();
    }

    /// <summary>Numbers vouchers like 10TG01 / 10UN01, or 10VTT01 / 10VCT01 for VPBank. Split lines share one number.</summary>
    private static List<(string No, BankVoucher Line)> NumberVouchers(List<BankVoucher> lines, bool receipt, int month)
    {
        string Prefix(string bank) => Has(Words(bank), "VP", "VPB", "VPBANK", "VIET NAM THINH VUONG")
            ? (receipt ? "VTT" : "VCT") : (receipt ? "TG" : "UN");
        var counters = new Dictionary<string, int>();
        var numbers = new Dictionary<string, string>();
        var result = new List<(string, BankVoucher)>();
        foreach (var line in lines.OrderBy(x => x.Entry.DocDate, StringComparer.Ordinal).ThenBy(x => x.Bank.Account, StringComparer.Ordinal))
        {
            if (!numbers.TryGetValue(line.Entry.EntryId, out var no))
            {
                var prefix = Prefix(line.Bank.BankName);
                counters[prefix] = counters.GetValueOrDefault(prefix) + 1;
                numbers[line.Entry.EntryId] = no = $"{month}{prefix}{counters[prefix]:00}";
            }
            result.Add((no, line));
        }
        return result;
    }

    private static string BankNotes(BankVoucher v) => Notes(v.Note,
        v.Bank.MixedGl ? $"Tài khoản {v.Bank.Account} đang ghi vào nhiều TK 112, dòng này là {v.Bank.Gl}" : "",
        v.Entry.PartnerCode == "" ? "Mã đối tượng trống" : v.Entry.PartnerPendingAmis ? "Đối tượng chưa có trong AMIS, nhập tệp 7 trước" : "",
        v.Bank.Tx?.CurrencyCode is null or "" or "VND" ? "" : $"Giao dịch gốc {v.Bank.Tx.CurrencyCode}, kiểm tra tỷ giá");

    private static byte[] RenderReceipts(List<(string No, BankVoucher Line)> lines)
    {
        using var s = new AmisSheet("Phieu thu tien gui", "FILE MẪU PHIẾU THU TIỀN GỬI ĐỂ NHẬP VÀO PHẦN MỀM AMIS ACCOUNTING",
            8, ReceiptHeaders, ("Diễn giải (hạch toán)", "Chi tiết hạch toán"));
        foreach (var (no, v) in lines)
        {
            var e = v.Entry;
            var date = AmisDate(e.DocDate);
            s.Add(("Ngày hạch toán (*)", date), ("Ngày chứng từ (*)", date), ("Số chứng từ (*)", no),
                ("Mã đối tượng", e.PartnerCode), ("Tên đối tượng", e.PartnerName), ("Nộp vào TK", v.Bank.Account),
                ("Mở tại ngân hàng", v.Bank.BankName), ("Lý do thu", "Thu khác"), ("Diễn giải lý do thu", Cut(e.Description)),
                ("Loại tiền", "VND"), ("Diễn giải (hạch toán)", Cut(e.Description)), ("TK Nợ (*)", Account(e.DebitAccount)),
                ("TK Có (*)", Account(e.CreditAccount)), ("Số tiền", e.TotalAmount), ("Mã đối tượng (hạch toán)", e.PartnerCode),
                ("Mã bút toán NH (tham chiếu)", First(v.Bank.Ref, e.DocNumber)), ("Ghi chú", BankNotes(v)), (Project, e.ProjectCode));
        }
        return s.Bytes();
    }

    private static byte[] RenderPayments(List<(string No, BankVoucher Line)> lines)
    {
        using var s = new AmisSheet("Phieu chi tien gui", "FILE MẪU PHIẾU CHI TIỀN GỬI ĐỂ NHẬP VÀO PHẦN MỀM AMIS ACCOUNTING",
            8, PaymentHeaders, ("Diễn giải (hạch toán)", "Chi tiết hạch toán"));
        // Every line of a split voucher repeats the header of its first line, so AMIS keeps them in one voucher.
        var heads = new Dictionary<string, Step5EntryDto>();
        foreach (var (no, v) in lines)
        {
            var e = v.Entry;
            if (!heads.TryGetValue(no, out var head)) heads[no] = head = e;
            var date = AmisDate(e.DocDate);
            s.Add(("Phương thức thanh toán", "Ủy nhiệm chi"), ("Ngày hạch toán (*)", date), ("Ngày chứng từ (*)", date),
                ("Số chứng từ (*)", no), ("Lý do chi", "Chi khác"), ("Nội dung thanh toán", Cut(head.Description)),
                ("Số tài khoản chi", v.Bank.Account), ("Tên ngân hàng chi", v.Bank.BankName), ("Mã đối tượng", head.PartnerCode),
                ("Tên đối tượng", head.PartnerName), ("Loại tiền", "VND"), ("Diễn giải (hạch toán)", Cut(e.Description)),
                ("TK Nợ (*)", Account(e.DebitAccount)), ("TK Có (*)", Account(e.CreditAccount)), ("Số tiền", e.TotalAmount),
                ("Mã đối tượng (hạch toán)", e.PartnerCode), ("Mã bút toán NH (tham chiếu)", First(v.Bank.Ref, e.DocNumber)),
                ("Ghi chú", BankNotes(v)), (Project, e.ProjectCode));
        }
        return s.Bytes();
    }

    private static bool FeeReferenceMatches(BankLine b, string fee)
    {
        if (b.Ref.Length >= 4 && Has(fee, Words(b.Ref))) return true;
        string[] stop = ["THANH", "TOAN", "GIAO", "DICH", "HANG", "TIEN", "NGAN", "NGAY", "DUNG",
            "QUOC", "NGOAI", "CARD", "VISA", "MASTERCARD", "DEBIT", "CREDIT", "PURCHASE", "SERVICE", "BANK"];
        return b.Text.Split(' ').Any(t => t.Length >= 4 && t.Any(char.IsLetter) && !stop.Contains(t) && Has(fee, t));
    }
}
