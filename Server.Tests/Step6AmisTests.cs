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

    // Reads by column name, so a test does not depend on column letters.
    private static string Text(IXLWorksheet s, int header, int row, string field) => At(s, header, row, field).GetString();
    private static double Number(IXLWorksheet s, int header, int row, string field) => At(s, header, row, field).GetDouble();
    private static IXLCell At(IXLWorksheet s, int header, int row, string field) =>
        s.Cell(row, s.Row(header).CellsUsed().Single(c => c.GetString() == field).Address.ColumnNumber);
    private static int Last(XLWorkbook b) => b.Worksheet(1).LastRowUsed()!.RowNumber();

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
        using var transfer = Open(zip, "3. Chuyen_tien_noi_bo");
        var ws = transfer.Worksheet("Chuyen tien noi bo");
        Assert.Equal(3, ws.LastRowUsed()!.RowNumber());
        Assert.Equal("11212", Text(ws, 2, 3, "TK Nợ"));
        Assert.Equal("11211", Text(ws, 2, 3, "TK Có"));
        Assert.Equal(500, Number(ws, 2, 3, "Số tiền"));
        using var payments = Open(zip, "2. Phieu_chi_tien_gui");
        using var receipts = Open(zip, "1. Phieu_thu_tien_gui");
        Assert.Equal(10, Last(payments));
        Assert.Equal(11, Last(receipts));
        Assert.Contains("Chưa ghép", Text(payments.Worksheet(1), 8, 9, "Ghi chú"));
        var receipt = receipts.Worksheet("Phieu thu tien gui");
        Assert.Equal("other", Text(receipt, 8, 9, "Mã bút toán NH (tham chiếu)"));
        Assert.Equal("222222", Text(receipt, 8, 9, "Nộp vào TK"));
        Assert.Equal("Bank", Text(receipt, 8, 9, "Mở tại ngân hàng"));
        Assert.Equal(["10TG01", "10TG02", "10TG03"], Enumerable.Range(9, 3).Select(r => Text(receipt, 8, r, "Số chứng từ (*)")));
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
        var s = book.Worksheet("Phieu chi tien gui");
        Assert.Equal("Phương thức thanh toán|Ngày hạch toán (*)|Ngày chứng từ (*)|Số chứng từ (*)|Lý do chi|Là UNC chuyển tiền theo lô|Nội dung thanh toán|Số tài khoản chi|Tên ngân hàng chi|Mã đối tượng|Tên đối tượng|Số tài khoản nhận|Tên ngân hàng nhận|Loại tiền|Tỷ giá|Diễn giải (hạch toán)|TK Nợ (*)|TK Có (*)|Số tiền|Số tiền quy đổi|Mã đối tượng (hạch toán)|Mã bút toán NH (tham chiếu)|Ghi chú|Mã công trình",
            string.Join("|", s.Row(8).CellsUsed().Select(c => c.GetString())));
        Assert.Equal("#,##0", At(s, 8, 9, "Số tiền").Style.NumberFormat.Format);
        Assert.Equal("12/10/2026", Text(s, 8, 9, "Ngày hạch toán (*)"));
        Assert.Equal("CT1", Text(s, 8, 9, "Mã công trình"));
        foreach (var row in new[] { 9, 10 })
        {
            Assert.Equal("10UN01", Text(s, 8, row, "Số chứng từ (*)"));
            Assert.Equal("PAY01", Text(s, 8, row, "Mã bút toán NH (tham chiếu)"));
            Assert.Equal("111111", Text(s, 8, row, "Số tài khoản chi"));
            Assert.Equal("P1", Text(s, 8, row, "Mã đối tượng"));
        }
        Assert.Equal("BANK", Text(s, 8, 10, "Mã đối tượng (hạch toán)"));
        Assert.Equal("3311", Text(s, 8, 10, "TK Nợ (*)"));
        Assert.Equal("11215", Text(s, 8, 10, "TK Có (*)"));
        Assert.Equal(1974, Number(s, 8, 9, "Số tiền"));
        Assert.Equal(22, Number(s, 8, 10, "Số tiền"));
        using var again = Open(await Export(A, [card, fee, existing]), "2. Phieu_chi_tien_gui");
        Assert.Equal(10, Last(again));
        Assert.Equal(1996, Number(again.Worksheet(1), 8, 9, "Số tiền"));
        var duplicate = fee with { EntryId = "dup", SourceId = "dup" };
        using var uncertain = Open(await Export(A, [card, fee, duplicate]), "2. Phieu_chi_tien_gui");
        Assert.Equal(9, Last(uncertain));
        Assert.Equal(1996, Number(uncertain.Worksheet(1), 8, 9, "Số tiền"));
    }

    [Fact]
    public async Task PurchasePostedToTheBankIsNotPaidTwice()
    {
        // Seen in real exports: the invoice was posted 331/11211 while the bank payment was exported as well.
        var bill = Entry(InvoicePurchase, "bill", "Mua hàng", 1000) with { DebitAccount = "331", CreditAccount = "11211" };
        var edited = Entry(InvoicePurchase, "edited", "Mua hàng", 300) with
            { DebitAccount = "6427", CreditAccount = "11211", Status = Step5EntryStatus.ManuallyEdited, MatchOrigin = "MANUAL" };
        var cash = Entry(InvoicePurchase, "cash", "Mua hàng", 50) with { CreditAccount = "1111" };
        var paid = Entry(BankOut, "paid", "Thanh toán", 1000);
        await Account("111111", "11211", paid);
        var zip = await Export(A, [bill, edited, cash, paid]);
        using var purchases = Open(zip, "4. Mua_dich_vu");
        var s = purchases.Worksheet(1);
        (string, string) Posting(int row) => (Text(s, 3, row, "TK kho/TK chi phí (*)"), Text(s, 3, row, "TK công nợ/TK tiền (*)"));
        Assert.Equal([("6422", "331"), ("6427", "331"), ("6422", "1111")], [Posting(4), Posting(5), Posting(6)]);
        Assert.Contains("KIỂM TRA TK chi phí", Text(s, 3, 4, "Ghi chú"));
        Assert.Contains("KIỂM TRA TK Có", Text(s, 3, 5, "Ghi chú"));
        Assert.DoesNotContain("KIỂM TRA", Text(s, 3, 6, "Ghi chú"));
        using var payments = Open(zip, "2. Phieu_chi_tien_gui");
        Assert.Equal(1000, Number(payments.Worksheet(1), 8, 9, "Số tiền"));
        using var notes = Open(zip, "0. Ghi_chu_doi_chieu");
        Assert.Contains(notes.Worksheet(1).CellsUsed(), c => c.GetString() == "Nợ 331/Có 11211");
    }

    [Fact]
    public async Task LoanInterestGoesToJournalWithApprovedAccounts_SalesUseTemplate()
    {
        var interest = Entry(InvoiceSold, "loan", "Lãi vay tháng 10", 700) with { DebitAccount = "131", CreditAccount = "5153" };
        var sale = Entry(InvoiceSold, "sale", "Tư vấn", 1100) with
            { DebitAccount = "131", CreditAccount = "5113", PreTaxAmount = 1000, VatAmount = 100, PartnerTaxCode = "0999" };
        var zip = await Export(A, [interest, sale]);
        using var sales = Open(zip, "6. Ban_hang");
        var s = sales.Worksheet("Chung tu ban hang");
        Assert.Equal(9, s.LastRowUsed()!.RowNumber());
        Assert.Equal("10BH01", Text(s, 8, 9, "Số chứng từ (*)"));
        Assert.Equal(1000, Number(s, 8, 9, "Thành tiền"));
        Assert.Equal(10, Number(s, 8, 9, "% thuế GTGT"));
        Assert.Equal("33311", Text(s, 8, 9, "TK thuế GTGT"));
        using var journal = Open(zip, "6. Chung_tu_NVK");
        var j = journal.Worksheet("Chung tu NVK");
        Assert.Equal(2, j.LastRowUsed()!.RowNumber());
        Assert.Equal(("131", "5153", 700d), (Text(j, 1, 2, "TK Nợ (*)"), Text(j, 1, 2, "TK Có (*)"), Number(j, 1, 2, "Số tiền")));
        Assert.Contains("1388", Text(j, 1, 2, "Ghi chú"));
    }

    [Fact]
    public async Task MixedLedgerAccountsOfOneBankAreFlaggedNotChanged()
    {
        var plain = Entry(BankOut, "plain", "Trả NCC", 100) with { MatchOrigin = "MANUAL" };
        var other = Entry(BankOut, "other", "Trả NCC", 200) with { CreditAccount = "11211" };
        await Account("111111", "11211", plain, other);
        using var book = Open(await Export(A, [plain, other]), "2. Phieu_chi_tien_gui");
        var s = book.Worksheet(1);
        Assert.Equal(["1121", "11211"], [Text(s, 8, 9, "TK Có (*)"), Text(s, 8, 10, "TK Có (*)")]);
        Assert.All([9, 10], row => Assert.Contains("nhiều TK 112", Text(s, 8, row, "Ghi chú")));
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
            using var purchases = Open(zip, "4. Mua_dich_vu");
            var s = purchases.Worksheet("Mua dich vu");
            Assert.Equal(44, s.Row(3).CellsUsed().Count());
            Assert.Equal("Chi tiết hàng tiền", s.Cell("O2").GetString());
            Assert.Equal("Chi tiết Thuế", s.Cell("AC2").GetString());
            Assert.Equal(5, Last(purchases));
            Assert.Equal([8, 10], [Number(s, 3, 4, "% thuế GTGT"), Number(s, 3, 5, "% thuế GTGT")]);
            Assert.Equal("10DV01", Text(s, 3, 5, "Số chứng từ (*)"));
            Assert.Equal(mst == A ? "2421" : "242", Text(s, 3, 5, "TK kho/TK chi phí (*)"));
            Assert.Equal(1600, Number(s, 3, 4, "Thành tiền") + Number(s, 3, 5, "Thành tiền"));
            Assert.Equal(140, Number(s, 3, 4, "Tiền thuế GTGT") + Number(s, 3, 5, "Tiền thuế GTGT"));
            Assert.Equal(600, Number(s, 3, 5, "Đơn giá") * Number(s, 3, 5, "Số lượng"));
            using var tools = Open(zip, "5. Ghi_tang_CCDC");
            var t = tools.Worksheet("Ghi tăng CCDC");
            Assert.Equal(4, Last(tools));
            Assert.Equal(300, Number(t, 3, 4, "Đơn giá"));
            Assert.Equal(600, Number(t, 3, 4, "Thành tiền"));
            Assert.Equal(mst == A ? 100 : 50, Number(t, 3, 4, "Số tiền phân bổ hàng kỳ"));
            Assert.Equal(mst == A ? "DV01" : "", Text(t, 3, 4, "Mã đơn vị (*)"));
            Assert.Equal(mst == A ? "64221" : "64223", Text(t, 3, 4, "TK chi phí"));
            Assert.Single((await snapshots.GetSnapshotAsync(mst, 10, 2026))!.Entries);
            if (mst == B) continue;
            using var stale = Open(await Export(mst, [purchase with { PreTaxAmount = 1900, TotalAmount = 2040 }]),
                "4. Mua_dich_vu");
            Assert.Equal(4, Last(stale));
            Assert.Equal(1900, Number(stale.Worksheet(1), 3, 4, "Thành tiền"));
            Assert.Contains("lệch tổng", Text(stale.Worksheet(1), 3, 4, "Ghi chú"));
            foreach (var origin in new[] { "MANUAL", "LEDGER_HINT", "RULE_A5" })
            {
                var edited = purchase with { MatchOrigin = origin, DebitAccount = "1541", PartnerCode = "OWN" };
                var editedZip = await Export(mst, [edited]);
                using var detail = Open(editedZip, "4. Mua_dich_vu");
                Assert.Equal("1541", Text(detail.Worksheet(1), 3, 5, "TK kho/TK chi phí (*)"));
                Assert.Equal("OWN", Text(detail.Worksheet(1), 3, 5, "Mã đối tượng"));
                using var empty = Open(editedZip, "5. Ghi_tang_CCDC");
                Assert.Equal(3, Last(empty));
            }
        }
    }
}
