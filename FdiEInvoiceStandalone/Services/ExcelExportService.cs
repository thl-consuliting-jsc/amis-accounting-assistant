using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ClosedXML.Excel;
using FdiEInvoiceStandalone.Models;

namespace FdiEInvoiceStandalone.Services
{
    public class ExcelExportService
    {
        private readonly LocalStoreService _store;
        private readonly XmlAndRenderService _render;

        public ExcelExportService(LocalStoreService store, XmlAndRenderService render)
        {
            _store = store;
            _render = render;
        }

        public async Task<(byte[] ExcelBytes, string ExcelFileName, string ExportedFolder, int HtmlCount, int XmlCount, int PdfCount)> ExportFdiPackageAsync(ExportPackagePayload req)
        {
            string compMst = req.CompanyTaxCode.Trim();
            var sold = req.InvoiceType is "ALL" or "SOLD"
                ? await _store.QueryInvoicesAsync(new InvoiceFilterQuery { CompanyTaxCode = compMst, InvoiceType = "SOLD", DateFrom = req.DateFrom, DateTo = req.DateTo })
                : new List<FdiInvoice>();

            var purchase = req.InvoiceType is "ALL" or "PURCHASE"
                ? await _store.QueryInvoicesAsync(new InvoiceFilterQuery { CompanyTaxCode = compMst, InvoiceType = "PURCHASE", DateFrom = req.DateFrom, DateTo = req.DateTo })
                : new List<FdiInvoice>();

            string targetRoot = string.IsNullOrWhiteSpace(req.OutputFolder)
                ? Path.Combine(AppContext.BaseDirectory, "Data", "Exports", compMst)
                : req.OutputFolder.Trim();
            Directory.CreateDirectory(targetRoot);

            int htmlCount = 0, xmlCount = 0, pdfCount = 0;
            bool needFiles = req.IncludeHtml || req.IncludeXml || req.IncludePdf;
            if (needFiles)
            {
                foreach (var inv in sold.Concat(purchase))
                {
                    string subFolder = Path.Combine(targetRoot, inv.InvoiceType == "SOLD" ? "sold" : "purchase");
                    Directory.CreateDirectory(subFolder);

                    if (req.IncludeXml && !string.IsNullOrWhiteSpace(inv.XmlFilePath) && File.Exists(inv.XmlFilePath))
                    {
                        string destXml = Path.Combine(subFolder, $"{inv.Khmshdon}_{inv.Khhdon}_{inv.Shdon}.xml");
                        File.Copy(inv.XmlFilePath, destXml, overwrite: true);
                        xmlCount++;
                    }

                    if (req.IncludeHtml || req.IncludePdf)
                    {
                        var (hPath, pPath) = await _render.WriteHtmlAndPdfAsync(inv, subFolder, req.IncludeHtml, req.IncludePdf);
                        if (!string.IsNullOrWhiteSpace(hPath)) htmlCount++;
                        if (!string.IsNullOrWhiteSpace(pPath)) pdfCount++;
                    }
                }
            }

            using var wb = new XLWorkbook();
            if (sold.Count > 0 || req.InvoiceType is "ALL" or "SOLD")
            {
                BuildSummarySheet(wb.Worksheets.Add("Tổng quát bán ra"), sold);
                BuildDetailSheet(wb.Worksheets.Add("Chi tiết bán ra"), sold);
            }
            if (purchase.Count > 0 || req.InvoiceType is "ALL" or "PURCHASE")
            {
                BuildSummarySheet(wb.Worksheets.Add("Tổng quát mua vào"), purchase);
                BuildDetailSheet(wb.Worksheets.Add("Chi tiết mua vào"), purchase);
            }

            using var ms = new MemoryStream();
            wb.SaveAs(ms);
            byte[] excelBytes = ms.ToArray();

            string fromTag = req.DateFrom?.ToString("ddMMyyyy") ?? "ALL";
            string toTag = req.DateTo?.ToString("ddMMyyyy") ?? "ALL";
            string excelFileName = $"Tong_Hop_Hoa_Don_{compMst}_{fromTag}_{toTag}.xlsx";
            await File.WriteAllBytesAsync(Path.Combine(targetRoot, excelFileName), excelBytes);

            return (excelBytes, excelFileName, targetRoot, htmlCount, xmlCount, pdfCount);
        }

