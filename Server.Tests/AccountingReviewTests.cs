using AmisAssistant.Server.Modules.AccountingFlow.Application;
using AmisAssistant.Server.Modules.AccountingFlow.Contracts;
using AmisAssistant.Server.Modules.AccountingFlow.Infrastructure;
using AmisAssistant.Server.Modules.Bank.Contracts;
using AmisAssistant.Server.Modules.Bank.Infrastructure;
using AmisAssistant.Server.Modules.CFlow.Contracts;
using AmisAssistant.Server.Modules.CFlow.Infrastructure;
using AmisAssistant.Server.Modules.MasterDataV2.Application;
using AmisAssistant.Server.Modules.MasterDataV2.Contracts;
using AmisAssistant.Server.Modules.MasterDataV2.Infrastructure;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using Microsoft.AspNetCore.Http;
using ClosedXML.Excel;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Xunit;
using UpsertProjectRequest = AmisAssistant.Server.Modules.MasterDataV2.Contracts.UpsertProjectRequest;

namespace Server.Tests;

/// <summary>Các lỗi tìm ra khi rà mục Phân loại & hạch toán và Dữ liệu nền.</summary>
public sealed class AccountingReviewTests : IDisposable
{
    private const string Mst = "0111192875";
    private readonly string _dir = Directory.CreateTempSubdirectory("accounting-review-").FullName;
    private readonly LocalJsonMasterDataRepository _master;
    private readonly LocalJsonStep5Repository _step5;
    private readonly LocalJsonFdiRepository _invoices;
    private readonly LocalJsonBankStatementRepository _bank;
    private readonly LocalJsonCFlowRepository _cflow;
    private readonly Step5ClassificationService _service;
    private readonly MasterDataService _masterService;

