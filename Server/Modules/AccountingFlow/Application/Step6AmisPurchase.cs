using System.Globalization;
using AmisAssistant.Server.Modules.AccountingFlow.Contracts;
using FdiEInvoice.Core.Models;

namespace AmisAssistant.Server.Modules.AccountingFlow.Application;

public sealed partial class Step6ExportService
{
    private sealed record Item(string Name, string Unit, decimal Quantity, decimal Net, decimal Tax,
        string Rate, bool Tool, string Note = "");

    private static string Rate(string? token, decimal net, decimal tax)
    {
        token = First(token, Step5ClassificationService.ResolveVatRateText(net, tax)).Trim();
        if (!decimal.TryParse(token.TrimEnd('%').Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var n))
            return token;
        return ((n <= 1 && !token.EndsWith('%') ? n * 100 : n)).ToString("G29", CultureInfo.InvariantCulture);
    }

    private static List<Item> InvoiceItems(Step5EntryDto e, FdiInvoiceEntity? inv, ExportRules rules)
    {
        var purchase = e.SourceType == Step5SourceType.InvoicePurchase;
        bool Tool(string name) => purchase && (Automatic(e) || e.DebitAccount == rules.ToolAccount)
            && (Has(Words(name), rules.ToolKeywords!) || Has(Words(name), "CCDC", "CONG CU DUNG CU"));
        List<Item> Summary(string note) =>
            [new(e.Description, "Lần", 1, e.PreTaxAmount, e.VatAmount, Rate(e.VatRateText, e.PreTaxAmount, e.VatAmount),
                note == "" && Tool(e.Description), note)];
        var lines = inv?.Lines.Where(l => l.Tchat != 4).OrderBy(l => l.Stt).ToList();
        if (lines == null || lines.Count == 0) return Summary("");
        var fx = e.ExchangeRate > 1 && e.Currency != "VND" ? e.ExchangeRate : 1m;
        var items = new List<Item>();
        foreach (var line in lines)
        {
            if (!line.Thtien.HasValue) return Summary("Thiếu thành tiền chi tiết, kiểm tra hóa đơn");
            var sign = line.Tchat == 3 && line.Thtien > 0 ? -1 : 1;
            var net = sign * Convert.ToDecimal(line.Thtien) * fx;
            var rate = Rate(First(line.Ltsuat, line.Tsuat?.ToString(CultureInfo.InvariantCulture)), net,
                Convert.ToDecimal(line.Tthue) * fx);
            var tax = line.Tthue.HasValue ? sign * Convert.ToDecimal(line.Tthue) * fx :
                decimal.TryParse(rate, CultureInfo.InvariantCulture, out var pct) ? Math.Round(net * pct / 100) : 0;
            var name = First(line.Ten, e.Description);
            items.Add(new(name, First(line.Dvtinh, "Lần"),
                line.Sluong is > 0 ? Convert.ToDecimal(line.Sluong) : 1, net, tax, rate, net > 0 && Tool(name)));
        }
        // The approved snapshot is authoritative. Only absorb rounding differences, never rescale mismatched detail.
        var deltaNet = e.PreTaxAmount - items.Sum(i => i.Net);
        var deltaTax = e.VatAmount - items.Sum(i => i.Tax);
        if (Math.Abs(deltaNet) > 1 || Math.Abs(deltaTax) > 1)
            return Summary("Chi tiết lệch tổng đã phân loại, kiểm tra thuế suất và CCDC");
        var max = items.Max(x => Math.Abs(x.Net));
        var index = items.FindIndex(i => Math.Abs(i.Net) == max);
        var target = items[index];
        items[index] = target with { Net = target.Net + deltaNet };
        var taxable = items.FindIndex(i => i.Tax != 0);
        if (taxable < 0) taxable = index;
        items[taxable] = items[taxable] with { Tax = items[taxable].Tax + deltaTax };
        if (!purchase) return items;
        // Keep each tool separate, even when its tax rate matches a service.
        return items.GroupBy((item) => (item.Rate, Tool: item.Tool ? item : null))
            .SelectMany(group =>
            {
                if (group.Key.Tool != null || group.Count() == 1) return group.AsEnumerable();
                var merged = group.First() with
                {
                    Name = string.Join("; ", group.Select(x => x.Name).Distinct()),
                    Quantity = 1, Unit = "Lần", Net = group.Sum(x => x.Net), Tax = group.Sum(x => x.Tax)
                };
                return new[] { merged };
            }).ToList();
    }