        private static void BuildSummarySheet(IXLWorksheet ws, List<FdiInvoice> list)
        {
            string[] headers =
            {
                "STT", "Ký hiệu mẫu số", "Ký hiệu hóa đơn", "Số hóa đơn", "Ngày lập",
                "MST người bán", "Tên người bán", "Địa chỉ người bán",
                "MST người mua", "CCCD người mua", "Tên người mua", "Địa chỉ người mua",
                "Tổng tiền chưa thuế", "Tiền thuế GTGT", "Chiết khấu TM", "Tổng tiền phí", "Tổng tiền thanh toán",
                "ĐVT tiền tệ", "Tỷ giá", "Trạng thái HĐ", "Trạng thái NNT", "Không đủ ĐK khấu trừ", "Từ chối kê khai"
            };
            WriteHeaderRow(ws, headers);

            int r = 2;
            int stt = 1;
            foreach (var i in list)
            {
                ws.Cell(r, 1).Value = stt++;
                ws.Cell(r, 2).Value = i.Khmshdon;
                ws.Cell(r, 3).Value = i.Khhdon;
                ws.Cell(r, 4).Value = i.Shdon;
                ws.Cell(r, 5).Value = i.Tdlap.ToString("dd/MM/yyyy");
                ws.Cell(r, 6).Value = i.Nbmst;
                ws.Cell(r, 7).Value = i.Nbten;
                ws.Cell(r, 8).Value = i.Nbdchi ?? "";
                ws.Cell(r, 9).Value = i.Nmmst ?? "";
                ws.Cell(r, 10).Value = i.Nmcmnd ?? "";
                ws.Cell(r, 11).Value = i.Nmten ?? i.Nmtnmua ?? "";
                ws.Cell(r, 12).Value = i.Nmdchi ?? "";
                ws.Cell(r, 13).Value = i.Tgtcthue;
                ws.Cell(r, 14).Value = i.Tgtthue;
                ws.Cell(r, 15).Value = i.Ttcktmai;
                ws.Cell(r, 16).Value = i.Tgtphi;
                ws.Cell(r, 17).Value = i.Tgtttbso;
                ws.Cell(r, 18).Value = i.Dvtte;
                ws.Cell(r, 19).Value = i.Tgia;
                ws.Cell(r, 20).Value = XmlAndRenderService.GetInvoiceStatusText(i.Tthai);
                ws.Cell(r, 21).Value = i.TrangThaiHoatDongNNT ?? "";
                ws.Cell(r, 22).Value = i.IsKhongDuDieuKienKhauTru ? "Có" : "";
                ws.Cell(r, 23).Value = i.IsTuChoiKeKhai ? "Có" : "";
                r++;
            }
            ws.Columns().AdjustToContents();
        }

        private static void BuildDetailSheet(IXLWorksheet ws, List<FdiInvoice> list)
        {
            string[] headers =
            {
                "STT dòng", "Mẫu số", "Ký hiệu HĐ", "Số HĐ", "Ngày lập",
                "MST người bán", "Tên người bán", "MST người mua", "Tên người mua",
                "Tính chất", "Mã hàng", "Tên hàng hóa, dịch vụ", "ĐVT",
                "Số lượng", "Đơn giá", "% CK", "Tiền CK", "Thuế suất", "Thành tiền chưa thuế", "Tiền thuế", "Tổng cộng"
            };
            WriteHeaderRow(ws, headers);

            int r = 2;
            foreach (var inv in list)
            {
                foreach (var l in inv.Lines)
                {
                    ws.Cell(r, 1).Value = l.Stt;
                    ws.Cell(r, 2).Value = inv.Khmshdon;
                    ws.Cell(r, 3).Value = inv.Khhdon;
                    ws.Cell(r, 4).Value = inv.Shdon;
                    ws.Cell(r, 5).Value = inv.Tdlap.ToString("dd/MM/yyyy");
                    ws.Cell(r, 6).Value = inv.Nbmst;
                    ws.Cell(r, 7).Value = inv.Nbten;
                    ws.Cell(r, 8).Value = inv.Nmmst ?? "";
                    ws.Cell(r, 9).Value = inv.Nmten ?? inv.Nmtnmua ?? "";
                    ws.Cell(r, 10).Value = l.Tchat;
                    ws.Cell(r, 11).Value = l.Mhhdvu ?? "";
                    ws.Cell(r, 12).Value = l.Ten;
                    ws.Cell(r, 13).Value = l.Dvtinh ?? "";
                    ws.Cell(r, 14).Value = l.Sluong;
                    ws.Cell(r, 15).Value = l.Dgia;
                    ws.Cell(r, 16).Value = l.Tlckhau;
                    ws.Cell(r, 17).Value = l.Stckhau;
                    ws.Cell(r, 18).Value = l.Ltsuat;
                    ws.Cell(r, 19).Value = l.Thtien;
                    ws.Cell(r, 20).Value = l.Tthue;
                    ws.Cell(r, 21).Value = l.TotalAmount;
                    r++;
                }
            }
            ws.Columns().AdjustToContents();
        }

        public byte[] ExportSuppliersExcel(List<SupplierInfo> suppliers)
        {
            using var wb = new XLWorkbook();
            var ws = wb.Worksheets.Add("Trạng thái nhà cung cấp");
            WriteHeaderRow(ws, new[] { "STT", "MST", "MST mới", "Tên công ty", "Địa chỉ", "Trạng thái", "Số HĐ mua vào", "Tổng giá trị", "Ngày cập nhật" });

            int r = 2;
            int stt = 1;
            foreach (var s in suppliers)
            {
                ws.Cell(r, 1).Value = stt++;
                ws.Cell(r, 2).Value = s.Mst;
                ws.Cell(r, 3).Value = s.NewMst ?? "";
                ws.Cell(r, 4).Value = s.Name ?? "";
                ws.Cell(r, 5).Value = s.Address ?? "";
                ws.Cell(r, 6).Value = s.Status;
                ws.Cell(r, 7).Value = s.InvoiceCount;
                ws.Cell(r, 8).Value = s.TotalAmount;
                ws.Cell(r, 9).Value = s.UpdatedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm");
                r++;
            }
            ws.Columns().AdjustToContents();
            using var ms = new MemoryStream();
            wb.SaveAs(ms);
            return ms.ToArray();
        }

        private static void WriteHeaderRow(IXLWorksheet ws, string[] headers)
        {
            for (int c = 0; c < headers.Length; c++)
            {
                var cell = ws.Cell(1, c + 1);
                cell.Value = headers[c];
                cell.Style.Font.Bold = true;
                cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#1e40af");
                cell.Style.Font.FontColor = XLColor.White;
            }
        }
    }
}
