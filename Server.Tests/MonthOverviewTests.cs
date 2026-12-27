using System.Text;
using AmisAssistant.Server.Modules.AccountingFlow.Application;
using AmisAssistant.Server.Modules.AccountingFlow.Contracts;
using AmisAssistant.Server.Modules.AccountingFlow.Infrastructure;
using AmisAssistant.Server.Modules.Bank.Contracts;
using AmisAssistant.Server.Modules.Bank.Infrastructure;
using AmisAssistant.Server.Modules.CFlow.Infrastructure;
using AmisAssistant.Server.Modules.MasterDataV2.Infrastructure;
using ClosedXML.Excel;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Xunit;

namespace Server.Tests;

public sealed class MonthOverviewTests
{
    private const string Mst = "0123456789";
    private static readonly DateTime Stamp = new(2026, 5, 2, 0, 0, 0, DateTimeKind.Utc);

    private static BankAccountRowDto Account(string bank) =>
        new($"{Mst}:{bank}:111122223333", Mst, bank, bank, "111122223333", "", "VND", "1121", true, "{}", "TEST", Stamp, Stamp);

    private static BankStatementRowDto Statement(string bank, int month, DateTime? updated = null)
    {
        var from = new DateTime(2026, month, 1, 0, 0, 0, DateTimeKind.Utc);
        return new($"{bank}{month}", Mst, $"{Mst}:{bank}:111122223333", bank, "111122223333", from, from.AddMonths(1).AddDays(-1),
            0, 0, 0, 0, 1, "f.xlsx", null, "{}", "TEST", Stamp, updated ?? Stamp);
    }

    private static Step5EntryDto Entry(string id, string origin = "DEFAULT", string answer = "") =>
        new(id, Step5SourceType.BankOut, id, "2026-04-08", "1", "thanh toan dot 2", "", "Cty A", "", false, "", "", "331", "1121", "",
            100, 0, 100, "Chi tiền", "", origin, Step5EntryStatus.NeedsReview, "Chưa khớp quy tắc hạch toán", Stamp, CustomerAnswer: answer);

    private static Step5PeriodSnapshotDto Period(string approval, params Step5EntryDto[] entries) =>
        new(Mst, 4, 2026, "T04.2026", new Step5SummaryDto(entries.Length, 0, entries.Length, 0, 0, 0, 0, 0, 0, 0), [.. entries], [], Stamp,
            Approval: new PeriodApprovalDto(approval, null, null, null, null, null));

    private static MonthOverviewInput Input() => new(2026, new DateTime(2026, 5, 10), [],
        FdiSyncStreamConstants.AllInvoiceStreams.Concat(FdiSyncStreamConstants.AllTaxStreams).Select(s => new SyncCoverageEntry
        {
            Stream = s, DateFrom = new DateTime(2026, 3, 1), DateTo = new DateTime(2026, 4, 30)
        }).ToList(),
        [Account("VCB"), Account("VPB")],
        [Statement("VCB", 3), Statement("VPB", 3), Statement("VPB", 4)],
        [$"03_{Mst}_BangLuong_202603.xlsx", $"04_{Mst}_BHXH_202604.pdf"], [],
        new Dictionary<int, Step5PeriodSnapshotDto> { [4] = Period(PeriodApprovalStatus.Draft, Entry("a"), Entry("b", answer: "Lương"), Entry("c", "RULE_A5")) },
        new HashSet<(int, string)>());

    [Fact]
    public void ListsExactlyWhatTheUserStillOwesForTheMonth()
    {
        var months = MonthOverviewService.Build(Input());
        var april = months[3];

        Assert.Equal(MonthCellStatus.Ok, april.Cells[MonthRow.Invoice].Status);
        Assert.Equal("1/2", april.Cells[MonthRow.Bank].Text);
        Assert.Equal(MonthCellStatus.Todo, april.Cells[MonthRow.Payroll].Status); // BHXH không thay được bảng lương
        Assert.Equal("Hỏi 1", april.Cells[MonthRow.Classify].Text);
        Assert.Equal(3, april.Tasks.Count);
        Assert.Contains("Vietcombank", april.Tasks[0].Title);

        Assert.All(months[0].Cells.Values, c => Assert.Equal(MonthCellStatus.None, c.Status)); // trước khi bắt đầu dùng web
        Assert.Empty(months[0].Tasks);
        Assert.False(months[4].Ended);
        Assert.Empty(months[4].Tasks);
    }

    [Fact]
    public void InvoicesAreNotCompleteWhenTheLastDaysWereNeverFetched()
    {
        var input = Input();
        input.Coverage.First(c => c.Stream == FdiSyncStreamConstants.SoldRegular).DateTo = new DateTime(2026, 4, 28);
        Assert.Equal(MonthCellStatus.Wait, MonthOverviewService.Build(input)[3].Cells[MonthRow.Invoice].Status);
        var failed = Input();
        failed.Coverage.First(c => c.Stream == FdiSyncStreamConstants.PurchaseRegular).Status = "FAILED";
        Assert.Equal(MonthCellStatus.Wait, MonthOverviewService.Build(failed)[3].Cells[MonthRow.Invoice].Status);
    }

    [Fact]
    public void SkippingAndNewStatementsChangeTheTasks()
    {
        var input = Input() with
        {
            Skips = new HashSet<(int, string)> { (4, MonthRow.Payroll) },
            Statements = [Statement("VPB", 3), Statement("VCB", 3), Statement("VPB", 4), Statement("VCB", 4, Stamp.AddHours(1))]
        };
        var task = Assert.Single(MonthOverviewService.Build(input)[3].Tasks);
        Assert.Equal(MonthTaskAction.Classify, task.Action);
    }

