using AmisAssistant.Server.BuildingBlocks.Excel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using AmisAssistant.Server.Models;
using AmisAssistant.Server.Repositories.Invoicing;
using AmisAssistant.Server.Repositories.MasterData;
using ClosedXML.Excel;

namespace AmisAssistant.Server.Services.Invoicing;

public sealed class FdiInvoiceDocumentService
{
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");
    private readonly IEInvoiceRepository _invoices;
    private readonly ICompanyRepository _companies;

    public FdiInvoiceDocumentService(IEInvoiceRepository invoices, ICompanyRepository companies)
    {
        _invoices = invoices;
        _companies = companies;
    }

    public async Task<(EInvoiceRecordDto Invoice, string Html)?> RenderAsync(int invoiceId, bool standard)
    {
        var invoice = await _invoices.GetInvoiceWithItemsAsync(invoiceId);
        if (invoice == null) return null;
        var company = await _companies.GetByIdAsync(invoice.CompanyId);
        var sellerName = invoice.SellerName ?? (invoice.InvoiceType == "IN" ? invoice.PartnerName : company?.CompanyName ?? "");
        var sellerTax = invoice.SellerTaxCode ?? (invoice.InvoiceType == "IN" ? invoice.TaxCode : company?.TaxCode ?? "");
        var symbol = invoice.InvoiceSymbol.StartsWith(invoice.TemplateCode, StringComparison.Ordinal)
            ? invoice.InvoiceSymbol[invoice.TemplateCode.Length..] : invoice.InvoiceSymbol;
        var buyerName = invoice.BuyerName ?? (invoice.InvoiceType == "OUT" ? invoice.PartnerName : company?.CompanyName ?? "");
        var buyerTax = invoice.BuyerTaxCode ?? (invoice.InvoiceType == "OUT" ? invoice.TaxCode : company?.TaxCode ?? "");
        var templateName = standard ? "FdiStandardInvoiceTemplate.html" : "WebGdtInvoiceTemplate.html";
        var templatePath = Path.Combine(AppContext.BaseDirectory, "Templates", templateName);
        var html = await System.IO.File.ReadAllTextAsync(templatePath);
        var items = new StringBuilder();
        foreach (var item in invoice.Items.OrderBy(x => x.LineNo))
        {
            var cells = standard
                ? new[] { item.LineNo.ToString(), item.ItemName, item.Unit, Money(item.Quantity), Money(item.UnitPrice), Money(item.PreTaxAmount) }
                : new[] { item.LineNo.ToString(), item.LineNature.ToString(), "", item.ItemName, item.Unit, Money(item.Quantity), Money(item.UnitPrice), Money(item.DiscountAmount), item.TaxRateLabel, Money(item.PreTaxAmount) };
            items.Append("<tr>");
            foreach (var cell in cells) items.Append("<td>").Append(E(cell)).Append("</td>");
            items.Append("</tr>");
        }
        if (invoice.Items.Count == 0) items.Append($"<tr><td colspan=\"{(standard ? 6 : 10)}\">Không có dòng hàng hóa</td></tr>");

        var values = new Dictionary<string, string>
        {
            ["TITLE"] = "HÓA ĐƠN GIÁ TRỊ GIA TĂNG", ["TITLE_EN"] = "VALUE ADDED TAX INVOICE",
            ["DAY"] = invoice.InvoiceDate.Day.ToString("00"), ["MONTH"] = invoice.InvoiceDate.Month.ToString("00"), ["YEAR"] = invoice.InvoiceDate.Year.ToString(),
            ["SERI"] = symbol, ["KHMSHDON"] = invoice.TemplateCode, ["KHHDON"] = symbol,
            ["SHDON"] = invoice.InvoiceNo, ["SHDON_PAD"] = invoice.InvoiceNo.PadLeft(7, '0'),
            ["NBTEN"] = sellerName, ["NBMST"] = sellerTax, ["NBDCHI"] = invoice.SellerAddress ?? "",
            ["NBSTKHOAN"] = invoice.SellerBankAccount ?? "", ["NBSDTHOAI"] = "",
            ["NMTEN"] = buyerName, ["NMTNMUA"] = buyerName, ["NMMST"] = buyerTax,
            ["NMDCHI"] = invoice.BuyerAddress ?? "", ["NMSTKHOAN"] = invoice.BuyerBankAccount ?? "", ["NMCMND"] = "",
            ["DVTTE"] = invoice.CurrencyCode, ["THTTOAN"] = invoice.PaymentMethod ?? "",
            ["TGTCTHUE"] = Money(invoice.PreTaxAmount), ["TGTTHUE"] = Money(invoice.TaxAmount),
            ["TGTPHI"] = Money(invoice.FeeAmount), ["TTCKTMAI"] = Money(invoice.DiscountAmount),
            ["TGTTTBSO"] = Money(invoice.TotalAmount), ["TGTTTBCHU"] = invoice.TotalAmountInWords ?? "",
            ["TSUAT_SUMMARY"] = string.Join(", ", invoice.Items.Select(x => x.TaxRateLabel).Distinct()),
            ["SIGN_BY"] = sellerName, ["SIGN_DATE"] = (invoice.SignedDate ?? invoice.InvoiceDate).ToString("dd/MM/yyyy"),
            ["REPLACE_NOTE"] = invoice.Status, ["QR_SVG"] = "", ["ITEMS_ROWS"] = items.ToString(),
            ["TAX_SUMMARY_ROWS"] = $"<tr><td>{E(string.Join(", ", invoice.Items.Select(x => x.TaxRateLabel).Distinct()))}</td><td>{Money(invoice.PreTaxAmount)}</td><td>{Money(invoice.TaxAmount)}</td></tr>",
            ["MCCQT_BLOCK"] = string.IsNullOrWhiteSpace(invoice.TaxAuthorityCode) ? "" : $"<div>Mã cơ quan thuế: <strong>{E(invoice.TaxAuthorityCode)}</strong></div>"
        };
        foreach (var (key, value) in values)
            html = html.Replace("{{" + key + "}}", key is "ITEMS_ROWS" or "TAX_SUMMARY_ROWS" or "MCCQT_BLOCK" ? value : E(value), StringComparison.Ordinal);
        return (invoice, html);
    }

