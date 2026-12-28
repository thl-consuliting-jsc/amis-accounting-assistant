using System.IO.Compression;
using AmisAssistant.Server.Modules.AccountingFlow.Application;
using AmisAssistant.Server.Modules.AccountingFlow.Contracts;
using AmisAssistant.Server.Modules.AccountingFlow.Infrastructure;
using AmisAssistant.Server.Modules.Bank.Contracts;
using AmisAssistant.Server.Modules.Bank.Infrastructure;
using AmisAssistant.Server.Modules.CFlow.Infrastructure;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using AmisAssistant.Server.Modules.MasterDataV2.Application;
using AmisAssistant.Server.Modules.MasterDataV2.Contracts;
using AmisAssistant.Server.Modules.MasterDataV2.Infrastructure;
using ClosedXML.Excel;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Xunit;

namespace Server.Tests;

/// <summary>Bảng lương vào sổ, nộp thuế, trả lương và vòng kế toán trình, kế toán trưởng duyệt.</summary>
public sealed class PayrollTests : IDisposable
{
    private const string Mst = "0123456789";
    private readonly string _dir = Directory.CreateTempSubdirectory("payroll-").FullName;
    private readonly LocalJsonMasterDataRepository _master;
    private readonly LocalJsonStep5Repository _step5;
    private readonly LocalJsonFdiRepository _tax;
    private readonly LocalJsonBankStatementRepository _bank;
    private readonly Step5ClassificationService _service;

    public PayrollTests()
    {
        _master = new(Path.Combine(_dir, "m.json"));
        _step5 = new(Path.Combine(_dir, "s.json"));
        _tax = new(Path.Combine(_dir, "i.json"));
        _bank = new(Path.Combine(_dir, "b.json"));
        _service = new(_step5, _master, _tax, _bank, new LocalJsonCFlowRepository(Path.Combine(_dir, "c.json")), _tax);
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private static BankTransactionRowDto Tx(string id, decimal paid, string text, int day = 20) =>
        new(id, "s1", Mst, "111", new DateTime(2026, 5, day), null, "FT" + id, paid, 0m, 0m, "VND", text, "", "", "", "",
            "UNMATCHED", "", "", "", "EXCEL", DateTime.UtcNow, DateTime.UtcNow);

    private Task Bank(params BankTransactionRowDto[] rows) => _bank.UpsertStatementPackageAsync(
        new BankAccountRowDto("a1", Mst, "MB", "MB", "111", "TP", "VND", "11211", true, "{}", "EXCEL", DateTime.UtcNow, DateTime.UtcNow),
        new BankStatementRowDto("s1", Mst, "a1", "MB", "111", new(2026, 5, 1), new(2026, 5, 31), 0, 0, 0, 0, rows.Length, "a.xlsx", null, "{}", "DRIVE",
            DateTime.UtcNow, DateTime.UtcNow), rows);

    /// <summary>File cả năm: tháng nằm ở cột phụ không tên, có dòng ký hiệu cột, dòng cộng và bảng BHXH riêng.</summary>
    private static PayrollMonth Sheet(int month, decimal bonus = 0m, bool insurance = true, int year = 2026)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("LUONG");
        void Row(IXLWorksheet s, int r, params object?[] cells)
        {
            for (var c = 0; c < cells.Length; c++)
                if (cells[c] is { } v) s.Cell(r, c + 1).Value = XLCellValue.FromObject(v);
        }
        Row(ws, 2, "BẢNG THANH TOÁN TIỀN LƯƠNG THÁNG 6/2026");
        Row(ws, 4, "Tháng", "Mã NV", "MST", "Họ và tên", "Chức vụ", "Lương cơ bản", null, "Tổng thu nhập", "Thu nhập chịu thuế", "Bảo hiểm phải khấu trừ", "Thuế TNCN phải khấu trừ", "Tổng tiền được lĩnh còn lại");
        Row(ws, 5, 1, "A", "B", "C", "D", 2, "Số công", 4, 5, 6, 7, 8);
        Row(ws, 6, "05NV1", "NV1", "001", "Người Quản Lý", "Giám đốc", 7000000, 5, 10000000 + bonus, 10000000, 0, 1000000, 9000000 + bonus, 5);
        Row(ws, 7, "05NV2", "NV2", "002", "Tống Văn Mẫu", "Khoán", 6000000, 5, 20000000, 20000000, 630000, 500000, 18870000, 5);
        Row(ws, 8, "05K3", "K3", "003", "Người Làm Khoán", "Khoán", 8000000, 5, 8000000, 8000000, 0, 800000, 7200000, 5);
        Row(ws, 9, "06NV1", "NV1", "001", "Người Quản Lý", "Giám đốc", 7000000, 5, 11000000, 11000000, 0, 1100000, 9900000, 6);
        Row(ws, 10, null, null, null, "Tổng cộng", null, null, null, 999999999, 0, 0, 0, 0);
        if (insurance)
        {
            var bh = wb.AddWorksheet("BHXH");
            Row(bh, 1, "THÁNG", "Mã NV", "Họ và tên", "Lương cơ bản", "Khấu trừ vào lương", null, null, null, "Công ty đóng");
            Row(bh, 2, null, null, null, null, "BHXH\n(8%)", "BHYT\n(1,5%)", "BHTN\n(1%)", "Tổng", "BHXH\n(17.5%)", "BHYT\n(3%)", "BHTN\n(1%)", "KPCĐ (2%)");
            Row(bh, 4, 5, "NV1", "Người Quản Lý", 0, 0, 0, 0, 0, 0, 0, 0);
            Row(bh, 5, 5, "NV2", "Tống Văn Mẫu", 6000000, 480000, 90000, 60000, 630000, 1050000, 180000, 60000, 0);
            Row(bh, 6, 6, "NV2", "Tống Văn Mẫu", 9000000, 720000, 135000, 90000, 945000, 1575000, 270000, 90000, 0);
        }
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        ms.Position = 0;
        return PayrollWorkbook.Read(ms, "bl.xlsx", year, month);
    }