    /// <summary>
    /// An invoice records cost and debt only. The bank voucher pays it, so posting 331/112 here would take the money out twice.
    /// </summary>
    private static (Step5EntryDto Entry, string Note) PurchasePosting(Step5EntryDto e)
    {
        // A cash credit (111) stays: the package has no cash voucher that could repeat it.
        var badDebit = e.DebitAccount.StartsWith("331") || e.DebitAccount.StartsWith("111") || e.DebitAccount.StartsWith("112");
        var bankCredit = e.CreditAccount.StartsWith("112");
        if (!badDebit && !bankCredit) return (e, "");
        return (e with { DebitAccount = badDebit ? "6422" : e.DebitAccount, CreditAccount = bankCredit ? "331" : e.CreditAccount },
            $"KIỂM TRA {(badDebit ? "TK chi phí (đang tạm 6422)" : "TK Có")}: Bước 5 ghi Nợ {e.DebitAccount}/Có {e.CreditAccount}, đã đổi để không trừ tiền hai lần với phiếu chi");
    }

    private static string InvoiceNotes(Step5EntryDto e) => Notes(
        e.PartnerCode == "" ? "Mã đối tượng trống, đang dùng MST" : e.PartnerPendingAmis ? "Đối tượng chưa có trong AMIS, nhập tệp 7 trước" : "",
        e.InvoiceStatusCode is 2 or 3 or 5 ? $"{First(e.InvoiceStatusText, "Hóa đơn thay thế/điều chỉnh")} {e.RelatedInvoiceRef}, kiểm tra HĐ gốc" : "",
        e.Currency is "" or "VND" ? "" : $"Hóa đơn gốc {e.Currency}, tỷ giá {e.ExchangeRate:0.##}");