    public async Task<byte[]?> GeneratePdfAsync(string html, CancellationToken cancellationToken)
    {
        var browser = FindBrowser();
        if (browser == null) return null;
        var tempDir = Path.Combine(Path.GetTempPath(), "amis-fdi-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var htmlPath = Path.Combine(tempDir, "invoice.html");
            var pdfPath = Path.Combine(tempDir, "invoice.pdf");
            await System.IO.File.WriteAllTextAsync(htmlPath, html, Encoding.UTF8, cancellationToken);
            var start = new ProcessStartInfo(browser) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var arg in new[] { "--headless", "--disable-gpu", "--no-pdf-header-footer", "--no-first-run", "--disable-extensions", "--print-to-pdf=" + pdfPath, new Uri(htmlPath).AbsoluteUri }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Không khởi động được trình render PDF.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { if (!process.HasExited) process.Kill(true); throw; }
            if (process.ExitCode != 0 || !System.IO.File.Exists(pdfPath))
                throw new InvalidOperationException("Không tạo được PDF từ hóa đơn.");
            return await System.IO.File.ReadAllBytesAsync(pdfPath, cancellationToken);
        }
        finally { Directory.Delete(tempDir, true); }
    }

    public async Task<byte[]> ExportExcelAsync(int companyId, string type, DateTime? from, DateTime? to, bool details)
    {
        var invoices = await _invoices.QueryInvoicesAsync(companyId, type, from, to);
        using var book = new XLWorkbook();
        var sheet = book.Worksheets.Add(details ? "Chi tiết hàng hóa" : "Tổng hợp hóa đơn");
        string[] headers = details
            ? ["Loại", "Mẫu số", "Ký hiệu", "Số HĐ", "Ngày lập", "MST người bán", "Tên người bán", "MST người mua", "Tên người mua", "STT", "Tên hàng hóa", "ĐVT", "Số lượng", "Đơn giá", "Chưa thuế", "Thuế suất", "Tiền thuế"]
            : ["Loại", "Mẫu số", "Ký hiệu", "Số HĐ", "Ngày lập", "MST người bán", "Tên người bán", "MST người mua", "Tên người mua", "Chưa thuế", "Tiền thuế", "Tổng thanh toán", "Trạng thái", "Không kê khai", "Từ chối kê khai", "Không đủ điều kiện khấu trừ"];
        for (int col = 0; col < headers.Length; col++) sheet.Cell(1, col + 1).Value = headers[col];
        var company = await _companies.GetByIdAsync(companyId);
        int row = 2;
        foreach (var inv in invoices)
        {
            if (details) inv.Items = (await _invoices.GetInvoiceWithItemsAsync(inv.Id))?.Items ?? [];
            var lines = details ? inv.Items.Cast<EInvoiceItemDto?>() : [null];
            foreach (var line in lines)
            {
                var sellerTax = inv.SellerTaxCode ?? (inv.InvoiceType == "IN" ? inv.TaxCode : company?.TaxCode ?? "");
                var sellerName = inv.SellerName ?? (inv.InvoiceType == "IN" ? inv.PartnerName : company?.CompanyName ?? "");
                var buyerTax = inv.BuyerTaxCode ?? (inv.InvoiceType == "OUT" ? inv.TaxCode : company?.TaxCode ?? "");
                var buyerName = inv.BuyerName ?? (inv.InvoiceType == "OUT" ? inv.PartnerName : company?.CompanyName ?? "");
                string[] shared = [inv.InvoiceType, inv.TemplateCode, inv.InvoiceSymbol, inv.InvoiceNo, inv.InvoiceDate.ToString("dd/MM/yyyy"), sellerTax, sellerName, buyerTax, buyerName];
                for (int col = 0; col < shared.Length; col++) sheet.Cell(row, col + 1).Value = shared[col];
                if (details && line != null)
                {
                    sheet.Cell(row, 10).Value = line.LineNo; sheet.Cell(row, 11).Value = line.ItemName; sheet.Cell(row, 12).Value = line.Unit;
                    sheet.Cell(row, 13).Value = line.Quantity; sheet.Cell(row, 14).Value = line.UnitPrice;
                    sheet.Cell(row, 15).Value = line.PreTaxAmount; sheet.Cell(row, 16).Value = line.TaxRateLabel; sheet.Cell(row, 17).Value = line.TaxAmount;
                }
                else if (!details)
                {
                    sheet.Cell(row, 10).Value = inv.PreTaxAmount; sheet.Cell(row, 11).Value = inv.TaxAmount; sheet.Cell(row, 12).Value = inv.TotalAmount;
                    sheet.Cell(row, 13).Value = inv.Status; sheet.Cell(row, 14).Value = inv.IsNotForDeclaration;
                    sheet.Cell(row, 15).Value = inv.IsRejectedForDeclaration; sheet.Cell(row, 16).Value = inv.IsNotDeductible;
                }
                row++;
            }
        }
        var header = sheet.Range(1, 1, 1, headers.Length);
        header.Style.Font.Bold = true; header.Style.Fill.BackgroundColor = XLColor.FromHtml("#0C6573"); header.Style.Font.FontColor = XLColor.White;
        sheet.SheetView.FreezeRows(1);
        ExcelFit.Fit(sheet, 1);
        using var stream = new MemoryStream();
        book.SaveAs(stream);
        return stream.ToArray();
    }

    private static string E(string? value) => WebUtility.HtmlEncode(value ?? "");
    private static string Money(decimal value) => value.ToString("#,##0.##", Vi);
    private static string? FindBrowser()
    {
        var candidates = new[] { Environment.GetEnvironmentVariable("FDI_CHROMIUM_PATH"),
            @"C:\Program Files\Microsoft\Edge\Application\msedge.exe", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files\Google\Chrome\Application\chrome.exe", "/usr/bin/chromium", "/usr/bin/google-chrome" };
        return candidates.FirstOrDefault(path => !string.IsNullOrWhiteSpace(path) && System.IO.File.Exists(path));
    }
}