    private Task<Step5PeriodSnapshotDto> Run(PayrollMonth? sheet) =>
        _service.RunClassificationAsync(Mst, 5, 2026, payroll: new PayrollInput(sheet));

    private static Step5EntryDto Of(Step5PeriodSnapshotDto snap, string id) => snap.Entries.Single(e => e.EntryId == "PAYROLL:" + id);

    [Fact]
    public async Task PayrollSheetBecomesTheMonthEndEntries()
    {
        await _master.UpsertRuleAsync(Mst, new("LU01", "Lương", "Lương quản lý", null, null, "64221", "334", null, "LUONG QUAN LY", null, true));
        var snap = await Run(Sheet(5));

        void Is(string id, string debit, string credit, decimal amount)
        {
            var e = Of(snap, id);
            Assert.Equal((debit, credit, amount, "2026-05-31"), (e.DebitAccount, e.CreditAccount, e.TotalAmount, e.DocDate));
        }
        Is("LUONG", "64221", "334", 30_000_000);
        Is("TNCN", "334", "3335", 1_500_000);
        Is("BHNLD:3383", "334", "3383", 480_000);
        Is("BHNLD:3384", "334", "3384", 90_000);
        Is("BHNLD:3385", "334", "3385", 60_000);
        Is("BHDN:3383", "64221", "3383", 1_050_000);
        Is("BHDN:3384", "64221", "3384", 180_000);
        Is("BHDN:3385", "64221", "3385", 60_000);
        // Người làm khoán không nằm trong 334 và phải có người chọn công trình.
        Is("KHOAN:003", "1542", "331", 8_000_000);
        Is("KHOAN:003:TNCN", "331", "3335", 800_000);
        Assert.Equal(Step5EntryStatus.AutoMatched, Of(snap, "LUONG").Status);
        Assert.Equal(Step5EntryStatus.NeedsReview, Of(snap, "KHOAN:003").Status);
        Assert.Equal(10, snap.Entries.Count);
        Assert.Empty(snap.Notes!);

        // Chạy lại không nhân đôi, không gửi bảng lương thì giữ nguyên, hết file thì bỏ.
        Assert.Equal(10, (await Run(Sheet(5))).Entries.Count);
        Assert.Equal(10, (await _service.RunClassificationAsync(Mst, 5, 2026)).Entries.Count);
        Assert.Equal(10, (await Run(new("", [], null, null, PayrollReader.Unavailable))).Entries.Count);
        Assert.Empty((await Run(null)).Entries);
    }