    private static (byte[] Purchases, byte[] Tools) RenderPurchases(List<Step5EntryDto> purchases,
        Dictionary<string, FdiInvoiceEntity> invoices, ExportRules rules, int year, int month)
    {
        var period = $"THÁNG {month:D2}/{year}";
        using var services = new AmisSheet("Mua dich vu", $"FILE MẪU CHỨNG TỪ MUA DỊCH VỤ ĐỂ NHẬP VÀO PHẦN MỀM AMIS ACCOUNTING – {period}",
            3, PurchaseHeaders, ("Mã dịch vụ (*)", "Chi tiết hàng tiền"), ("% thuế GTGT", "Chi tiết Thuế"));
        using var tools = new AmisSheet("Ghi tăng CCDC", $"FILE MẪU DANH SÁCH CÔNG CỤ DỤNG CỤ GHI TĂNG ĐỂ NHẬP VÀO PHẦN MỀM AMIS ACCOUNTING – {period}",
            3, ToolHeaders, ("Mã đơn vị (*)", "1. Đơn vị sử dụng"), ("Đối tượng phân bổ", "2. Thiết lập phân bổ"));
        var codes = new HashSet<string>();
        int voucher = 0, serial = 0;
        foreach (var original in purchases.OrderBy(e => e.DocDate, StringComparer.Ordinal))
        {
            var (e, posting) = PurchasePosting(original);
            var inv = invoices.GetValueOrDefault(e.SourceId);
            var (symbol, number) = SplitSymbolAndNumber(e.InvoiceSymbol, e.InvoiceNo, e.DocNumber);
            number = First(number, e.DocNumber);
            var no = $"{month}DV{++voucher:00}";
            var date = AmisDate(e.DocDate);
            var partner = First(e.PartnerCode, e.PartnerTaxCode);
            var address = inv?.Nbdchi ?? "";
            var header = $"{Cut(e.Description, 440)} theo hóa đơn số {number}";
            var difference = e.TotalAmount - e.PreTaxAmount - e.VatAmount;
            foreach (var i in InvoiceItems(e, inv, rules))
            {
                var debit = i.Tool ? rules.ToolAccount : e.DebitAccount;
                var price = Math.Round(i.Net / i.Quantity, 6);
                var toolNote = "";
                if (i.Tool && i.Net > 0)
                {
                    var code = $"CCDC-T{month:D2}-{number}";
                    for (int n = 2; !codes.Add(code); n++) code = $"CCDC-T{month:D2}-{number}-{n}";
                    var months = rules.ToolMonths > 0 ? rules.ToolMonths : 12;
                    var increase = $"{month}GT{++serial:00}";
                    toolNote = $"CCDC: hạch toán {debit} và ghi tăng {code} (tệp 5)";
                    tools.Add(("Mã CCDC (*)", code), ("Tên CCDC (*)", Cut(i.Name, 120)), ("Số CT ghi tăng (*)", increase),
                        ("Ngày ghi tăng (*)", date), ("Lý do ghi tăng", "Mua mới"), ("Đơn vị tính", i.Unit), ("Số lượng", i.Quantity),
                        ("Đơn giá", price), ("Thành tiền", i.Net), ("Tổng Số kỳ PB (tháng) (*)", months),
                        ("Số tiền phân bổ hàng kỳ", Math.Round(i.Net / months)), ("TK chờ phân bổ", debit), ("Mã đơn vị (*)", rules.ToolUnit),
                        ("Số lượng đơn vị sử dụng", i.Quantity), ("Tỷ lệ phân bổ (%)", 100), ("TK chi phí", rules.ToolExpenseAccount),
                        ("Ghi chú", $"Nguồn: HĐ {number} {e.PartnerName} ngày {date} (chứng từ {no}). CHỐT: mã đơn vị sử dụng, số kỳ phân bổ, TK chi phí"),
                        (Project, e.ProjectCode));
                }
                services.Add(("Phương thức thanh toán", "Chưa thanh toán"), ("Nhận kèm hóa đơn", "Nhận kèm hóa đơn"), ("Là CP mua hàng", "Không"),
                    ("Ngày hạch toán (*)", date), ("Ngày chứng từ (*)", date), ("Số chứng từ (*)", no), ("Nhà cung cấp", partner),
                    ("Tên nhà cung cấp", e.PartnerName), ("Địa chỉ", address), ("Diễn giải/Lý do chi/Nội dung thanh toán", header),
                    ("Loại tiền", "VND"), ("Mã dịch vụ (*)", rules.ServiceCode), ("Tên dịch vụ", Cut(i.Name)), ("Là dòng ghi chú", "không"),
                    ("TK kho/TK chi phí (*)", Account(debit)), ("TK công nợ/TK tiền (*)", Account(e.CreditAccount)), ("Mã đối tượng", partner),
                    ("ĐVT", i.Unit), ("Số lượng", i.Quantity), ("Đơn giá", price), ("Thành tiền", i.Net), ("% thuế GTGT", RateCell(i.Rate)),
                    ("Tiền thuế GTGT", i.Tax), ("TK thuế GTGT", i.Tax != 0 ? First(e.VatAccount, "1331") : e.VatAccount), ("Ngày hóa đơn", date),
                    ("Số hóa đơn", number), ("Mẫu số HĐ", (inv?.Khmshdon ?? 1).ToString(CultureInfo.InvariantCulture)), ("Ký hiệu HĐ", symbol),
                    ("Nhóm HHDV mua vào", 1), ("Mã NCC", partner), ("Tên NCC", e.PartnerName), ("Mã số thuế NCC", e.PartnerTaxCode),
                    ("Địa chỉ NCC", address), ("Ghi chú", Notes(posting, i.Note, toolNote, InvoiceNotes(e),
                        difference != 0 ? $"Kiểm tra chênh lệch tổng {difference:0.##}" : "")), (Project, e.ProjectCode));
            }
        }
        return (services.Bytes(), tools.Bytes());
    }