    public AccountingReviewTests()
    {
        _master = new(Path.Combine(_dir, "m.json"));
        _step5 = new(Path.Combine(_dir, "s.json"));
        _invoices = new(Path.Combine(_dir, "i.json"));
        _bank = new(Path.Combine(_dir, "b.json"));
        _cflow = new(Path.Combine(_dir, "c.json"));
        _service = new(_step5, _master, _invoices, _bank, _cflow);
        _masterService = new(_master);
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private Task<Step5PeriodSnapshotDto> Run() => _service.RunClassificationAsync(Mst, 5, 2026);
    private Task<Step5EntryDto?> Edit(Step5EntryDto e, string debit, string credit, bool rule = false, bool? shared = null, decimal? rate = null) =>
        _service.UpdateEntryAsync(Mst, 5, 2026, e.EntryId, new(debit, credit, null, null, null, e.ProjectCode, null, null, rule, IsSharedVat: shared, ExchangeRate: rate));
    private Task Partner(string kind, string code, string name, string tax) =>
        _master.UpsertPartnerAsync(Mst, new(kind, code, name, tax, null, null, null, null, null, MasterSyncStatus.SyncedAmis));

    private static FdiInvoiceEntity Invoice(string id, int no, string tax, string name, string note, int status = 1) => new()
    {
        Id = id, CompanyTaxCode = Mst, InvoiceType = "PURCHASE", Khhdon = "1C26TYY", Shdon = no, Tthai = status, Tdlap = new DateTime(2026, 5, 15),
        Nbmst = tax, Nbten = name, Tgtcthue = 10_000_000, Tgtthue = 800_000, Tgtttbso = 10_800_000, GhiChu = note
    };

    private static BankTransactionRowDto Tx(string id, decimal paid, decimal received, string text, string partner = "", string currency = "VND") =>
        new(id, "s1", Mst, "111", new DateTime(2026, 5, 10), null, "FT" + id, paid, received, 0m, currency, text, partner, "", "", "",
            "UNMATCHED", "", "", "", "EXCEL", DateTime.UtcNow, DateTime.UtcNow);

    private Task Bank(params BankTransactionRowDto[] rows) => _bank.UpsertStatementPackageAsync(
        new BankAccountRowDto("a1", Mst, "MB", "MB", "111", "TP", "VND", "11211", true, "{}", "EXCEL", DateTime.UtcNow, DateTime.UtcNow),
        new BankStatementRowDto("s1", Mst, "a1", "MB", "111", new(2026, 5, 1), new(2026, 5, 31), 0, 0, 0, 0, rows.Length, "a.xlsx", null, "{}", "DRIVE",
            DateTime.UtcNow, DateTime.UtcNow), rows);

    private static byte[] Excel(params string[][] rows)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("S");
        for (var r = 0; r < rows.Length; r++)
            for (var c = 0; c < rows[r].Length; c++) ws.Cell(r + 1, c + 1).Value = rows[r][c];
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static readonly string[] SupplierHeader = ["Mã nhà cung cấp", "Tên nhà cung cấp", "Mã số thuế", "Địa chỉ"];
    private Task<MasterImportResultDto> Import(string kind, params string[][] rows) =>
        _masterService.ImportExcelAsync(Guid.Empty, Mst, "tep.xlsx", Excel(rows), kind);

    [Fact]
    public async Task TemplateRulesNeverPostMoneyInTheWrongDirection()
    {
        await _master.SeedDefaultRulesAsync(Mst);
        foreach (var kind in new[] { "CUSTOMER", "SUPPLIER" }) await Partner(kind, "KHA", "KHACH A", "");
        await Bank(Tx("1", 0, 5_000_000, "Khach A tra tien hang dot 2", "KHACH A"), Tx("2", 3_000_000, 0, "Tra lai vay thang 5", "KHACH A"),
            Tx("3", 0, 1000, "Lai tien gui thang 5"), Tx("4", 9_000_000, 0, "tra tien hang", "KHACH A"));
        var snap = await Run();
        var byText = snap.Entries.ToDictionary(e => e.SourceId);
        Assert.Equal(("1121", "131"), (byText["1"].DebitAccount, byText["1"].CreditAccount));
        Assert.Equal(("331", "1121", Step5EntryStatus.NeedsReview), (byText["2"].DebitAccount, byText["2"].CreditAccount, byText["2"].Status));
        Assert.Equal(("1121", "515"), (byText["3"].DebitAccount, byText["3"].CreditAccount));
        Assert.Equal(("331", "1121", "NH03"), (byText["4"].DebitAccount, byText["4"].CreditAccount, byText["4"].MatchedRuleCode));
        Assert.Equal(0, snap.Gate2!.Checks.Single(c => c.Index == 15).AffectedCount);

        // Dòng ghi ngược từ bản cũ bị chặn, và phải hỏi trước khi xuất.
        await Edit(byText["1"], "331", "1121");
        var gate = await _service.EvaluateGate2Async(Mst, 5, 2026);
        Assert.Equal(GateCheckStatus.Blocker, gate.Checks.Single(c => c.Index == 15).Status);
        Assert.StartsWith("T05", Assert.Single(await _service.BlockedMonthsAsync(Mst, 2026, [4, 5])));
    }

    [Fact]
    public async Task LearnedRuleKeepsDirectionIsUpdatedInPlaceAndWins()
    {
        await _invoices.UpsertInvoicesAsync(Mst, [Invoice("a", 1, "0100000001", "CTY MINH LONG", "mua do"), Invoice("b", 2, "0100000001", "CTY MINH LONG", "mua do")]);
        await Bank(Tx("1", 0, 5_000_000, "chuyen khoan", "CTY HOA BINH"), Tx("2", 7_000_000, 0, "hoan coc", "CTY HOA BINH"));
        await _master.UpsertRuleAsync(Mst, new("AA1", "Mua hàng", "Cũ", null, null, "6428", "331", null, "CTY MINH LONG", null, true));
        var snap = await Run();
        await Edit(snap.Entries.Single(e => e.SourceId == "1"), "1121", "3388", rule: true);
        var a = snap.Entries.Single(e => e.SourceId == "a");
        await Edit(a, "242", "331", rule: true);
        await Edit(a, "6421", "331", rule: true);
        snap = await Run();
        Assert.Equal("331", snap.Entries.Single(e => e.SourceId == "2").DebitAccount);
        Assert.Equal("6421", snap.Entries.Single(e => e.SourceId == "b").DebitAccount);
        Assert.Equal(3, (await _master.GetSnapshotAsync(Mst)).Rules.Count);
    }

    [Fact]
    public async Task ChangingAnApprovedPeriodReopensIt()
    {
        async Task<string> Status() => (await _step5.GetSnapshotAsync(Mst, 5, 2026))!.Approval!.Status;
        await _invoices.UpsertInvoicesAsync(Mst, [Invoice("a", 1, "0100000001", "CTY A", "mua do")]);
        var entry = (await Run()).Entries[0];
        await _service.ApprovePeriodAsync(Mst, 5, 2026, "ktt", null);
        await Run();
        Assert.Equal(PeriodApprovalStatus.Approved, await Status()); // chạy lại không đổi gì thì giữ duyệt
        await Edit(entry, "242", "331");
        Assert.Equal(PeriodApprovalStatus.Draft, await Status());
        await _service.SubmitForApprovalAsync(Mst, 5, 2026, "nv");
        await _invoices.UpsertInvoicesAsync(Mst, [Invoice("b", 2, "0100000002", "CTY B", "mua do")]);
        await Run();
        Assert.Equal(PeriodApprovalStatus.Draft, await Status());
    }

    [Fact]
    public async Task ManualEditSurvivesButReplacedInvoiceLeavesTheBooks()
    {
        await _invoices.UpsertInvoicesAsync(Mst, [Invoice("a", 1, "0100000001", "CTY A", "mua do"), Invoice("b", 2, "0100000001", "CTY A", "mua do")]);
        foreach (var e in (await Run()).Entries) await Edit(e, "242", "331");
        await _invoices.UpsertInvoicesAsync(Mst, [Invoice("a", 1, "0100000001", "CTY A", "mua do", 4), Invoice("b", 2, "0100000001", "CTY A", "mua do", 5)]);
        var after = (await Run()).Entries.ToDictionary(e => e.SourceId);
        Assert.True(after["a"].ExcludeFromAmis);
        Assert.Equal("KHT", after["a"].DebitAccount);
        Assert.Equal(("242", Step5EntryStatus.ManuallyEdited, 5), (after["b"].DebitAccount, after["b"].Status, after["b"].InvoiceStatusCode));
        Assert.NotEqual("", after["b"].ReviewReason);
    }

    [Fact]
    public async Task LargeMonthIsClassifiedCompletely()
    {
        await Bank(Enumerable.Range(1, 2300).Select(i => Tx(i.ToString("D5"), 1000, 0, "phi " + i)).ToArray());
        Assert.Equal(2300, (await Run()).Entries.Count);
    }

    [Fact]
    public async Task ForeignCurrencyNeedsARateBeforeSubmitting()
    {
        await Bank(Tx("1", 0, 1000.5m, "INCOMING", "APPLE", "USD"));
        var entry = (await Run()).Entries.Single();
        Assert.Equal(("USD", 1000.5m), (entry.Currency, entry.OriginalTotal));
        await _service.ConfirmEntryAsync(Mst, 5, 2026, entry.EntryId, "kt");
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.SubmitForApprovalAsync(Mst, 5, 2026, "kt"));
        Assert.Equal(25_012_500m, (await Edit(entry, "1121", "131", rate: 25_000m))!.TotalAmount);
        entry = (await Run()).Entries.Single();
        Assert.Equal((25_012_500m, 25_000m), (entry.TotalAmount, entry.ExchangeRate));
        await _service.SubmitForApprovalAsync(Mst, 5, 2026, "kt");
    }

