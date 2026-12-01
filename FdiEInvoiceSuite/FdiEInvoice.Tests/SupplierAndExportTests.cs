using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ClosedXML.Excel;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Xunit;

namespace FdiEInvoice.Tests
{
    public class SupplierAndExportTests
    {
        private class MockSupplierHandler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string url = request.RequestUri!.ToString();
                if (url.Contains("api.vietqr.io/v2/business/0111491628"))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("{\"code\":\"00\",\"data\":{\"name\":\"CÔNG TY CỔ PHẦN THL CONSULTING\",\"address\":\"Hà Nội\"}}", Encoding.UTF8, "application/json")
                    });
                }
                if (url.Contains("masothue.com") && url.Contains("9999999999"))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("<html><body>Tình trạng: Ngừng hoạt động nhưng chưa hoàn thành thủ tục đóng MST</body></html>", Encoding.UTF8, "text/html")
                    });
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
        }

        [Fact]
        public async Task LookupTaxpayerAsync_DetectsActiveAndRiskySuppliers()
        {
            var svc = new SupplierRiskService(new HttpClient(new MockSupplierHandler()));

            var active = await svc.LookupTaxpayerAsync("0111491628");
            Assert.True(active.StatusChecked);
            Assert.Equal("NNT đang hoạt động", active.Status);
            Assert.False(PostgresFdiRepository.IsRiskyStatus(active.Status));

            var risky = await svc.LookupTaxpayerAsync("9999999999");
            Assert.True(risky.StatusChecked);
            Assert.Contains("ngừng hoạt động", risky.Status, StringComparison.OrdinalIgnoreCase);
            Assert.True(PostgresFdiRepository.IsRiskyStatus(risky.Status));
        }

        [Fact]
        public void BuildInvoicesWorkbookBytes_ProducesAll4FdiSheetsWithAccurateTotals()
        {
            var sold = new List<FdiInvoiceEntity>
            {
                new()
                {
                    InvoiceType = "SOLD", Khmshdon = 1, Khhdon = "C26TND", Shdon = 89, Tdlap = new DateTime(2026, 10, 29),
                    Nbmst = "0111154196", Nbten = "CÔNG TY CỔ PHẦN ZFUND", Nmmst = "001086046528", Nmten = "Chu Hải Đăng",
                    Tgtcthue = 1000000, Tgtthue = 100000, Tgtttbso = 1100000,
                    Lines = new List<HdHhdVuEntity>
                    {
                        new() { Stt = 1, Tchat = 1, Ten = "Dịch vụ A", Dvtinh = "Gói", Sluong = 1, Dgia = 1000000, Thtien = 1000000, Ltsuat = "10%", Tthue = 100000 }
                    }
                }
            };
            var purchase = new List<FdiInvoiceEntity>
            {
                new()
                {
                    InvoiceType = "PURCHASE", Khmshdon = 1, Khhdon = "C26TYZ", Shdon = 35, Tdlap = new DateTime(2026, 10, 30),
                    Nbmst = "0111491628", Nbten = "CÔNG TY CỔ PHẦN THL CONSULTING", Nmmst = "0111154196", Nmten = "CÔNG TY CỔ PHẦN ZFUND",
                    Tgtcthue = 7000000, Tgtthue = 560000, Tgtttbso = 7560000,
                    Lines = new List<HdHhdVuEntity>
                    {
                        new() { Stt = 1, Tchat = 1, Ten = "Phí tư vấn", Dvtinh = "Tháng", Sluong = 1, Dgia = 7000000, Thtien = 7000000, Ltsuat = "8%", Tthue = 560000 }
                    }
                }
            };

            var exporter = new ExcelAndRenderService();
            byte[] bytes = exporter.BuildInvoicesWorkbookBytes(sold, purchase);

            using var wb = new XLWorkbook(new MemoryStream(bytes));
            Assert.Equal(4, wb.Worksheets.Count);
            Assert.True(wb.Worksheets.Contains("Tổng quát bán ra"));
            Assert.True(wb.Worksheets.Contains("Chi tiết bán ra"));
            Assert.True(wb.Worksheets.Contains("Tổng quát mua vào"));
            Assert.True(wb.Worksheets.Contains("Chi tiết mua vào"));

            var wsSold = wb.Worksheet("Tổng quát bán ra");
            Assert.Equal(89, wsSold.Cell(2, 4).GetValue<int>());
            Assert.Equal(1100000, wsSold.Cell(2, 17).GetValue<double>());

            var wsPurDetail = wb.Worksheet("Chi tiết mua vào");
            Assert.Equal("Phí tư vấn", wsPurDetail.Cell(2, 12).GetString());
            Assert.Equal(560000, wsPurDetail.Cell(2, 20).GetValue<double>());

            string html = exporter.RenderInvoiceHtml(sold[0]);
            Assert.Contains("C26TND", html);
            Assert.Contains("CÔNG TY CỔ PHẦN ZFUND", html);
        }

        [Fact]
        public async Task ExportFdiFourFiles_GeneratesExactNamesAndColumns()
        {
            var sold = new List<FdiInvoiceDto>
            {
                new()
                {
                    CompanyTaxCode = "0111154196", InvoiceType = "SOLD", Khmshdon = 1, Khhdon = "C26TND", Shdon = 89,
                    Tdlap = new DateTime(2026, 10, 29),
                    Nbmst = "0111154196", Nbten = "CÔNG TY CỔ PHẦN ZFUND",
                    Nmmst = "001086046528", Nmten = "Chu Hải Đăng",
                    Tgtcthue = 1000000, Tgtthue = 100000, Tgtttbso = 1100000,
                    FileName = "0111154196_1_C26TND_89",
                    Hdhhdvu = new List<FdiInvoiceItemDto>
                    {
                        new() { Stt = 1, Tchat = 1, Ten = "Dịch vụ phần mềm", Dvtinh = "Gói", Sluong = 1, Dgia = 1000000, Thtien = 1000000, Tsuat = 0.1, Tthue = 100000 }
                    }
                }
            };
            var purchase = new List<FdiInvoiceDto>
            {
                new()
                {
                    CompanyTaxCode = "0111154196", InvoiceType = "PURCHASE", Khmshdon = 1, Khhdon = "C26TYZ", Shdon = 35,
                    Tdlap = new DateTime(2026, 10, 30),
                    Nbmst = "0111491628", Nbten = "CÔNG TY CỔ PHẦN THL CONSULTING",
                    Nmmst = "0111154196", Nmten = "CÔNG TY CỔ PHẦN ZFUND",
                    Tgtcthue = 7000000, Tgtthue = 560000, Tgtttbso = 7560000,
                    FileName = "0111491628_1_C26TYZ_35",
                    Hdhhdvu = new List<FdiInvoiceItemDto>
                    {
                        new() { Stt = 1, Tchat = 1, Ten = "Phí tư vấn quản trị", Dvtinh = "Tháng", Sluong = 1, Dgia = 7000000, Thtien = 7000000, Tsuat = 0.08, Tthue = 560000 }
                    }
                }
            };

            string testDir = Path.Combine(Path.GetTempPath(), "fdi_test_export_" + Guid.NewGuid().ToString("N"));
            var pipeline = new FdiExportPipelineService();

            var from = new DateTime(2026, 10, 31);
            var to = new DateTime(2026, 11, 30);

            var res = await pipeline.ExecuteFullExportAsync(
                "0111154196",
                "ALL",
                from,
                to,
                testDir,
                includeHtml: true,
                includeXml: false,
                includePdf: false,
                purchase,
                sold);

            try
            {
                Assert.True(Directory.Exists(res.CompanyDir));
                Assert.Equal(4, res.ExcelFiles.Count);

                // Verify exact 4 file names
                string fBanRaSummary = Path.Combine(res.CompanyDir, "0111154196_HDCTBanRa 31-10-2026_30-11-2026.xlsx");
                string fMuaVaoSummary = Path.Combine(res.CompanyDir, "0111154196_HDCTMuaVao 31-10-2026_30-11-2026.xlsx");
                string fBanRaDetail = Path.Combine(res.CompanyDir, "Chi_tiet_HD_ban_ra_theo_tung_san_pham_31-10-2026_30-11-2026.xlsx");
                string fMuaVaoDetail = Path.Combine(res.CompanyDir, "Chi_tiet_HD_mua_vao_theo_tung_san_pham_31-10-2026_30-11-2026.xlsx");

                Assert.True(File.Exists(fBanRaSummary), "File HDCTBanRa must exist");
                Assert.True(File.Exists(fMuaVaoSummary), "File HDCTMuaVao must exist");
                Assert.True(File.Exists(fBanRaDetail), "File Chi_tiet_HD_ban_ra must exist");
                Assert.True(File.Exists(fMuaVaoDetail), "File Chi_tiet_HD_mua_vao must exist");

                // Check Summary Excel headers (22 cols, row 6)
                using var wbSum = new XLWorkbook(fBanRaSummary);
                var wsSum = wbSum.Worksheet("Danh sách hóa đơn");
                Assert.Equal("DANH SÁCH HÓA ĐƠN", wsSum.Cell(3, 1).GetString());
                Assert.Equal("STT", wsSum.Cell(6, 1).GetString());
                Assert.Equal("Tên file xuất hóa đơn (XML/HTML/PDF)", wsSum.Cell(6, 22).GetString());

                // Check Detail Excel headers (46 cols, row 2)
                using var wbDet = new XLWorkbook(fBanRaDetail);
                var wsDet = wbDet.Worksheet("Invoices");
                Assert.Equal("Mẫu số HD", wsDet.Cell(2, 1).GetString());
                Assert.Equal("Ngày CQT ký số", wsDet.Cell(2, 46).GetString());
            }
            finally
            {
                try { Directory.Delete(testDir, recursive: true); } catch { }
            }
        }
    }
}