    /// <summary>Loan interest goes to a journal voucher, not to a sale, as in the desktop engine. Its accounts stay as approved.</summary>
    private static bool IsLoanInterest(Step5EntryDto e) => e.VatAmount == 0 &&
        (e.CreditAccount.StartsWith("5153") || Has(Words(e.Description), "LAI VAY", "LAI CHO VAY"));

    private static byte[] RenderSales(List<Step5EntryDto> sales, Dictionary<string, FdiInvoiceEntity> invoices, ExportRules rules, int month)
    {
        using var s = new AmisSheet("Chung tu ban hang", "FILE MẪU CHỨNG TỪ BÁN HÀNG TRONG NƯỚC ĐỂ NHẬP VÀO PHẦN MỀM AMIS ACCOUNTING",
            8, SaleHeaders, ("Mã kho", "Chi tiết giá vốn"));
        int voucher = 0;
        foreach (var e in sales.OrderBy(e => e.DocDate, StringComparer.Ordinal))
        {
            var inv = invoices.GetValueOrDefault(e.SourceId);
            var (symbol, number) = SplitSymbolAndNumber(e.InvoiceSymbol, e.InvoiceNo, e.DocNumber);
            number = First(number, e.DocNumber);
            var no = $"{month}BH{++voucher:00}";
            var date = AmisDate(e.DocDate);
            var difference = e.TotalAmount - e.PreTaxAmount - e.VatAmount;
            foreach (var i in InvoiceItems(e, inv, rules))
                s.Add(("Phương thức thanh toán", "Chưa thu tiền"), ("Kiêm phiếu xuất kho", "Không"), ("Lập kèm hóa đơn", "Có"),
                    ("Đã lập hóa đơn", "Đã lập"), ("Ngày hạch toán (*)", date), ("Ngày chứng từ (*)", date), ("Số chứng từ (*)", no),
                    ("Mẫu số HĐ", (inv?.Khmshdon ?? 1).ToString(CultureInfo.InvariantCulture)), ("Ký hiệu HĐ", symbol), ("Số hóa đơn", number),
                    ("Ngày hóa đơn", date), ("Khách hàng", First(e.PartnerCode, e.PartnerTaxCode)), ("Địa chỉ", inv?.Nmdchi ?? ""),
                    ("Mã số thuế", e.PartnerTaxCode), ("Diễn giải/Lý do nộp", $"Bán hàng cho {e.PartnerName} theo hóa đơn số {number}"),
                    ("Loại tiền", "VND"), ("Mã hàng (*)", rules.SaleItemCode), ("Tên hàng", Cut(i.Name)), ("Hàng khuyến mại", "Không"),
                    ("TK Tiền/Chi phí/Nợ (*)", Account(e.DebitAccount)), ("TK Doanh thu/Có (*)", Account(e.CreditAccount)), ("ĐVT", i.Unit),
                    ("Số lượng", i.Quantity), ("Đơn giá", Math.Round(i.Net / i.Quantity, 6)), ("Thành tiền", i.Net), ("Thành tiền quy đổi", i.Net),
                    ("% thuế GTGT", RateCell(i.Rate)), ("Tiền thuế GTGT", i.Tax), ("Tiền thuế GTGT quy đổi", i.Tax),
                    ("TK thuế GTGT", i.Tax != 0 ? First(e.VatAccount, "33311") : ""),
                    ("Ghi chú", Notes(i.Note, InvoiceNotes(e), $"Kiểm tra mã hàng {rules.SaleItemCode} đã có trong AMIS",
                        difference != 0 ? $"Kiểm tra chênh lệch tổng {difference:0.##}" : "")), (Project, e.ProjectCode));
        }
        return s.Bytes();
    }

    private static int PayrollOrder(string key) => key switch
    {
        "PAYROLL:LUONG" => 0, "PAYROLL:TNCN" => 1, "PAYROLL:BHNLD" => 2, "PAYROLL:BHDN" => 3, _ => 4
    };