    [Fact]
    public async Task ProjectsAndPartnersAreNotGuessed()
    {
        await _master.SeedDefaultRulesAsync(Mst);
        foreach (var code in new[] { "HN1", "HN12" }) await _master.UpsertProjectAsync(Mst, new(code, "CT " + code, null, null, null, null, 0m, MasterSyncStatus.SyncedAmis));
        foreach (var code in new[] { "HN1", "HN12" })
            await _cflow.UpsertContractAsync(new ContractRowDto("c" + code, Mst, code, "PURCHASE", "HDKT", "HD" + code, "Thi cong", DateTime.UtcNow, "0100000001", "CTY A",
                "", "", "", 1, 0, 0, 1, "VND", "", null, "APPROVED", null, "f", "h" + code, "MANUAL", "HIGH", "{}", "[]", null, null, DateTime.UtcNow, DateTime.UtcNow));
        await Partner("SUPPLIER", "A1", "CTY A", "0100000001");
        await _invoices.UpsertInvoicesAsync(Mst, [Invoice("a", 1, "0100000001", "CTY A", "vat tu cho HN12"), Invoice("b", 2, "0100000001", "CTY A", "vat tu KHN123"),
            Invoice("c", 3, "0300000009", "CÔNG TY A", "vat tu HN1")]);
        var entries = (await Run()).Entries.ToDictionary(e => e.SourceId);
        Assert.Equal("HN12", entries["a"].ProjectCode);
        Assert.Equal(("", Step5EntryStatus.NeedsReview), (entries["b"].ProjectCode, entries["b"].Status));
        Assert.Contains("2 công trình", entries["b"].ReviewReason);
        Assert.Equal("0300000009", entries["c"].PartnerCode);
    }

