using AmisAssistant.Server.Modules.Bank.Domain;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Xunit;

namespace Server.Tests;

public class BankStatementClassifierTests
{
    [Fact]
    public void InspectDetectsMbBankStatementFromExcelContentAndBuildsStandardPath()
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Sheet1");
        ws.Cell("C1").Value = "SAO KÊ CHI TIẾT TÀI KHOẢN\nAccount Statement";
        ws.Cell("H1").Value = "NGÂN HÀNG TMCP QUÂN ĐỘI\nMilitary Commercial Joint Stock Bank";
        ws.Cell("C2").Value = "Từ ngày/From:01/01/2026 00:00:00 Đến ngày/To:31/01/2026 23:59:59";
        ws.Cell("H2").Value = "Chi nhánh/Branch: VN0010057 - CN Hoan Kiem";
        ws.Cell("H4").Value = "Tài khoản/Account No: 5862568888\nMã số thuế/Tax code: 0000000001\nLoại tiền/Currency: VND";
        ws.Cell("A6").Value = "Số dư đầu kỳ/ Opening Balance: 10,000,000 VND";
        ws.Cell("A7").Value = "STT";
        ws.Cell("B7").Value = "NGÀY GIAO DỊCH";
        ws.Cell("C7").Value = "NGÀY HẠCH TOÁN";
        ws.Cell("D7").Value = "PHÁT SINH NỢ";
        ws.Cell("E7").Value = "PHÁT SINH CÓ";
        ws.Cell("F7").Value = "SỐ DƯ";
        ws.Cell("A8").Value = 1;
        ws.Cell("B8").Value = "15/01/2026 09:00:00";
        ws.Cell("D8").Value = 1500000;
        ws.Cell("E8").Value = 0;
        ws.Cell("A9").Value = 2;
        ws.Cell("B9").Value = "20/01/2026 10:30:00";
        ws.Cell("D9").Value = 0;
        ws.Cell("E9").Value = 2500000;

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        ms.Position = 0;

        var result = BankStatementClassifier.Inspect("0000000001", "Sao ke 5862568888 - T01.2026.xlsx", ms, ms.Length);