    [Fact]
    public async Task ProblemsInTheSheetReachTheAccountant()
    {
        Assert.Contains("không có dòng lương nào của tháng 7/2026", Sheet(7).Problem);
        Assert.NotEmpty(Sheet(5, year: 2025).Problem);

        var noInsurance = await Run(Sheet(5, insurance: false));
        Assert.Contains("chưa thấy bảng tính BHXH", Assert.Single(noInsurance.Notes!));
        Assert.DoesNotContain(noInsurance.Entries, e => e.EntryId.Contains(":BH"));

        // Có bảng BHXH nhưng quên điền tháng này: lương vẫn trừ 630.000 nên phải báo.
        var good = Sheet(5);
        Assert.NotEmpty(PayrollPosting.NoteFor(good with { Employee = new(0, 0, 0), Employer = new(0, 0, 0) }, 5));
        Assert.Empty(PayrollPosting.NoteFor(good, 5));

        var wrong = await Run(good with { People = good.People.Select(p => p with { Net = p.Net - 2_000_000 }).ToList() });
        Assert.Contains("lệch 4,000,000", Of(wrong, "LUONG").ReviewReason.Replace('.', ','));
    }

    [Theory]
    [InlineData("Thanh toan luong thang 05/2026", "334")]
    [InlineData("TT tien luong T5", "334")]
    [InlineData("Thanh toan khoi luong thang 5 cong trinh A", "331")]
    [InlineData("Chuyen tien Luong Thi Hoa", "331")]
    [InlineData("Nop thue GTGT quy 1/2026", "33311")]
    [InlineData("NTDT+KB:0011+TM:1001+ST:500", "3335")]
    [InlineData("Nop thue TNDN tam tinh quy 1", "3334")]
    [InlineData("NTDT TM:1001 TM:1701", "331")]          // nhiều loại thuế, để kế toán chọn
    [InlineData("Thanh toan hoa don gom ca thue GTGT", "331")]
    public async Task BankTextShowsSalaryAndTaxPayments(string text, string debit)
    {
        await Bank(Tx("1", 5_000_000, text));
        var e = Assert.Single((await Run(null)).Entries);
        Assert.Equal((debit, Step5EntryStatus.NeedsReview), (e.DebitAccount, e.Status));
    }

    [Fact]
    public async Task TaxReceiptsAreMatchedWithTheStatement()
    {
        GiayNopTienEntity Receipt(string no, string amount, string status = "Nộp thuế thành công") => new()
        {
            Id = no, UserName = Mst, MaGiaoDich = no, SoGnt = no, SoTien = amount, TrangThai = status, NgayLapGNT = new DateTime(2026, 5, 19), NgayNopThue = "19/05/2026 10:00:00"
        };
        await _tax.UpsertGiayNopTienAsync(Mst, [Receipt("G1", "5.500.000"), Receipt("G2", "7000000"), Receipt("G3", "900000", "Nộp thuế không thành công")]);
        await Bank(Tx("1", 5_500_000, "NSNN 0011"), Tx("2", 1_000, "phi"));
        var snap = await Run(null);
        Assert.Contains("Khớp giấy nộp tiền thuế G1", snap.Entries.Single(e => e.SourceId == "1").ReviewReason);
        Assert.Contains("G2", Assert.Single(snap.Notes!));
    }

    private static bool Allows(string role, string action, params string[] rights)
    {
        var http = new DefaultHttpContext();
        http.Request.Method = "POST";
        http.Request.RouteValues["taxCode"] = Mst;
        var w = new Workspace(Guid.NewGuid(), "A", role, new HashSet<string>(), new Dictionary<string, HashSet<string>> { [Mst] = [.. rights] });
        return WorkspaceGate.Allows(w, http.Request, new ControllerActionDescriptor { ControllerName = "Step5", ActionName = action });
    }