    private static byte[] RenderJournal(List<Step5EntryDto> interest, List<Step5EntryDto> payroll, Step5PeriodSnapshotDto snap)
    {
        using var s = new AmisSheet("Chung tu NVK", "", 1, JournalHeaders);
        void Row(string date, string no, string text, string debit, string credit, string debitPartner, decimal amount, string note, string project, string creditPartner = "") =>
            s.Add(("Ngày hạch toán (*)", date), ("Ngày chứng từ (*)", date), ("Số chứng từ (*)", no), ("Diễn giải", Cut(text)),
                ("Loại tiền", "VND"), ("Diễn giải (Hạch toán)", Cut(text)), ("TK Nợ (*)", Account(debit)), ("TK Có (*)", Account(credit)),
                ("Mã đối tượng Nợ", debitPartner), ("Mã đối tượng Có", creditPartner), ("Số tiền", amount), ("Ghi chú", note), (Project, project));

        int voucher = 0;
        foreach (var e in interest.OrderBy(e => e.DocDate, StringComparer.Ordinal))
        {
            var (_, number) = SplitSymbolAndNumber(e.InvoiceSymbol, e.InvoiceNo, e.DocNumber);
            Row(AmisDate(e.DocDate), $"{snap.Month}NV{++voucher:00}", e.Description, e.DebitAccount, e.CreditAccount,
                First(e.PartnerCode, e.PartnerTaxCode), e.TotalAmount, Notes($"HĐ {First(number, e.DocNumber)} – {e.PartnerName}",
                    e.DebitAccount.StartsWith("1388") ? "" : $"Kế toán chốt TK Nợ: đang là {e.DebitAccount}, phần mềm cũ dùng 1388", InvoiceNotes(e)), e.ProjectCode);
        }

        // Mỗi loại bút toán lương là một chứng từ: PAYROLL:LUONG, PAYROLL:BHNLD:3383, PAYROLL:KHOAN:<người>:TNCN.
        foreach (var group in payroll.GroupBy(e => string.Join(':', e.EntryId.Split(':').Take(e.EntryId.Contains(":KHOAN:") ? 3 : 2))).OrderBy(g => PayrollOrder(g.Key)))
        {
            var no = $"{snap.Month}NV{++voucher:00}";
            foreach (var e in group)
            {
                bool Debt(string account) => account.StartsWith("331", StringComparison.Ordinal);
                Row(AmisDate(e.DocDate), no, e.Description, e.DebitAccount, e.CreditAccount, Debt(e.DebitAccount) ? e.PartnerCode : "", e.TotalAmount,
                    Notes(e.ReviewReason, e.PartnerPendingAmis ? "Đối tượng chưa có trong AMIS, nhập tệp 7 trước" : ""), e.ProjectCode, Debt(e.CreditAccount) ? e.PartnerCode : "");
            }
        }

        var end = new DateTime(snap.Year, snap.Month, DateTime.DaysInMonth(snap.Year, snap.Month)).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        foreach (var b in snap.Gate2?.ProjectBreakdowns ?? [])
        {
            var gather = $"GV08-{snap.Month:D2}";
            if (b.Material1541 > 0m) Row(end, gather, $"Tập hợp chi phí NVL công trình {b.ProjectCode}", "1545", "1541", "", b.Material1541, "GV08", b.ProjectCode);
            if (b.Labor1542 > 0m) Row(end, gather, $"Tập hợp chi phí nhân công công trình {b.ProjectCode}", "1545", "1542", "", b.Labor1542, "GV08", b.ProjectCode);
            if (b.Overhead1543 > 0m) Row(end, gather, $"Tập hợp chi phí chung công trình {b.ProjectCode}", "1545", "1543", "", b.Overhead1543, "GV08", b.ProjectCode);
            if (b.Revenue > 0m && b.TotalCost > 0m)
                Row(end, $"GV09-{snap.Month:D2}", $"Kết chuyển giá vốn công trình {b.ProjectCode}", "632", "1545", "", b.TotalCost, "GV09", b.ProjectCode);
        }
        return s.Bytes();
    }
}
