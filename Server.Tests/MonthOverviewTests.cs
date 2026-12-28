using System.Text;
using AmisAssistant.Server.Modules.AccountingFlow.Application;
using AmisAssistant.Server.Modules.AccountingFlow.Contracts;
using AmisAssistant.Server.Modules.AccountingFlow.Infrastructure;
using AmisAssistant.Server.Modules.Bank.Contracts;
using AmisAssistant.Server.Modules.Bank.Domain;
using AmisAssistant.Server.Modules.Bank.Infrastructure;
using AmisAssistant.Server.Modules.CFlow.Infrastructure;
using AmisAssistant.Server.Modules.Identity.Domain;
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
            await ((IStep5Repository)step5).UpdateEntryAsync(Mst, 4, 2026, first.EntryId, e => MonthOverviewService.WithAnswer(e, "Lương"));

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
    public void StatementWithoutTransactionsIsRefusedAndNeverCountsAsReceived()
    {
        var pdf = DocumentIntakeClassifier.Inspect(Mst, "Sao ke VCB 111122223333 T4.2026.pdf", [1], 2026, 4);
        Assert.Equal(("BANK", false), (pdf.Kind, pdf.Readable));
        Assert.Contains("Excel", pdf.Note);

        var empty = MonthOverviewService.Build(Input() with
        {
            Statements = [Statement("VCB", 3), Statement("VPB", 3), Statement("VPB", 4) with { TxCount = 0 }]
        });
        Assert.Equal(MonthCellStatus.Todo, empty[3].Cells[MonthRow.Bank].Status);
        Assert.NotEqual("1/2", empty[3].Cells[MonthRow.Bank].Text);
    }

    [Fact]
    public void UnknownBankIsFilledFromTheAccountAlreadyOnTheWeb()
    {
        Assert.Equal("VCB", BankStatementClassifier.ResolveKnownBank("KHAC", "111122223333", [Account("VCB")]));
        Assert.Equal("KHAC", BankStatementClassifier.ResolveKnownBank("KHAC", "111122223333", [Account("VCB"), Account("VPB")]));
        Assert.Equal("KHAC", BankStatementClassifier.ResolveKnownBank("KHAC", "999", [Account("VCB")]));
        Assert.Equal("MB", BankStatementClassifier.ResolveKnownBank("MB", "111122223333", [Account("VCB")]));
    }

    [Fact]
    public void LongOrRepeatedContractNamesStayApart()
    {
        var stem = "Hop dong thi cong noi that van phong toa nha so ";
        var a = AccountingDocumentNaming.PartnerFromFileName(stem + "01");
        Assert.NotEqual(a, AccountingDocumentNaming.PartnerFromFileName(stem + "02"));
        Assert.True(a.Length <= 40);
        Assert.NotEqual(AccountingDocumentNaming.PartnerFromFileName("scan", "AAAAAA11"), AccountingDocumentNaming.PartnerFromFileName("scan", "BBBBBB11"));
    }

    [Fact]
    public void TwoContractsNeverShareTheSameStorageName()
    {
        var a = DocumentIntakeClassifier.Inspect(Mst, "Hop dong 01 ABC.pdf", [1], 2026, 4);
        var b = DocumentIntakeClassifier.Inspect(Mst, "Hop dong 02 ABC.pdf", [1], 2026, 4);
        Assert.NotEqual(a.Partner, b.Partner);
    }

    private static BankTransactionRowDto Tx(int row, decimal paid, decimal received, string text, string partner = "") =>
        new($"ST1:{row:00000}", "ST1", Mst, "111122223333", new DateTime(2026, 4, 8, 0, 0, 0, DateTimeKind.Utc), null, "", paid, received, null,
            "VND", text, partner, "", "", "", "UNMATCHED", "", "", "{}", "TEST", Stamp, Stamp);

    private sealed class Flow : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("money-questions-").FullName;
        public LocalJsonStep5Repository Step5 { get; }
        public LocalJsonFdiRepository Invoices { get; }
        public Step5ClassificationService Service { get; }
        public MonthOverviewService Overview { get; }
        private readonly LocalJsonBankStatementRepository _bank;

        public Flow()
        {
            Step5 = new(Path.Combine(_dir, "step5.json"));
            Invoices = new(Path.Combine(_dir, "etax.json"));
            _bank = new(Path.Combine(_dir, "bank.json"));
            Service = new(Step5, new LocalJsonMasterDataRepository(Path.Combine(_dir, "master.json")), Invoices, _bank,
                new LocalJsonCFlowRepository(Path.Combine(_dir, "cflow.json")));
            Overview = new(Step5, _bank, null!, null!, null!);
        }

        public Task Upload(params BankTransactionRowDto[] rows) =>
            _bank.UpsertStatementPackageAsync(Account("VCB"), Statement("VCB", 4) with { Id = "ST1" }, rows.ToList());
        public Task<Step5PeriodSnapshotDto> Run() => Service.RunClassificationAsync(Mst, 4, 2026);
        public async Task<MoneyQuestionDto?> Answer(string id, string answer, decimal? amount = null) =>
            (await Overview.AnswerAsync(Mst, 4, 2026, [new(id, answer, amount)], "khach@test.vn", default)).SingleOrDefault();
        public void Dispose() => Directory.Delete(_dir, true);
    }

    [Fact]
    public async Task ReuploadingAStatementWithAnExtraRowKeepsEveryDecisionOnItsOwnTransaction()
    {
        using var f = new Flow();
        await f.Upload(Tx(1, 100, 0, "khoan mot", "A"), Tx(2, 200, 0, "khoan hai"), Tx(3, 300, 0, "khoan ba", "B"), Tx(4, 400, 0, "khoan bon", "C"));
        await f.Run();
        await f.Answer("BANK:ST1:00002", "Tạm ứng");
        await f.Service.UpdateEntryAsync(Mst, 4, 2026, "BANK:ST1:00003", new("3383", null, null, null, null, null, null, "dien giai ke toan viet lai"));
        await f.Service.ConfirmEntryAsync(Mst, 4, 2026, "BANK:ST1:00004", "ketoan@test.vn");

        await f.Upload(Tx(1, 50, 0, "dong moi"), Tx(2, 100, 0, "khoan mot", "A"), Tx(3, 200, 0, "khoan hai"), Tx(4, 300, 0, "khoan ba", "B"), Tx(5, 400, 0, "khoan bon", "C"));
        var after = (await f.Run()).Entries.OrderBy(e => e.EntryId).ToList();

        Assert.Equal([50m, 100m, 200m, 300m, 400m], after.Select(e => e.TotalAmount)); // không mất, không trùng
        Assert.All(after, e => Assert.Equal($"BANK:{e.SourceId}", e.EntryId));
        Assert.Equal(["", "", "Tạm ứng", "", ""], after.Select(e => e.CustomerAnswer));
        Assert.Equal("khach@test.vn", after[2].AnsweredBy);
        Assert.Equal((Step5EntryStatus.ManuallyEdited, "3383"), (after[3].Status, after[3].DebitAccount));
        Assert.Equal((Step5EntryStatus.AutoMatched, "ketoan@test.vn"), (after[4].Status, after[4].ConfirmedBy));
        Assert.Equal(2, after.Count(e => e.ConfirmedBy != "" || e.Status == Step5EntryStatus.ManuallyEdited));
    }

    [Fact]
    public async Task EntriesSavedBeforeBankKeysExistedStillFindTheirTransaction()
    {
        using var f = new Flow();
        await f.Upload(Tx(1, 100, 0, "khoan mot"), Tx(2, 200, 0, "khoan hai"));
        await f.Run();
        await f.Answer("BANK:ST1:00001", "Lương");
        await f.Service.UpdateEntryAsync(Mst, 4, 2026, "BANK:ST1:00002", new("3383", null, null, null, null, null, null, "da viet lai"));
        await f.Step5.UpdateSnapshotAsync(Mst, 4, 2026, s => s! with { Entries = s.Entries.Select(e => e with { BankKey = "" }).ToList() });

        await f.Upload(Tx(1, 50, 0, "dong moi"), Tx(2, 100, 0, "khoan mot"), Tx(3, 200, 0, "khoan hai"));
        var after = (await f.Run()).Entries.OrderBy(e => e.EntryId).ToList();
        Assert.Equal([50m, 100m, 200m], after.Select(e => e.TotalAmount));
        Assert.Equal("Lương", after[1].CustomerAnswer);
        Assert.Equal("3383", after[2].DebitAccount);
    }

    [Fact]
    public async Task UnclearMoneyBlocksApprovalUntilTheAccountantDecides()
    {
        using var f = new Flow();
        await f.Upload(Tx(1, 100, 0, "khoan la", "A"));
        await f.Run();
        await f.Answer("BANK:ST1:00001", "Lương"); // khách trả lời chưa phải là kế toán đã quyết
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.ApprovePeriodAsync(Mst, 4, 2026, "ktt", null));
        Assert.Contains("1 khoản thu chi chưa rõ", error.Message);

        var confirmed = await f.Service.ConfirmEntryAsync(Mst, 4, 2026, "BANK:ST1:00001", "ketoan@test.vn");
        Assert.Equal("DEFAULT", confirmed!.MatchOrigin); // giữ nguyên để bộ xuất AMIS vẫn tự chọn TK 112 con
        var approved = await f.Service.ApprovePeriodAsync(Mst, 4, 2026, "ktt", null);
        Assert.Equal((PeriodApprovalStatus.Approved, 0), (approved.Approval!.Status, approved.Summary.NeedsReviewCount));
        Assert.Null(await f.Answer("BANK:ST1:00001", "Tạm ứng"));
    }

    [Fact]
    public async Task RecognisesInsuranceCashInternalTransfersAndExactInvoicePayments()
    {
        using var f = new Flow();
        await f.Invoices.UpsertInvoicesAsync(Mst, [new FdiInvoiceEntity
        {
            Id = "hd1261", CompanyTaxCode = Mst, InvoiceType = "PURCHASE", Shdon = 1261, Tdlap = new DateTime(2026, 3, 20),
            Nbten = "CÔNG TY CỔ PHẦN THƯƠNG MẠI VÀ DỊCH VỤ CƯỜNG QUỐC", Nbmst = "0100000001", Tgtttbso = 31278974, Dvtte = "VND"
        }]);
        await f.Upload(
            Tx(1, 1920000, 0, "+BHXH+103+00+TIG136I+00109+dong BHX H T07", "BAO HIEM XA HOI CO SO THANH XUAN"),
            Tx(2, 10000000, 0, "RT NOP QUY"),
            Tx(3, 31278974, 0, "TP TT CUONG QUOC HOA DON 1261", "CTY CP TMAI VA DICH VU CUONG QUOC"),
            Tx(4, 31278974, 0, "TT HOA DON 1261", "CTY TNHH KHAC HAN"),
            Tx(5, 30000000, 0, "TT MOT PHAN HOA DON 1261", "CTY CP TMAI VA DICH VU CUONG QUOC"),
            Tx(6, 5000000, 0, "Chuyen tien noi bo"));
        var rows = (await f.Run()).Entries.OrderBy(e => e.EntryId).ToList();

        Assert.Equal(["3383", "1111", "331", "331", "331", "331"], rows.Select(e => e.DebitAccount));
        Assert.All(rows, e => Assert.Equal("1121", e.CreditAccount));
        Assert.Equal(("HD_1261", "0100000001"), (rows[2].MatchedRuleCode, rows[2].PartnerTaxCode));
        Assert.Equal([4, 5], (await f.Overview.GetQuestionsAsync(Mst, 4, 2026, default)).Select(q => int.Parse(q.EntryId[^5..])).Order());
        Assert.Contains("kế toán xác nhận", rows[0].ReviewReason);
    }

    [Fact]
    public async Task AnswersCanBeClearedSuggestedAndNeverLandOnADifferentAmount()
    {
        using var f = new Flow();
        await f.Upload(Tx(1, 100, 0, "dot 1", "Tran Van B"), Tx(2, 200, 0, "dot 2", "TRẦN VĂN B"), Tx(3, 0, 300, "tra lai", "Tran Van B"));
        await f.Run();
        Assert.Null(await f.Answer("BANK:ST1:00001", "Lương", 999));
        var saved = await f.Answer("BANK:ST1:00001", "Lương", 100);
        Assert.Equal(("Lương", "khach@test.vn"), (saved!.Answer, saved.AnsweredBy));
        Assert.NotNull(saved.AnsweredAtUtc);

        var questions = (await f.Overview.GetQuestionsAsync(Mst, 4, 2026, default)).OrderBy(q => q.EntryId).ToList();
        Assert.Equal(["", "Lương", ""], questions.Select(q => q.Suggestion)); // tiền vào không lấy gợi ý của tiền ra

        var cleared = await f.Answer("BANK:ST1:00001", "", 100);
        Assert.Equal(("", "", (DateTime?)null), (cleared!.Answer, cleared.AnsweredBy, cleared.AnsweredAtUtc));
    }

    private static Step5EntryDto Paid(string id, string partner, string answer = "", string text = "chuyen tien") =>
        Entry(id, answer: answer) with { PartnerName = partner, Description = text };

    [Fact]
    public void FillsOnlyWhenPeopleAnsweredTheSamePartnerTheSameWayTwice()
    {
        static string[] Fill(params Step5EntryDto[] rows) { var l = rows.ToList(); AnswerMemory.Fill(l, []); return l.Select(e => e.CustomerAnswer).ToArray(); }

        // Ngân hàng chèn khoảng trắng vào tên vẫn là một đối tác.
        Assert.Equal(["Lương", "Lương", "Lương"], Fill(Paid("a", "CTY NHAT MINH", "Lương"), Paid("b", "Cty N hật Minh", "Lương"), Paid("c", "CTY N HAT MINH")));
        Assert.Equal(["Lương", ""], Fill(Paid("a", "X", "Lương"), Paid("b", "X")));
        Assert.Equal(["Lương", "Lương", "Tạm ứng", ""], Fill(Paid("a", "X", "Lương"), Paid("b", "X", "Lương"), Paid("c", "X", "Tạm ứng"), Paid("d", "X")));
        Assert.Equal(["Lương", "Lương", ""], Fill(Paid("a", "", "Lương"), Paid("b", "", "Lương"), Paid("c", "")));
        Assert.Equal(["Lương", "Lương", ""], Fill(Paid("a", "X", "Lương"), Paid("b", "X", "Lương"), Paid("c", "X", text: "nop BHXH T08")));
        Assert.Equal(["Lương", "Lương", ""], Fill(Paid("a", "X", "Lương"), Paid("b", "X", "Lương"), Paid("c", "X") with { SourceType = Step5SourceType.BankIn }));
        Assert.Equal(["Lương", "Lương", ""], Fill(Paid("a", "X", "Lương"), Paid("b", "X", "Lương"), Paid("c", "X") with { MatchOrigin = "RULE" }));
        // Câu web tự điền không được tính là bằng chứng để tự điền tiếp.
        Assert.Equal(["Lương", "", ""], Fill(Paid("a", "X", "Lương"), Paid("b", "X", "Lương") with { AutoAnswered = true }, Paid("c", "X")));
        var ask = MonthOverviewService.AskAccountant;
        Assert.Equal([ask, ask, ""], Fill(Paid("a", "X", ask), Paid("b", "X", ask), Paid("c", "X")));
    }

    [Fact]
    public async Task RememberedAnswersCanBeConfirmedChangedAndTurnedOff()
    {
        using var f = new Flow();
        await f.Upload(Tx(1, 100, 0, "dot 1", "Tran Van B"), Tx(2, 200, 0, "dot 2", "Tran Van B"), Tx(3, 300, 0, "dot 3", "TRAN VA N B"), Tx(4, 400, 0, "dot 4", "Tran Van B"));
        await f.Run();
        Task<List<MoneyQuestionDto>> Save(int row, string answer) => f.Overview.AnswerAsync(Mst, 4, 2026, [new($"BANK:ST1:0000{row}", answer)], "khach@test.vn", default);
        async Task<string[]> State() => (await f.Overview.GetQuestionsAsync(Mst, 4, 2026, default)).OrderBy(q => q.EntryId).Select(q => q.Answer + (q.AutoAnswered ? "*" : "")).ToArray();

        await Save(1, "Lương");
        Assert.Equal(3, (await Save(2, "Lương")).Count); // khoản vừa ghi và hai khoản được tự điền
        Assert.Equal(["Lương", "Lương", "Lương*", "Lương*"], await State());
        var auto = (await f.Step5.GetSnapshotAsync(Mst, 4, 2026))!.Entries.Single(e => e.EntryId == "BANK:ST1:00003");
        Assert.Contains(MonthOverviewService.AutoAnswerPrefix + "Lương", auto.ReviewReason);
        Assert.Equal((Step5EntryStatus.NeedsReview, "", (DateTime?)null), (auto.Status, auto.AnsweredBy, auto.AnsweredAtUtc));

        await Save(3, "Lương"); // xác nhận
        await Save(4, "");      // bỏ, không được điền lại kể cả khi phân loại lại
        Assert.Equal(["Lương", "Lương", "Lương", ""], await State());
        await f.Run();
        Assert.Equal(["Lương", "Lương", "Lương", ""], await State());
    }

    [Fact]
    public async Task ReclassifyingAndLaterMonthsUseEarlierAnswersButClosedMonthsStayPut()
    {
        using var f = new Flow();
        await f.Upload(Tx(1, 100, 0, "dot 1", "Tran Van B"));
        Step5PeriodSnapshotDto Month(int m, string approval, params Step5EntryDto[] rows) => Period(approval, rows) with { Month = m, PeriodKey = $"T{m:D2}.2026" };
        await f.Step5.SaveSnapshotAsync(Month(2, PeriodApprovalStatus.Approved, Paid("a", "Tran Van B", "Lương"), Paid("b", "Tran Van B", "Lương")));
        await f.Step5.SaveSnapshotAsync(Month(5, PeriodApprovalStatus.Draft, Paid("c", "Tran Van B")));
        await f.Step5.SaveSnapshotAsync(Month(6, PeriodApprovalStatus.Approved, Paid("d", "Tran Van B")));

        Assert.Equal(("Lương", true), (await f.Run()).Entries.Select(e => (e.CustomerAnswer, e.AutoAnswered)).Single());

        async Task<string> Of(int m) => (await f.Step5.GetSnapshotAsync(Mst, m, 2026))!.Entries.Single().CustomerAnswer;
        await f.Answer("BANK:ST1:00001", "Lương");
        Assert.Equal(("Lương", ""), (await Of(5), await Of(6)));
        // Đổi ý thì câu đã tự điền ở tháng sau cũng phải được hỏi lại.
        await f.Answer("BANK:ST1:00001", "Tạm ứng");
        Assert.Equal(("", ""), (await Of(5), await Of(6)));

        // Tháng đã duyệt mà số liệu không đổi thì chạy lại vẫn giữ duyệt.
        await f.Answer("BANK:ST1:00001", "");
        await f.Step5.UpdateSnapshotAsync(Mst, 4, 2026, s =>
        {
            s!.Entries[0] = s.Entries[0] with { AutoFillOff = false };
            return s with { Approval = s.Approval! with { Status = PeriodApprovalStatus.Approved } };
        });
        var closed = await f.Run();
        Assert.Equal((PeriodApprovalStatus.Approved, ""), (closed.Approval!.Status, closed.Entries.Single().CustomerAnswer));
    }

    /// <summary>Giả lập khách bấm trả lời đúng lúc máy chủ sắp ghi kết quả phân loại.</summary>
    private sealed class AnswerArrivesDuringRun(IStep5Repository inner) : IStep5Repository
    {
        public bool Armed { get; set; }
        public Task<Step5PeriodSnapshotDto?> GetSnapshotAsync(string mst, int month, int year, CancellationToken ct = default) => inner.GetSnapshotAsync(mst, month, year, ct);
        public Task SaveSnapshotAsync(Step5PeriodSnapshotDto snapshot, CancellationToken ct = default) => inner.SaveSnapshotAsync(snapshot, ct);
        public async Task<Step5PeriodSnapshotDto?> UpdateSnapshotAsync(string mst, int month, int year,
            Func<Step5PeriodSnapshotDto?, Step5PeriodSnapshotDto?> updater, CancellationToken ct = default)
        {
            if (Armed) await inner.UpdateEntryAsync(mst, month, year, "BANK:ST1:00001", e => MonthOverviewService.WithAnswer(e, "Lương", "khach@test.vn"), ct);
            Armed = false;
            return await inner.UpdateSnapshotAsync(mst, month, year, updater, ct);
        }
    }

    [Fact]
    public async Task AnAnswerSavedWhileReclassifyingIsNotOverwritten()
    {
        var dir = Directory.CreateTempSubdirectory("answer-race-").FullName;
        try
        {
            var step5 = new AnswerArrivesDuringRun(new LocalJsonStep5Repository(Path.Combine(dir, "step5.json")));
            var bank = new LocalJsonBankStatementRepository(Path.Combine(dir, "bank.json"));
            await bank.UpsertStatementPackageAsync(Account("VCB"), Statement("VCB", 4) with { Id = "ST1" }, [Tx(1, 100, 0, "khoan la")]);
            var service = new Step5ClassificationService(step5, new LocalJsonMasterDataRepository(Path.Combine(dir, "master.json")),
                new LocalJsonFdiRepository(Path.Combine(dir, "etax.json")), bank, new LocalJsonCFlowRepository(Path.Combine(dir, "cflow.json")));
            await service.RunClassificationAsync(Mst, 4, 2026);
            step5.Armed = true;
            Assert.Equal("Lương", Assert.Single((await service.RunClassificationAsync(Mst, 4, 2026)).Entries).CustomerAnswer);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task ManyAnswersAreSavedTogetherAndStaleRowsAreLeftOut()
    {
        using var f = new Flow();
        await f.Upload(Tx(1, 100, 0, "mot", "A"), Tx(2, 200, 0, "hai", "B"), Tx(3, 300, 0, "ba", "C"));
        await f.Run();
        var saved = await f.Overview.AnswerAsync(Mst, 4, 2026,
            [new("BANK:ST1:00001", "Lương", 100), new("BANK:ST1:00002", "Lương", 999), new("BANK:ST1:00003", "Lương", 300)], "khach@test.vn", default);
        Assert.Equal([100m, 300m], saved.Select(q => q.Amount));
        Assert.Equal(["", "Lương", "Lương"], (await f.Overview.GetQuestionsAsync(Mst, 4, 2026, default)).Select(q => q.Answer).Order());
    }

    [Theory]
    [InlineData(true, "CHUYEN VAY THEO HDVV SO 1202 2026 V V HDNT ZFUND TP iJ5I5N95/025954", "Tiền vay")]
    [InlineData(true, "TRA TIEN VAY DOT 1", "")]
    [InlineData(true, "TT CTY TP dot 1 don hang VNPAYB1HDT", "")]
    [InlineData(false, "RUT TIEN NOP QUY", "Rút tiền nộp quỹ")]
    [InlineData(false, "CHUYEN VAY THEO HD 12", "")]
    [InlineData(false, "TRA GOC VAY T5", "Trả tiền vay")]
    [InlineData(false, "MBCT TP TT ZFUND PHI DV THANG 04 20 26 D2CSCKUB/063040", "")]
    [InlineData(false, "TT KHOI LUONG THI CONG", "")]
    [InlineData(false, "TP TT LUONG T5", "Lương")]
    [InlineData(false, "MBCT TP TT THEO HDGK SO 1008 2026", "Trả thầu phụ, nhân công")]
    [InlineData(false, "TP TT CUONG QUOC HOA DON 1261", "Mua hàng, đã có hóa đơn")]
    public void SuggestsAnswersOnlyWhenTheTransferTextSaysSo(bool income, string text, string expected) =>
        Assert.Equal(expected, MonthOverviewService.GuessAnswer(Entry("a") with
        {
            SourceType = income ? Step5SourceType.BankIn : Step5SourceType.BankOut, Description = text
        }));
}
