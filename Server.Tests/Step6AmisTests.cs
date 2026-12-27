using System.IO.Compression;
using AmisAssistant.Server.Modules.AccountingFlow.Application;
using AmisAssistant.Server.Modules.AccountingFlow.Contracts;
using AmisAssistant.Server.Modules.AccountingFlow.Infrastructure;
using AmisAssistant.Server.Modules.Bank.Contracts;
using AmisAssistant.Server.Modules.Bank.Infrastructure;
using AmisAssistant.Server.Modules.CFlow.Contracts;
using AmisAssistant.Server.Modules.CFlow.Infrastructure;
using AmisAssistant.Server.Modules.MasterDataV2.Contracts;
using AmisAssistant.Server.Modules.MasterDataV2.Infrastructure;
using ClosedXML.Excel;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Xunit;
using Microsoft.Extensions.Configuration;
using static AmisAssistant.Server.Modules.AccountingFlow.Contracts.Step5SourceType;

namespace Server.Tests;

public sealed class Step6AmisTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("amis-test-").FullName;
    private readonly LocalJsonStep5Repository snapshots;
    private readonly LocalJsonFdiRepository invoices;
    private readonly LocalJsonBankStatementRepository banks;
    private readonly Step6ExportService exporter;
    private static readonly DateTime Day = new(2026, 10, 12);
    private const string A = "0000000011", B = "0000000022";

    public Step6AmisTests()
    {
        snapshots = new(Path.Combine(root, "snap.json"));
        invoices = new(Path.Combine(root, "invoice.json"));
        banks = new(Path.Combine(root, "banks.json"));
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"AmisExport:Companies:{A}:ToolAccount"] = "2421",
            [$"AmisExport:Companies:{A}:ToolMonths"] = "6",
            [$"AmisExport:Companies:{A}:ToolUnit"] = "DV01",
            [$"AmisExport:Companies:{A}:ToolExpenseAccount"] = "64221"
        }).Build();
        exporter = new(snapshots, new LocalJsonMasterDataRepository(Path.Combine(root, "master.json")),
            invoiceRepo: invoices, bankRepo: banks, configuration: config);
    }

    public void Dispose() => Directory.Delete(root, true);

    private static Step5EntryDto Entry(string type, string id, string description, decimal total) =>
        new(id, type, id, "2026-10-12", id, description, "", "Partner", "P1", false, "CT1", "",
            type == BankIn ? "1121" : type == BankOut ? "331" : "6422",
            type == BankOut ? "1121" : type == BankIn ? "131" : "331",
            "", total, 0, total, "", "", "DEFAULT", Step5EntryStatus.AutoMatched, "", Day);

    private async Task<byte[]> Export(string mst, List<Step5EntryDto> rows)
    {
        await snapshots.SaveSnapshotAsync(new(mst, 10, 2026, "T10.2026",
            LocalJsonStep5Repository.RecomputeSummary(rows, 0), rows, [], Day));
        var (bytes, _, _) = await exporter.BuildAmisPackageZipAsync(mst, 10, 2026);
        return bytes;
    }

    private static XLWorkbook Open(byte[] bytes, string name)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes));
        using var source = zip.GetEntry(name + "_T10.xlsx")!.Open();
        using var buffer = new MemoryStream();
        source.CopyTo(buffer);
        buffer.Position = 0;
        return new XLWorkbook(buffer);
    }

    private async Task Account(string account, string gl, params Step5EntryDto[] rows)
    {
        var acc = new BankAccountRowDto(account, A, "BANK", "Bank", account, "", "VND", gl, true, "{}", "EXCEL", Day, Day);
        var stmt = new BankStatementRowDto(account, A, account, "BANK", account, Day, Day,
            0, 0, 0, 0, rows.Length, "test.xlsx", null, "{}", "DRIVE", Day, Day);
        await banks.UpsertStatementPackageAsync(acc, stmt, rows.Select(e =>
            new BankTransactionRowDto(e.EntryId, account, A, account, Day, null, e.DocNumber,
                e.SourceType == BankOut ? e.TotalAmount : 0, e.SourceType == BankIn ? e.TotalAmount : 0,
                0, "VND", e.Description, "", "", "", "", "UNMATCHED", "", "", "", "EXCEL", Day, Day)).ToList());
    }

    [Fact]
    public async Task TransferIsRecordedOnce_UnknownAndAmbiguousRowsRemain()
    {
        var paid = Entry(BankOut, "out", "Chuyển tiền nội bộ", 500);
        var received = Entry(BankIn, "in", "Chuyển tiền nội bộ", 500);
        var unmatched = Entry(BankOut, "single", "Chuyển nội bộ", 250);
        var other = Entry(BankIn, "other", "Thu khách hàng", 250);
        var extra = Entry(BankIn, "extra", "CTNB", 600);
        var second = Entry(BankIn, "second", "CTNB", 600);
        var ambiguous = Entry(BankOut, "ambiguous", "CTNB", 600);
        await Account("111111", "11211", paid, unmatched, ambiguous);
        await Account("222222", "11212", received, other, extra, second);
        var zip = await Export(A, [paid, received, unmatched, other, extra, second, ambiguous]);
        using var transfer = Open(zip, "6. Chuyen_tien_noi_bo");
        var ws = transfer.Worksheet("Du_lieu");
        Assert.Equal(9, ws.LastRowUsed()!.RowNumber());
        Assert.Equal("11212", ws.Cell("G9").GetString());
        Assert.Equal("11211", ws.Cell("H9").GetString());
        Assert.Equal(500, ws.Cell("I9").GetDouble());
        using var payments = Open(zip, "2. Phieu_chi_tien_gui");
        using var receipts = Open(zip, "1. Phieu_thu_tien_gui");
        Assert.Equal(10, payments.Worksheet("Du_lieu").LastRowUsed()!.RowNumber());
        Assert.Equal(11, receipts.Worksheet("Du_lieu").LastRowUsed()!.RowNumber());
        Assert.Contains("Chưa ghép", payments.Worksheet(1).Cell("F9").GetString());
        Assert.Equal("other", receipts.Worksheet(1).Cell("C9").GetString());
        var result = await exporter.PublishToDriveAsync(Guid.Empty, A, 10, 2026);
        Assert.False(result.DriveArchived);
        using var archive = new ZipArchive(new MemoryStream(zip));
        Assert.Equal(archive.Entries.Select(e => e.Name), result.FileNames);
    }

    [Fact]
    public async Task FeeUsesSameVoucherAndSeparatePartner_NoDoubleSplit()
    {
        var card = Entry(BankOut, "PAY01", "Thanh toán thẻ StoreX", 1996);
        var fee = Entry(InvoicePurchase, "FEE01", "Phí dịch vụ thẻ StoreX", 22) with
            { PartnerCode = "BANK", CreditAccount = "3311" };
        var existing = Entry(BankOut, "bank-fee", "Phí giao dịch - Thanh toán thẻ StoreX", 22)
            with { DocNumber = card.DocNumber };
        await Account("111111", "11215", card, existing);
        using var book = Open(await Export(A, [card, fee]), "2. Phieu_chi_tien_gui");
        var s = book.Worksheet("Du_lieu");
        Assert.Equal("Ngày hạch toán|Ngày chứng từ|Số chứng từ|Mã đối tượng|Tên đối tượng|Diễn giải|TK Nợ|TK Có|Số tiền|Mã công trình",
            string.Join("|", s.Row(8).CellsUsed().Select(c => c.GetString())));
        Assert.Equal("#,##0", s.Cell("I9").Style.NumberFormat.Format);
        Assert.Equal("PAY01", s.Cell("C9").GetString());
        Assert.Equal("PAY01", s.Cell("C10").GetString());
        Assert.Equal("BANK", s.Cell("D10").GetString());
        Assert.Equal("3311", s.Cell("G10").GetString());
        Assert.Equal("11215", s.Cell("H10").GetString());
        Assert.Equal(1974, s.Cell("I9").GetDouble());
        Assert.Equal(22, s.Cell("I10").GetDouble());
        using var again = Open(await Export(A, [card, fee, existing]), "2. Phieu_chi_tien_gui");
        Assert.Equal(10, again.Worksheet(1).LastRowUsed()!.RowNumber());
        Assert.Equal(1996, again.Worksheet(1).Cell("I9").GetDouble());
        var duplicate = fee with { EntryId = "dup", SourceId = "dup" };
        using var uncertain = Open(await Export(A, [card, fee, duplicate]), "2. Phieu_chi_tien_gui");
        Assert.Equal(9, uncertain.Worksheet(1).LastRowUsed()!.RowNumber());
        Assert.Equal(1996, uncertain.Worksheet(1).Cell("I9").GetDouble());
    }

    [Fact]
    public async Task PurchaseRatesAndToolsRespectCompanyAndSnapshot()
    {
        foreach (var mst in new[] { A, B })
        {
            var inv = new FdiInvoiceEntity { CompanyTaxCode = mst, Id = mst, InvoiceType = "PURCHASE",
                Tdlap = Day, Shdon = 123, Khhdon = "T", Tgtcthue = 1600, Tgtthue = 140, Tgtttbso = 1740,
                Lines = [
                    new() { Ten = "Dịch vụ", Thtien = 400, Tthue = 32, Tsuat = 8 },
                    new() { Ten = "In ấn", Thtien = 600, Tthue = 48, Ltsuat = "8%" },
                    new() { Ten = "Laptop", Sluong = 2, Dvtinh = "Cái", Thtien = 600, Tthue = 60, Ltsuat = "10%" },
                    new() { Ten = "Ghi chú", Tchat = 4 }
                ] };
            await invoices.UpsertInvoicesAsync(mst, [inv]);
            var purchase = Entry(InvoicePurchase, inv.Id, "Mua theo hợp đồng", 1740) with
                { DocNumber = "DV1", PreTaxAmount = 1600, VatAmount = 140, VatAccount = "1331" };
            var zip = await Export(mst, [purchase]);
            using var purchases = Open(zip, "3. Mua_dich_vu");
            var s = purchases.Worksheet("Du_lieu");
            Assert.Equal("Ngày hạch toán|Số chứng từ|Ký hiệu HĐ|Số hóa đơn|Mã đối tượng|Tên đối tượng|Diễn giải|TK Nợ|TK Có|Tiền hàng|TK Thuế|Tiền thuế|Tổng tiền|Mã công trình|HĐ gốc (nếu TT/ĐC)",
                string.Join("|", s.Row(3).CellsUsed().Select(c => c.GetString())));
            Assert.Equal(5, s.LastRowUsed()!.RowNumber());
            Assert.Equal("#,##0", s.Cell("M5").Style.NumberFormat.Format);
            Assert.Contains("8%", s.Cell("G4").GetString());
            Assert.Contains("10%", s.Cell("G5").GetString());
            Assert.Equal("DV1", s.Cell("B5").GetString());
            Assert.Equal(mst == A ? "2421" : "242", s.Cell("H5").GetString());
            Assert.Equal(1600, s.Cell("J4").GetDouble() + s.Cell("J5").GetDouble());
            Assert.Equal(140, s.Cell("L4").GetDouble() + s.Cell("L5").GetDouble());
            Assert.Equal(1740, s.Cell("M4").GetDouble() + s.Cell("M5").GetDouble());
            using var tools = Open(zip, "8. Ghi_tang_CCDC");
            var t = tools.Worksheet("Du_lieu");
            Assert.Equal(4, t.LastRowUsed()!.RowNumber());
            Assert.Equal(300, t.Cell("G4").GetDouble());
            Assert.Equal(600, t.Cell("H4").GetDouble());
            Assert.Equal(mst == A ? 100 : 50, t.Cell("J4").GetDouble());
            Assert.Equal(mst == A ? "DV01" : "", t.Cell("M4").GetString());
            Assert.Equal(mst == A ? "64221" : "", t.Cell("L4").GetString());
            Assert.Single((await snapshots.GetSnapshotAsync(mst, 10, 2026))!.Entries);
            if (mst == B) continue;
            using var stale = Open(await Export(mst, [purchase with { PreTaxAmount = 1900, TotalAmount = 2040 }]),
                "3. Mua_dich_vu");
            Assert.Equal(4, stale.Worksheet(1).LastRowUsed()!.RowNumber());
            Assert.Equal(2040, stale.Worksheet(1).Cell("M4").GetDouble());
            Assert.Contains("lệch tổng", stale.Worksheet(1).Cell("G4").GetString());
            foreach (var origin in new[] { "MANUAL", "LEDGER_HINT", "RULE_A5" })
            {
                var edited = purchase with { MatchOrigin = origin, DebitAccount = "1541", PartnerCode = "OWN" };
                var editedZip = await Export(mst, [edited]);
                using var detail = Open(editedZip, "3. Mua_dich_vu");
                Assert.Equal("1541", detail.Worksheet(1).Cell("H5").GetString());
                Assert.Equal("OWN", detail.Worksheet(1).Cell("E5").GetString());
                using var empty = Open(editedZip, "8. Ghi_tang_CCDC");
                Assert.Equal(3, empty.Worksheet(1).LastRowUsed()!.RowNumber());
            }
        }
    }
}