    [Fact]
    public void OnlyApprovedMonthsOfferTheAmisFile()
    {
        var approved = Input() with { Periods = new Dictionary<int, Step5PeriodSnapshotDto> { [4] = Period(PeriodApprovalStatus.Approved, Entry("a")) } };
        var april = MonthOverviewService.Build(approved)[3];
        Assert.Equal(MonthCellStatus.Ok, april.Cells[MonthRow.Amis].Status);
        Assert.Empty(april.Tasks);
        Assert.Equal(MonthCellStatus.None, MonthOverviewService.Build(Input())[3].Cells[MonthRow.Amis].Status);
    }

    [Fact]
    public void AnsweringKeepsTheAccountsAndReplacesTheOldAnswer()
    {
        var before = Entry("a");
        var after = MonthOverviewService.WithAnswer(MonthOverviewService.WithAnswer(before, "Lương"), "Tạm ứng");
        Assert.Equal((before.DebitAccount, before.CreditAccount, before.Status), (after.DebitAccount, after.CreditAccount, after.Status));
        Assert.Equal("Chưa khớp quy tắc hạch toán · Khách trả lời: Tạm ứng", after.ReviewReason);
        Assert.Equal(before.ReviewReason, MonthOverviewService.WithAnswer(after, "").ReviewReason);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReclassifyingKeepsWhatTheUserAnswered(bool preserveManualEdits)
    {
        var dir = Directory.CreateTempSubdirectory("month-overview-").FullName;
        try
        {
            var step5 = new LocalJsonStep5Repository(Path.Combine(dir, "step5.json"));
            var bank = new LocalJsonBankStatementRepository(Path.Combine(dir, "bank.json"));
            await bank.UpsertStatementPackageAsync(Account("VCB"), Statement("VCB", 4),
            [
                new BankTransactionRowDto("t1", "VCB4", Mst, "111122223333", new DateTime(2026, 4, 8, 0, 0, 0, DateTimeKind.Utc), null, "R1", 500, 0, null,
                    "VND", "zzz qqq", "", "", "", "", "UNMATCHED", "", "", "{}", "TEST", Stamp, Stamp)
            ]);
            var service = new Step5ClassificationService(step5, new LocalJsonMasterDataRepository(Path.Combine(dir, "master.json")),
                new LocalJsonFdiRepository(Path.Combine(dir, "etax.json")), bank, new LocalJsonCFlowRepository(Path.Combine(dir, "cflow.json")));

            var first = Assert.Single((await service.RunClassificationAsync(Mst, 4, 2026)).Entries);
            Assert.Equal(("DEFAULT", Step5EntryStatus.NeedsReview), (first.MatchOrigin, first.Status));
            await step5.UpdateEntryAsync(Mst, 4, 2026, first.EntryId, e => MonthOverviewService.WithAnswer(e, "Lương"));

            var again = Assert.Single((await service.RunClassificationAsync(Mst, 4, 2026, preserveManualEdits)).Entries);
            Assert.Equal("Lương", again.CustomerAnswer);
            Assert.EndsWith("Khách trả lời: Lương", again.ReviewReason);
            Assert.Equal((first.DebitAccount, first.CreditAccount), (again.DebitAccount, again.CreditAccount));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("VCB_saoke_042026.pdf", "BANK", "", 4, true)]
    [InlineData("Bang luong T3.pdf", "STEP3", "BangLuong", 3, true)]
    [InlineData("Bảng lương tháng 02-2026.pdf", "STEP3", "BangLuong", 2, true)]
    [InlineData("HD-018 thi cong.pdf", "STEP4", "HDKT", 4, false)]
    [InlineData("BB nghiem thu dot 1.pdf", "STEP4", "BBNT", 4, false)]
    [InlineData("Bang khoi luong nghiem thu T4.pdf", "STEP4", "BBNT", 4, true)]
    [InlineData("scan0032.pdf", "UNKNOWN", "", 4, false)]
    [InlineData("sao ke luong.pdf", "UNKNOWN", "", 4, false)]
    [InlineData("hoa don T4.xml", "UNKNOWN", "", 4, false)]
    public void RecognisesDocumentsFromTheFileName(string file, string kind, string docType, int month, bool found)
    {
        var r = DocumentIntakeClassifier.Inspect(Mst, file, Encoding.ASCII.GetBytes("%PDF-1.4"), 2026, 4);
        Assert.Equal((kind, docType, month, found), (r.Kind, r.DocType, r.Month, r.MonthFound));
    }

    [Fact]
    public void ReadsTheTitleInsideExcelWhenTheNameSaysNothing()
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Sheet1");
        ws.Cell(1, 1).Value = "BẢNG THANH TOÁN LƯƠNG";
        ws.Cell(2, 1).Value = "Tháng 3 năm 2026";
        ws.Cell(9, 1).Value = "Sao kê Vietcombank";
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        var r = DocumentIntakeClassifier.Inspect(Mst, "Book1.xlsx", ms.ToArray(), 2026, 4);
        Assert.Equal(("STEP3", 3, true), (r.Kind, r.Month, r.MonthFound));
    }

    [Fact]
    public void TwoContractsNeverShareTheSameStorageName()
    {
        var a = DocumentIntakeClassifier.Inspect(Mst, "Hop dong 01 ABC.pdf", [1], 2026, 4);
        var b = DocumentIntakeClassifier.Inspect(Mst, "Hop dong 02 ABC.pdf", [1], 2026, 4);
        Assert.NotEqual(a.Partner, b.Partner);
    }
}