    [Fact]
    public async Task AccountantSubmitsAndOnlyTheChiefAccountantApproves()
    {
        string[] staff = ["DRIVE:READ", "DRIVE:WRITE", "EINVOICE:VIEW"];
        foreach (var action in new[] { "RunClassification", "UpdateEntry", "ConfirmEntry", "SubmitForApproval" }) Assert.True(Allows("ACCOUNTANT", action, staff));
        foreach (var action in new[] { "ApprovePeriod", "RejectPeriod" })
        {
            Assert.False(Allows("ACCOUNTANT", action, staff));
            Assert.True(Allows("CHIEF_ACCOUNTANT", action, staff));
        }

        await _master.UpsertProjectAsync(Mst, new("NHA1", "Nhà 1", "Thi công", "Đang làm", null, null, 0m, MasterSyncStatus.SyncedAmis));
        await Bank(Tx("1", 27_870_000, "Thanh toan luong thang 5"), Tx("2", 1_920_000, "+BHXH+ nop thang 5"), Tx("3", 700_000, "chuyen tien"));
        Task<Step5PeriodSnapshotDto> Submit() => _service.SubmitForApprovalAsync(Mst, 5, 2026, "ketoan@x.vn");
        Task Edit(string id, string debit, string credit, string project = "") =>
            _service.UpdateEntryAsync(Mst, 5, 2026, id, new(debit, credit, null, null, null, project, null, null, false));

        // Kế toán: còn khoản chưa rõ và người khoán chưa có công trình thì chưa trình được.
        var snap = await Run(Sheet(5));
        await Assert.ThrowsAsync<InvalidOperationException>(Submit);
        await Edit(snap.Entries.Single(e => e.SourceId == "3").EntryId, "6422", "1121");
        await Assert.ThrowsAsync<InvalidOperationException>(Submit);
        await Edit("PAYROLL:KHOAN:003", "1542", "331", "NHA1");
        await _service.ConfirmEntryAsync(Mst, 5, 2026, "PAYROLL:KHOAN:003:TNCN", "ketoan@x.vn");
        Assert.Equal(("SUBMITTED", "ketoan@x.vn"), ((await Submit()).Approval!.Status, (await _service.GetCurrentAsync(Mst, 5, 2026)).Approval!.SubmittedBy));

        // Kế toán trưởng trả lại, kế toán sửa và trình lại, kế toán trưởng duyệt.
        var rejected = await _service.RejectPeriodAsync(Mst, 5, 2026, "ktt@x.vn", "Xem lại lương");
        Assert.Equal(("REJECTED", "Xem lại lương"), (rejected.Approval!.Status, rejected.Approval.ReviewNote));
        await Submit();
        var approved = await _service.ApprovePeriodAsync(Mst, 5, 2026, "ktt@x.vn", "ok");
        Assert.Equal(("APPROVED", "ketoan@x.vn", "ktt@x.vn"), (approved.Approval!.Status, approved.Approval.SubmittedBy, approved.Approval.ReviewedBy));

        // Đã duyệt: kế toán không hạ được trạng thái, chạy lại không đổi số thì vẫn duyệt, bảng lương đổi thì phải duyệt lại.
        await Assert.ThrowsAsync<InvalidOperationException>(Submit);
        Assert.Equal("APPROVED", (await Run(Sheet(5))).Approval!.Status);

        var (zip, _, _) = await new Step6ExportService(_step5, _master, invoiceRepo: _tax, bankRepo: _bank).BuildAmisPackageZipAsync(Mst, 5, 2026);
        using (var archive = new ZipArchive(new MemoryStream(zip)))
        {
            List<string[]> Rows(string file, params string[] columns)
            {
                using var stream = archive.Entries.Single(e => e.Name.Contains(file)).Open();
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                using var wb = new XLWorkbook(copy);
                var ws = wb.Worksheets.First();
                var header = ws.RowsUsed().First(r => r.CellsUsed().Any(c => c.GetString() == columns[0]));
                var at = columns.Select(n => header.CellsUsed().First(c => c.GetString() == n).Address.ColumnNumber).ToArray();
                return ws.RowsUsed().Where(r => r.RowNumber() > header.RowNumber()).Select(r => at.Select(c => r.Cell(c).GetString()).ToArray()).ToList();
            }
            var journal = Rows("Chung_tu_NVK", "Số chứng từ (*)", "TK Nợ (*)", "TK Có (*)", "Số tiền");
            Assert.Contains(journal, r => r is ["5NV01", "6422", "334", "30000000"]);
            Assert.Equal(3, journal.Count(r => r[0] == "5NV03")); // BHXH, BHYT, BHTN chung một chứng từ
            Assert.Contains(journal, r => r is ["5NV05", "1542", "331", "8000000"]);
            var paid = Rows("Phieu_chi", "Số chứng từ (*)", "TK Nợ (*)", "Số tiền").Where(r => r[1].StartsWith("338")).ToList();
            Assert.Equal([("3383", "1530000"), ("3384", "270000"), ("3385", "120000")], paid.Select(r => (r[1], r[2])));
            Assert.Single(paid.Select(r => r[0]).Distinct());
        }

        var changed = await Run(Sheet(5, bonus: 1_000_000));
        Assert.Equal("DRAFT", changed.Approval!.Status);
        Assert.Equal(31_000_000, Of(changed, "LUONG").TotalAmount);
        Assert.Equal("NHA1", Of(changed, "KHOAN:003").ProjectCode);                 // phần kế toán sửa còn nguyên
        Assert.Equal("ketoan@x.vn", Of(changed, "KHOAN:003:TNCN").ConfirmedBy);
    }
}
