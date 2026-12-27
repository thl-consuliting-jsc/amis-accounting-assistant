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

    private static List<Item> PurchaseItems(Step5EntryDto e, FdiInvoiceEntity? inv, ExportRules rules)
    {
        bool Tool(string name) => (Automatic(e) || e.DebitAccount == rules.ToolAccount)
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

    private static void WritePurchases(List<Step5EntryDto> purchases, Dictionary<string, FdiInvoiceEntity> invoices,
        ExportRules rules, List<Step5EntryDto> services, AmisSheet tools, int year, int month)
    {
        int serial = 0;
        foreach (var e in purchases)
        {
            var inv = invoices.GetValueOrDefault(e.SourceId);
            var items = PurchaseItems(e, inv, rules);
            decimal remainder = e.TotalAmount - e.PreTaxAmount - e.VatAmount;
            foreach (var i in items)
            {
                var debit = i.Tool ? rules.ToolAccount : e.DebitAccount;
                var price = Math.Round(i.Net / i.Quantity, 6);
                var note = i.Note;
                if (i.Tool && i.Net > 0)
                {
                    var code = $"CCDC-{year}{month:D2}-{++serial:D3}";
                    var months = rules.ToolMonths > 0 ? rules.ToolMonths : 12;
                    note = $"Ghi tăng {code}";
                    tools.Add(e.DocDate, $"{year}{month:D2}GT{serial:D3}", code, i.Name, i.Unit,
                        i.Quantity, price, i.Net, months, Math.Round(i.Net / months), debit,
                        rules.ToolExpenseAccount, rules.ToolUnit, e.ProjectCode, e.DocNumber,
                        "Kiểm tra đơn vị sử dụng, kỳ phân bổ và TK chi phí");
                }
                var description = items.Count == 1 ? e.Description : Automatic(e) ? i.Name : $"{e.Description} — {i.Name}";
                if (items.Count > 1)
                    description += decimal.TryParse(i.Rate, CultureInfo.InvariantCulture, out _)
                        ? $" (GTGT {i.Rate}%)" : $" (GTGT {i.Rate})";
                if (remainder != 0) note += $" Kiểm tra chênh lệch tổng {remainder}";
                services.Add(e with { Description = Annotate(description, note), DebitAccount = debit,
                    PreTaxAmount = i.Net, VatAmount = i.Tax, TotalAmount = i.Net + i.Tax + remainder });
                remainder = 0;
            }
        }
    }
}