        Assert.Equal("MB", result.BankCode);
        Assert.Equal("5862568888", result.AccountNumber);
        Assert.Equal(2026, result.Year);
        Assert.Equal(1, result.Month);
        Assert.Equal("2026-01-01", result.PeriodFrom);
        Assert.Equal("2026-01-31", result.PeriodTo);
        Assert.Equal("0000000001", result.DetectedTaxCode);
        Assert.False(result.TaxCodeMismatch);
        Assert.Equal(2, result.TransactionCount);
        Assert.Equal(1500000m, result.TotalDebit);
        Assert.Equal(2500000m, result.TotalCredit);
        Assert.Equal(10000000m, result.OpeningBalance);
        Assert.Equal("HIGH", result.Confidence);
        Assert.Equal("01_0000000001_SaoKe_MB_5862568888_202601.xlsx", result.SuggestedFileName);
        Assert.Equal("Bước 2 - Tải sao kê ngân hàng / Năm 2026 / 01_0000000001_SaoKe_MB_5862568888_202601.xlsx", result.TargetDrivePath);
        Assert.Equal("0000000001-202601-MB-5862568888", result.ManagedKey);
    }

    [Fact]
    public void InspectFlagsTaxCodeMismatchAndDetectsOtherBanks()
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Statement");
        ws.Cell("A1").Value = "NGÂN HÀNG TMCP NGOẠI THƯƠNG VIỆT NAM - VIETCOMBANK";
        ws.Cell("A2").Value = "Số tài khoản: 0011009988776";
        ws.Cell("A3").Value = "Mã số thuế: 9999999999";
        ws.Cell("A4").Value = "Từ ngày: 01/03/2026 Đến ngày: 31/03/2026";

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        ms.Position = 0;

        var result = BankStatementClassifier.Inspect("0000000001", "vcb_march.xlsx", ms, ms.Length);

        Assert.Equal("VCB", result.BankCode);
        Assert.Equal("0011009988776", result.AccountNumber);
        Assert.Equal(2026, result.Year);
        Assert.Equal(3, result.Month);
        Assert.True(result.TaxCodeMismatch);
        Assert.Contains(result.Warnings, w => w.Contains("MST trong file sao kê"));
        Assert.Equal("03_0000000001_SaoKe_VCB_0011009988776_202603.xlsx", result.SuggestedFileName);
    }

    [Fact]
    public void InspectFallsBackToFileNameForLegacyFormats()
    {
        using var ms = new MemoryStream([0x25, 0x50, 0x44, 0x46]); // %PDF stub
        var result = BankStatementClassifier.Inspect("0000000001", "SaoKe_Techcombank_1903555666777_T08.2026.pdf", ms, ms.Length);

        Assert.Equal("TCB", result.BankCode);
        Assert.Equal("1903555666777", result.AccountNumber);
        Assert.Equal(2026, result.Year);
        Assert.Equal(8, result.Month);
        Assert.Equal("08_0000000001_SaoKe_TCB_1903555666777_202608.pdf", result.SuggestedFileName);
    }

    [Fact]
    public void ParseStandardFileNameExtractsMetadataCleanly()
    {
        var parsed = BankStatementClassifier.ParseStandardFileName("10_0000000001_SaoKe_MB_5862568888_202610.xlsx");
        Assert.Equal("MB", parsed.BankCode);
        Assert.Equal("MB Bank", parsed.BankName);
        Assert.Equal("5862568888", parsed.AccountNumber);
        Assert.Equal(2026, parsed.Year);
        Assert.Equal(10, parsed.Month);
        Assert.Equal("Bước 2 - Tải sao kê ngân hàng / Năm 2026 / 10_0000000001_SaoKe_MB_5862568888_202610.xlsx", parsed.DrivePath);
    }

    [Fact]
    public void WorkspaceGateEnforcesBankStatementsPermissions()
    {
        var viewer = new Workspace(
            Guid.NewGuid(), "Org", "VIEWER",
            new HashSet<string>(),
            new Dictionary<string, HashSet<string>>
            {
                ["0000000001"] = new(["DRIVE:READ"])
            });

        var writer = new Workspace(
            Guid.NewGuid(), "Org", "ACCOUNTANT",
            new HashSet<string>(),
            new Dictionary<string, HashSet<string>>
            {
                ["0000000001"] = new(["DRIVE:READ", "DRIVE:WRITE"])
            });

        HttpRequest MakeReq(string method, string? taxCode = "0000000001")
        {
            var ctx = new DefaultHttpContext();
            ctx.Request.Method = method;
            if (taxCode != null) ctx.Request.RouteValues["taxCode"] = taxCode;
            return ctx.Request;
        }

        ControllerActionDescriptor Action(string name) => new() { ControllerName = "BankStatements", ActionName = name };

        Assert.True(WorkspaceGate.Allows(viewer, MakeReq("GET", null), Action("Catalog")));
        Assert.True(WorkspaceGate.Allows(viewer, MakeReq("GET"), Action("List")));
        Assert.True(WorkspaceGate.Allows(viewer, MakeReq("GET"), Action("Download")));
        Assert.True(WorkspaceGate.Allows(viewer, MakeReq("GET"), Action("Overview")));
        Assert.True(WorkspaceGate.Allows(viewer, MakeReq("GET"), Action("Transactions")));
        Assert.False(WorkspaceGate.Allows(viewer, MakeReq("POST"), Action("Inspect")));
        Assert.False(WorkspaceGate.Allows(viewer, MakeReq("POST"), Action("Upload")));
        Assert.False(WorkspaceGate.Allows(viewer, MakeReq("POST"), Action("PublishSnapshot")));

        Assert.True(WorkspaceGate.Allows(writer, MakeReq("POST"), Action("Inspect")));
        Assert.True(WorkspaceGate.Allows(writer, MakeReq("POST"), Action("Upload")));
        Assert.True(WorkspaceGate.Allows(writer, MakeReq("POST"), Action("PublishSnapshot")));
        Assert.False(WorkspaceGate.Allows(writer, MakeReq("POST", "9999999999"), Action("Upload")));
    }

    [Fact]
    public void ParserReversesDescendingMbStatementSplitsFeeVatAndReconcilesBalance()
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Sheet1");
        ws.Cell("H1").Value = "NGÂN HÀNG TMCP QUÂN ĐỘI";
        ws.Cell("C2").Value = "Từ ngày/From:01/01/2026 00:00:00 Đến ngày/To:31/01/2026 23:59:59";
        ws.Cell("H4").Value = "Tài khoản/Account No: 5862568888\nMã số thuế/Tax code: 0000000001\nLoại tiền/Currency: VND";
        ws.Cell("A6").Value = "Số dư đầu kỳ/ Opening Balance: 10,000,000 VND";
        ws.Cell("A7").Value = "STT";
        ws.Cell("B7").Value = "NGÀY GIAO DỊCH";
        ws.Cell("C7").Value = "NGÀY HẠCH TOÁN";
        ws.Cell("D7").Value = "PHÁT SINH NỢ";
        ws.Cell("E7").Value = "PHÁT SINH CÓ";
        ws.Cell("F7").Value = "SỐ DƯ";
        ws.Cell("G7").Value = "ĐƠN VỊ THỤ HƯỞNG/ĐƠN VỊ CHUYỂN";
        ws.Cell("H7").Value = "NỘI DUNG";
        ws.Cell("I7").Value = "BÚT TOÁN";
        ws.Cell("J7").Value = "PHÍ DỊCH VỤ";
        ws.Cell("K7").Value = "THUẾ GTGT";

        // Row 8 is NEWER (31/01), Row 9 is OLDER (05/01) -> parser must reverse to chronological order
        ws.Cell("A8").Value = 1;
        ws.Cell("B8").Value = "31/01/2026 16:00:00";
        ws.Cell("C8").Value = "31/01/2026";
        ws.Cell("D8").Value = 2000000;
        ws.Cell("E8").Value = 0;
        ws.Cell("F8").Value = 12989000;
        ws.Cell("G8").Value = "CONG TY A";
        ws.Cell("H8").Value = "THANH TOAN HD";
        ws.Cell("I8").Value = "FT26031001";
        ws.Cell("J8").Value = 10000;
        ws.Cell("K8").Value = 1000;

        ws.Cell("A9").Value = 2;
        ws.Cell("B9").Value = "05/01/2026 09:00:00";
        ws.Cell("C9").Value = "05/01/2026";
        ws.Cell("D9").Value = 0;
        ws.Cell("E9").Value = 5000000;
        ws.Cell("F9").Value = 15000000;
        ws.Cell("G9").Value = "KHACH HANG B";
        ws.Cell("H9").Value = "THU TIEN HANG";
        ws.Cell("I9").Value = "FT26005001";

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        ms.Position = 0;

        var parsed = BankStatementParser.Parse("0000000001", "Sao ke 5862568888 - T01.2026.xlsx", ms, ms.Length);

        // 2 main tx + 1 PHI + 1 THUE_PHI = 4 rows, ordered chronologically (05/01 first, 31/01 + fee/vat next)
        Assert.Equal(4, parsed.Transactions.Count);
        Assert.Equal("FT26005001", parsed.Transactions[0].RefNo);
        Assert.Equal("FT26031001", parsed.Transactions[1].RefNo);
        Assert.Equal("PHI", parsed.Transactions[2].Kind);
        Assert.Equal("THUE_PHI", parsed.Transactions[3].Kind);
        Assert.Equal(10000000m, parsed.OpeningBalance);
        Assert.Equal(5000000m, parsed.TotalCredit);
        Assert.Equal(2011000m, parsed.TotalDebit);
        Assert.Equal(12989000m, parsed.CalculatedClosingBalance);
        Assert.True(parsed.IsMatched);
    }
}
