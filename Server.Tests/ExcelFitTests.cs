using AmisAssistant.Server.BuildingBlocks.Excel;
using ClosedXML.Excel;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Xunit;

namespace Server.Tests;

public sealed class ExcelFitTests
{
    private const string LongName = "CÔNG TY TRÁCH NHIỆM HỮU HẠN MỘT THÀNH VIÊN THƯƠNG MẠI DỊCH VỤ XÂY DỰNG VÀ PHÁT TRIỂN CÔNG NGHỆ MẪU THỬ NGHIỆM";
    private const string LongAddress = "Số 123, Ngõ 45, Đường Mẫu Thử Nghiệm Rất Dài, Phường Mẫu, Quận Mẫu, Thành phố Hà Nội, Việt Nam";

    [Fact]
    public void InvoiceFilesShowWholeNamesAndAmounts()
    {
        var keep = Environment.GetEnvironmentVariable("EXCEL_SAMPLES");
        var temp = keep == null ? Directory.CreateTempSubdirectory() : Directory.CreateDirectory(keep);
        try
        {
            var date = new DateTime(2026, 1, 11);
            var invoices = Enumerable.Range(1, 3).Select(n => new FdiInvoiceDto
            {
                Id = $"{n}", CompanyTaxCode = "0000000027", InvoiceType = "PURCHASE", Khhdon = "C26TAA", Shdon = n,
                Nbmst = "0000000028", Nbten = n == 1 ? "Công ty A" : LongName, Nbdchi = LongAddress, Nmmst = "0000000027", Nmten = LongName,
                Tdlap = date, Tgtcthue = 123456789012, Tgtthue = 12345678901, Tgtttbso = 135802467913,
                Hdhhdvu = [new() { Ten = "Dịch vụ tư vấn thiết kế, thi công và bảo trì hệ thống điện nhẹ cho công trình mẫu theo hợp đồng số 01/2026/HĐKT ngày 05/01/2026",
                    Dvtinh = "Gói", Sluong = 1, Dgia = 123456789012, Thtien = 123456789012 }]
            }).ToList();
            var service = new FdiExcelExportService();
            var files = service.ExportInvoiceType(invoices, "0000000027", "PURCHASE", date, date, temp.FullName).CreatedFiles
                .Concat(service.ExportAnnualInvoiceType(invoices, "0000000027", "PURCHASE", 2026, temp.FullName).CreatedFiles);
            foreach (var file in files)
            {
                using var book = new XLWorkbook(file);
                var ws = book.Worksheet(file.Contains("Chi_tiet") ? "Invoices" : "Danh sách hóa đơn");
                var name = ws.CellsUsed(c => c.Value.IsText && c.GetText() == LongName).First();
                Assert.True(name.Style.Alignment.WrapText);
                Assert.True(ws.Row(name.Address.RowNumber).Height >= 45);
                var money = ws.CellsUsed(c => c.Value.IsNumber && c.GetDouble() == 123456789012).First();
                Assert.True(ws.Column(money.Address.ColumnNumber).Width >= 16);
            }
        }
        finally { if (keep == null) temp.Delete(true); }
    }

    [Fact]
    public void LongTextWrapsNumbersStayWholeAndTitlesDoNotStretchColumns()
    {
        using var book = new XLWorkbook();
        var ws = book.AddWorksheet("A");
        ws.Cell(1, 1).Value = LongName;
        ws.Cell(3, 1).Value = "STT";
        ws.Cell(3, 2).Value = "Tên";
        ws.Cell(3, 3).Value = "Số tiền";
        ws.Cell(4, 1).Value = 1;
        ws.Cell(4, 2).Value = LongName + " " + LongAddress;
        ws.Cell(4, 3).Value = 123456789012;
        ws.Cell(4, 3).Style.NumberFormat.Format = "#,##0";
        ws.Cell(5, 1).Value = 2;
        ws.Cell(5, 2).Value = "Ngắn";
        ws.Cell(7, 1).Value = LongName;
        ExcelFit.Fit(ws, 3);

        Assert.True(ws.Column(1).Width < 12);
        Assert.Equal(48, ws.Column(2).Width);
        Assert.True(ws.Column(3).Width >= 16);
        Assert.True(ws.Row(4).Height >= 60);
        Assert.True(ws.Row(5).Height < 25);
        Assert.False(ws.Cell(7, 1).Style.Alignment.WrapText);
    }

    [Fact]
    public void EveryRowIsAlignedTheSameWay()
    {
        using var book = new XLWorkbook();
        var ws = book.AddWorksheet("A");
        string[] headers = ["STT", "Ký hiệu", "Tên", "Số tiền"];
        for (var c = 0; c < headers.Length; c++) ws.Cell(1, c + 1).Value = headers[c];
        for (var r = 2; r <= 3; r++)
        {
            ws.Cell(r, 1).Value = r - 1;
            ws.Cell(r, 2).Value = "C26TAA";
            ws.Cell(r, 3).Value = r == 2 ? "Ngắn" : LongName;
            ws.Cell(r, 4).Value = 1234567;
        }
        ws.Cell(3, 4).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        ws.Cell(4, 3).Value = "Tổng cộng";
        ws.Cell(4, 3).Style.Font.Bold = true;
        ws.Cell(4, 3).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        ExcelFit.Fit(ws, 1);

        for (var r = 2; r <= 3; r++)
        {
            Assert.Equal(XLAlignmentHorizontalValues.Center, ws.Cell(r, 1).Style.Alignment.Horizontal);
            Assert.Equal(XLAlignmentHorizontalValues.Center, ws.Cell(r, 2).Style.Alignment.Horizontal);
            Assert.Equal(XLAlignmentHorizontalValues.Left, ws.Cell(r, 3).Style.Alignment.Horizontal);
            Assert.Equal(XLAlignmentHorizontalValues.Right, ws.Cell(r, 4).Style.Alignment.Horizontal);
            Assert.True(ws.Cell(r, 3).Style.Alignment.WrapText);
            for (var c = 1; c <= 4; c++) Assert.Equal(XLAlignmentVerticalValues.Center, ws.Cell(r, c).Style.Alignment.Vertical);
        }
        Assert.Equal(XLAlignmentHorizontalValues.Center, ws.Cell(4, 3).Style.Alignment.Horizontal);
    }

    [Fact]
    public void ColumnsSetInTheTemplateAreNeverNarrowed()
    {
        using var book = new XLWorkbook();
        var ws = book.AddWorksheet("A");
        ws.Column(1).Width = 70;
        ws.Cell(1, 1).Value = "Tên";
        ws.Cell(2, 1).Value = "Ngắn";
        ExcelFit.Fit(ws, 1);
        Assert.Equal(70, ws.Column(1).Width);
    }
}