    [Fact]
    public async Task FeesAndInternalTransfersDoNotCreatePartners()
    {
        await _master.SeedDefaultRulesAsync(Mst);
        await Bank(Tx("1", 500, 0, "Phi quan ly tai khoan", "MB BANK"), Tx("2", 500_000, 0, "chuyen tien noi bo", "CONG TY CUA MINH"),
            Tx("3", 500_000, 0, "mua do", "CTY TNHH TM ABC"), Tx("4", 500_000, 0, "mua do", "CÔNG TY TNHH THƯƠNG MẠI ABC"));
        await Run();
        Assert.Single((await _master.GetSnapshotAsync(Mst)).Partners);
    }

    [Fact]
    public async Task SharedVatChoiceIsKeptOnExport()
    {
        await _invoices.UpsertInvoicesAsync(Mst, [Invoice("a", 1, "0100000001", "CTY A", "mua do")]);
        var entry = (await Run()).Entries.Single();
        Assert.True(entry.IsSharedVat);
        var edited = await Edit(entry, "6422", "331", shared: false);
        Assert.False(edited!.IsSharedVat);
        var normalize = typeof(Step6ExportService).GetMethod("NormalizeLegacyEntry", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        Assert.False(((Step5EntryDto)normalize.Invoke(null, [edited, 2026, 5])!).IsSharedVat);
        Assert.True(((Step5EntryDto)normalize.Invoke(null, [entry with { IsSharedVat = false }, 2026, 5])!).IsSharedVat);
    }

    [Fact]
    public async Task ImportKeepsEveryAmisCodeAndPromotesPendingOnes()
    {
        await _master.UpsertPartnerAsync(Mst, new("SUPPLIER", null, "Mới", "0200000002", null, null, null, null, null, null));
        var result = await Import("AUTO", SupplierHeader, ["VT01", "Viettel HN", "0100109106", "HN"], ["VT02", "Viettel HCM", "0100109106", "HCM"], ["M01", "Mới", "0200000002", ""]);
        Assert.Equal((2, 1, 1), (result.Inserted, result.Updated, result.PromotedFromPending));
        Assert.Contains("0100109106", Assert.Single(result.Warnings));
        Assert.Equal(["M01", "VT01", "VT02"], (await _master.GetSnapshotAsync(Mst)).Partners.Select(p => p.AmisCode));

        // Hai mã chung MST: chọn theo tên, không chọn bừa.
        await _invoices.UpsertInvoicesAsync(Mst, [Invoice("a", 1, "0100109106", "VIETTEL HCM", "cuoc"), Invoice("b", 2, "0100109106", "VIETTEL", "cuoc")]);
        var entries = (await Run()).Entries.ToDictionary(e => e.SourceId);
        Assert.Equal("VT02", entries["a"].PartnerCode);
        Assert.Contains("2 mã đối tượng", entries["b"].ReviewReason);
    }

    [Fact]
    public async Task BadFilesAreReportedAndVietnameseAmountsAreRead()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Import("AUTO", SupplierHeader));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _masterService.ImportExcelAsync(Guid.Empty, Mst, "x.xlsx", [1, 2, 3], "AUTO"));
        var ledger = await Import("A5_LEDGER_HISTORY", ["Ngày hạch toán", "Diễn giải", "Tài khoản", "TK đối ứng", "Phát sinh nợ"],
            ["01/05/2026", "Mua van phong pham", "6422", "331", "1.500.000"], ["01/05/2026", "Mua van phong pham", "6422", "331", "1.500.000,50"]);
        Assert.Equal(1, ledger.Inserted);
        Assert.Equal(3_000_000.5m, (await _master.GetSnapshotAsync(Mst)).LedgerHints.Single().TotalAmount);
    }

    [Theory]
    [InlineData("1.500.000", 1500000)]
    [InlineData("1,500,000.25", 1500000.25)]
    [InlineData("1.500.000,25 đ", 1500000.25)]
    [InlineData("1500000", 1500000)]
    [InlineData("12.5", 12.5)]
    [InlineData("(2.000)", -2000)]
    [InlineData("-", 0)]
    [InlineData("", 0)]
    public void ParsesAmounts(string text, double expected) => Assert.Equal((decimal)expected, AmisMasterExcelParser.ParseAmount(text));

    [Fact]
    public async Task AddingAnExistingCodeIsRefused()
    {
        await Partner("SUPPLIER", "VT01", "Viettel", "0100109106");
        await _master.UpsertProjectAsync(Mst, new("CT1", "Cũ", null, null, null, null, 5m, null));
        await _master.UpsertRuleAsync(Mst, new("QT1", "Mua hàng", "Cũ", null, null, "642", "331", null, null, null, true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _master.UpsertPartnerAsync(Mst, new("SUPPLIER", null, "Khác", "0100109106", null, null, null, null, null, null, true)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _master.UpsertProjectAsync(Mst, new("ct1", "Khác", null, null, null, null, null, null, true)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _master.UpsertRuleAsync(Mst, new("QT1", "Mua hàng", "Khác", null, null, "1", "2", null, null, null, true, true)));
        var snap = await _master.GetSnapshotAsync(Mst);
        Assert.Equal(("Viettel", "Cũ", "Cũ"), (snap.Partners.Single().Name, snap.Projects.Single().ProjectName, snap.Rules.Single().TransactionName));
        Assert.True(await _master.DeleteRuleAsync(Mst, "qt1"));
        Assert.False(await _master.DeleteRuleAsync(Mst, "qt1"));
    }

    [Theory]
    [InlineData("PUT", "UpdateRule")]
    [InlineData("DELETE", "DeleteRule")]
    public void OnlyWritersOfThatCompanyMayChangeRules(string method, string action)
    {
        bool Allowed(string tax, params string[] rights)
        {
            var ctx = new DefaultHttpContext();
            ctx.Request.Method = method;
            ctx.Request.RouteValues["taxCode"] = tax;
            return WorkspaceGate.Allows(new Workspace(Guid.NewGuid(), "Org", "ACCOUNTANT", new HashSet<string>(),
                new Dictionary<string, HashSet<string>> { [Mst] = new(rights) }), ctx.Request, new() { ControllerName = "MasterData", ActionName = action });
        }
        Assert.True(Allowed(Mst, "DRIVE:READ", "DRIVE:WRITE"));
        Assert.False(Allowed(Mst, "DRIVE:READ"));
        Assert.False(Allowed("9999999999", "DRIVE:READ", "DRIVE:WRITE"));
    }

    [Fact]
    public async Task ConfirmingOnlyClosesWhatWasInTheDownloadedFile()
    {
        await _master.UpsertPartnerAsync(Mst, new("SUPPLIER", "A", "A", "1", null, null, null, null, null, null));
        var before = (await _master.GetSnapshotAsync(Mst)).LastUpdatedAtUtc;
        await Task.Delay(20);
        await _master.UpsertPartnerAsync(Mst, new("SUPPLIER", "B", "B", "2", null, null, null, null, null, null));
        Assert.Equal(1, (await _masterService.ExportPendingDeltaExcelAsync(Mst, "T05.2026", before)).Count);
        Assert.Equal(1, (await _masterService.ConfirmAmisDeltaAsync(Guid.Empty, Mst, "kt", new("T05.2026", null, null, before))).PromotedPartners);
        Assert.Equal("B", (await _master.GetSnapshotAsync(Mst)).Partners.Single(p => p.SyncStatus == MasterSyncStatus.PendingAmis).AmisCode);
    }
}
