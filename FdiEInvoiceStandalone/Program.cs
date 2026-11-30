using System.Diagnostics;
using System.IO.Compression;
using FdiEInvoiceStandalone.Models;
using FdiEInvoiceStandalone.Services;
using Microsoft.AspNetCore.Http.Features;

var builder = WebApplication.CreateBuilder(args);
const int Port = 5150;
builder.WebHost.UseUrls($"http://0.0.0.0:{Port}");

builder.Services.Configure<FormOptions>(o =>
{
    o.MultipartBodyLengthLimit = 200_000_000;
});

builder.Services.AddHttpClient();
builder.Services.AddSingleton<LocalStoreService>();
builder.Services.AddSingleton<XmlAndRenderService>();
builder.Services.AddSingleton<GdtPortalService>();
builder.Services.AddSingleton<SupplierCheckService>();
builder.Services.AddSingleton<ExcelExportService>();
builder.Services.AddSingleton<AmisSqlSyncService>();

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/", async context =>
{
    var indexPath = Path.Combine(app.Environment.WebRootPath ?? Path.Combine(AppContext.BaseDirectory, "wwwroot"), "index.html");
    if (!File.Exists(indexPath))
        indexPath = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "index.html");
    context.Response.ContentType = "text/html; charset=utf-8";
    await context.Response.SendFileAsync(indexPath);
});

// ======================== COMPANIES ========================
app.MapGet("/api/companies", async (LocalStoreService store) =>
{
    var list = await store.GetCompaniesAsync();
    return Results.Json(new { success = true, data = list });
});

app.MapPost("/api/companies", async (LocalStoreService store, CompanyAccount req) =>
{
    if (string.IsNullOrWhiteSpace(req.TaxCode))
        return Results.BadRequest(new { success = false, message = "Thiếu MST công ty." });
    var saved = await store.UpsertCompanyAsync(req);
    saved.GdtPassword = null;
    return Results.Json(new { success = true, data = saved, message = "Đã lưu thông tin công ty." });
});

app.MapDelete("/api/companies/{taxCode}", async (LocalStoreService store, string taxCode) =>
{
    bool ok = await store.DeleteCompanyAsync(taxCode);
    return Results.Json(new { success = ok });
});

// ======================== INVOICES QUERY ========================
app.MapPost("/api/invoices/query", async (LocalStoreService store, InvoiceFilterQuery q) =>
{
    if (string.IsNullOrWhiteSpace(q.CompanyTaxCode))
        return Results.BadRequest(new { success = false, message = "Thiếu MST công ty." });
    var list = await store.QueryInvoicesAsync(q);
    return Results.Json(new { success = true, data = list });
});

app.MapGet("/api/invoices/{id}", async (LocalStoreService store, string id) =>
{
    var inv = await store.GetInvoiceByIdAsync(id);
    return inv == null
        ? Results.NotFound(new { success = false, message = "Không tìm thấy hóa đơn." })
        : Results.Json(new { success = true, data = inv });
});

app.MapGet("/api/invoices/{id}/html", async (LocalStoreService store, XmlAndRenderService render, string id) =>
{
    var inv = await store.GetInvoiceByIdAsync(id);
    if (inv == null) return Results.NotFound("Không tìm thấy hóa đơn.");
    return Results.Content(render.RenderInvoiceHtml(inv), "text/html; charset=utf-8");
});

app.MapGet("/api/invoices/{id}/xml", async (LocalStoreService store, string id) =>
{
    var inv = await store.GetInvoiceByIdAsync(id);
    if (inv == null || string.IsNullOrWhiteSpace(inv.XmlFilePath) || !File.Exists(inv.XmlFilePath))
        return Results.NotFound("Hóa đơn chưa có file XML gốc (hãy bật tải XML khi đồng bộ hoặc import file XML).");
    var bytes = await File.ReadAllBytesAsync(inv.XmlFilePath);
    return Results.File(bytes, "application/xml", $"{inv.Khmshdon}_{inv.Khhdon}_{inv.Shdon}.xml");
});

app.MapPut("/api/invoices/{id}/flags", async (LocalStoreService store, string id, UpdateFlagsPayload payload) =>
{
    bool ok = await store.UpdateInvoiceFlagsAsync(id, payload);
    return Results.Json(new { success = ok });
});

app.MapDelete("/api/invoices/{id}", async (LocalStoreService store, string id) =>
{
    bool ok = await store.DeleteInvoiceAsync(id);
    return Results.Json(new { success = ok });
});

app.MapPost("/api/invoices/bulk-download", async (LocalStoreService store, XmlAndRenderService render, ExportPackagePayload req) =>
{
    var list = await store.QueryInvoicesAsync(new InvoiceFilterQuery
    {
        CompanyTaxCode = req.CompanyTaxCode,
        InvoiceType = req.InvoiceType == "ALL" ? "SOLD" : req.InvoiceType,
        DateFrom = req.DateFrom,
        DateTo = req.DateTo
    });

    if (req.InvoiceType == "ALL")
    {
        var pur = await store.QueryInvoicesAsync(new InvoiceFilterQuery
        {
            CompanyTaxCode = req.CompanyTaxCode,
            InvoiceType = "PURCHASE",
            DateFrom = req.DateFrom,
            DateTo = req.DateTo
        });
        list.AddRange(pur);
    }

    if (list.Count == 0)
        return Results.BadRequest(new { success = false, message = "Không có hóa đơn nào để tải." });

    using var ms = new MemoryStream();
    using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
    {
        foreach (var inv in list)
        {
            string prefix = $"{inv.InvoiceType.ToLowerInvariant()}/{inv.Khmshdon}_{inv.Khhdon}_{inv.Shdon}";
            if (!string.IsNullOrWhiteSpace(inv.XmlFilePath) && File.Exists(inv.XmlFilePath))
            {
                var entry = zip.CreateEntry($"{prefix}.xml");
                using var es = entry.Open();
                var xmlBytes = await File.ReadAllBytesAsync(inv.XmlFilePath);
                await es.WriteAsync(xmlBytes);
            }

            var htmlEntry = zip.CreateEntry($"{prefix}.html");
            using (var hs = htmlEntry.Open())
            {
                var htmlBytes = System.Text.Encoding.UTF8.GetBytes(render.RenderInvoiceHtml(inv));
                await hs.WriteAsync(htmlBytes);
            }
        }
    }

    return Results.File(ms.ToArray(), "application/zip", $"Hoa_Don_Goc_{req.CompanyTaxCode}.zip");
});

// ======================== IMPORT XML / ZIP ========================
app.MapPost("/api/invoices/import-xml", async (HttpRequest request, LocalStoreService store, XmlAndRenderService xmlSvc) =>
{
    var form = await request.ReadFormAsync();
    string taxCode = form["companyTaxCode"].ToString();
    string forcedType = form["forcedType"].ToString();
    if (string.IsNullOrWhiteSpace(taxCode))
        return Results.BadRequest(new { success = false, message = "Thiếu MST công ty." });

    if (form.Files.Count == 0)
        return Results.BadRequest(new { success = false, message = "Vui lòng chọn ít nhất 1 tệp .xml hoặc .zip." });

    string storageDir = store.GetCompanyStorageDir(taxCode);
    var parsed = new List<FdiInvoice>();
    var errors = new List<string>();

    foreach (var file in form.Files)
    {
        try
        {
            using var s = file.OpenReadStream();
            var items = xmlSvc.ParseFromStream(s, file.FileName, taxCode, storageDir, string.IsNullOrWhiteSpace(forcedType) ? null : forcedType);
            if (items.Count == 0) errors.Add($"{file.FileName}: Không có thẻ HĐ NĐ123 hợp lệ.");
            else parsed.AddRange(items);
        }
        catch (Exception ex)
        {
            errors.Add($"{file.FileName}: {ex.Message}");
        }
    }

    var (inserted, updated) = await store.UpsertInvoicesAsync(taxCode, parsed);
    await store.AddSyncHistoryAsync(new SyncHistoryRecord
    {
        CompanyTaxCode = taxCode,
        SourceType = "XML_IMPORT",
        DocumentType = string.IsNullOrWhiteSpace(forcedType) ? "ALL" : forcedType,
        TotalDocument = parsed.Count,
        SyncedDocument = inserted + updated,
        Status = parsed.Count == 0 && errors.Count > 0 ? "ERROR" : "COMPLETED",
        Description = $"Đọc {form.Files.Count} tệp -> {parsed.Count} HĐ (Thêm {inserted}, Cập nhật {updated})"
    });

    return Results.Json(new
    {
        success = parsed.Count > 0 || errors.Count == 0,
        inserted,
        updated,
        total = parsed.Count,
        errors,
        message = $"Đã nhập {parsed.Count} hóa đơn ({inserted} mới, {updated} cập nhật)."
    });
});

// ======================== GDT PORTAL CAPTCHA + SYNC ========================
app.MapGet("/api/gdt/captcha", async (GdtPortalService gdt) =>
{
    var res = await gdt.GetCaptchaAsync();
    return Results.Json(res);
});

app.MapPost("/api/gdt/login", async (GdtPortalService gdt, LocalStoreService store, GdtLoginPayload req) =>
{
    var (ok, token, msg) = await gdt.AuthenticateAsync(req);
    if (ok && !string.IsNullOrWhiteSpace(token) && !string.IsNullOrWhiteSpace(req.CompanyTaxCode))
    {
        await store.SaveCompanyTokenAsync(req.CompanyTaxCode, token);
    }
    return Results.Json(new { success = ok, token, message = msg });
});

app.MapPost("/api/gdt/save-token", async (LocalStoreService store, GdtSyncPayload req) =>
{
    if (string.IsNullOrWhiteSpace(req.CompanyTaxCode) || string.IsNullOrWhiteSpace(req.Token))
        return Results.BadRequest(new { success = false, message = "Thiếu MST hoặc Token." });

    string clean = req.Token.Trim();
    if (clean.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        clean = clean[7..].Trim();

    await store.SaveCompanyTokenAsync(req.CompanyTaxCode, clean);
    return Results.Json(new { success = true, token = clean, message = "Đã lưu Token phiên cổng TCT." });
});

app.MapPost("/api/gdt/sync", async (GdtPortalService gdt, LocalStoreService store, GdtSyncPayload req) =>
{
    if (string.IsNullOrWhiteSpace(req.CompanyTaxCode) || string.IsNullOrWhiteSpace(req.Token))
        return Results.BadRequest(new { success = false, message = "Thiếu MST công ty hoặc JWT Token cổng TCT." });

    string cleanToken = req.Token.Trim();
    if (cleanToken.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        cleanToken = cleanToken[7..].Trim();

    await store.SaveCompanyTokenAsync(req.CompanyTaxCode, cleanToken);
    string storageDir = store.GetCompanyStorageDir(req.CompanyTaxCode);

    try
    {
        var (invoices, warnings) = await gdt.FetchInvoicesAsync(
            cleanToken,
            req.CompanyTaxCode,
            req.DateFrom,
            req.DateTo,
            req.InvoiceType,
            req.IncludeLineDetails,
            req.DownloadXml,
            storageDir);

        var (inserted, updated) = await store.UpsertInvoicesAsync(req.CompanyTaxCode, invoices);

        await store.AddSyncHistoryAsync(new SyncHistoryRecord
        {
            CompanyTaxCode = req.CompanyTaxCode,
            SourceType = "HDDT",
            DocumentType = req.InvoiceType,
            DateFrom = req.DateFrom,
            DateTo = req.DateTo,
            TotalDocument = invoices.Count,
            SyncedDocument = inserted + updated,
            Status = "COMPLETED",
            Description = $"Đồng bộ Cổng TCT thành công {invoices.Count} HĐ ({inserted} mới, {updated} cập nhật)."
        });

        return Results.Json(new
        {
            success = true,
            total = invoices.Count,
            inserted,
            updated,
            warnings,
            message = $"Đồng bộ thành công {invoices.Count} hóa đơn ({inserted} mới, {updated} cập nhật)."
        });
    }
    catch (Exception ex)
    {
        await store.AddSyncHistoryAsync(new SyncHistoryRecord
        {
            CompanyTaxCode = req.CompanyTaxCode,
            SourceType = "HDDT",
            DocumentType = req.InvoiceType,
            DateFrom = req.DateFrom,
            DateTo = req.DateTo,
            Status = "ERROR",
            Description = ex.Message
        });

        return Results.Json(new { success = false, message = ex.Message });
    }
});

// ======================== SUPPLIERS (KIỂM TRA NHÀ CUNG CẤP) ========================
app.MapGet("/api/suppliers", async (LocalStoreService store, string companyTaxCode, string? search) =>
{
    var list = await store.GetSuppliersAsync(companyTaxCode, search);
    return Results.Json(new { success = true, data = list });
});

app.MapPost("/api/suppliers/sync-from-invoices", async (LocalStoreService store, GdtSyncPayload req) =>
{
    int count = await store.SyncSuppliersFromPurchaseInvoicesAsync(
        req.CompanyTaxCode,
        req.DateFrom == default ? null : req.DateFrom,
        req.DateTo == default ? null : req.DateTo);
    return Results.Json(new { success = true, count, message = $"Đã trích xuất {count} nhà cung cấp từ hóa đơn mua vào." });
});

app.MapPost("/api/suppliers/verify", async (SupplierCheckService checker, GdtSyncPayload req) =>
{
    var (checkedCount, riskyCount) = await checker.BatchVerifySuppliersAsync(req.CompanyTaxCode);
    return Results.Json(new
    {
        success = true,
        checkedCount,
        riskyCount,
        message = $"Đã kiểm tra {checkedCount} MST nhà cung cấp (phát hiện {riskyCount} rủi ro)."
    });
});

app.MapGet("/api/suppliers/export", async (LocalStoreService store, ExcelExportService excel, string companyTaxCode) =>
{
    var list = await store.GetSuppliersAsync(companyTaxCode);
    var bytes = excel.ExportSuppliersExcel(list);
    return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"Trang_Thai_Nha_Cung_Cap_{companyTaxCode}.xlsx");
});

// ======================== EXCEL & HTML/XML/PDF EXPORT PACKAGE ========================
app.MapPost("/api/export/package", async (ExcelExportService excel, ExportPackagePayload req) =>
{
    var (bytes, fileName, folder, htmlCount, xmlCount, pdfCount) = await excel.ExportFdiPackageAsync(req);
    return Results.Json(new
    {
        success = true,
        fileName,
        folder,
        htmlCount,
        xmlCount,
        pdfCount,
        message = $"Đã xuất file Excel '{fileName}' tại '{folder}' (kèm {htmlCount} HTML, {xmlCount} XML, {pdfCount} PDF)."
    });
});

app.MapGet("/api/export/excel-download", async (ExcelExportService excel, string companyTaxCode, string invoiceType = "ALL", DateTime? dateFrom = null, DateTime? dateTo = null) =>
{
    var (bytes, fileName, _, _, _, _) = await excel.ExportFdiPackageAsync(new ExportPackagePayload
    {
        CompanyTaxCode = companyTaxCode,
        InvoiceType = invoiceType,
        DateFrom = dateFrom,
        DateTo = dateTo,
        IncludeHtml = false,
        IncludeXml = false,
        IncludePdf = false
    });
    return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
});

// ======================== SYNC HISTORY & AMIS BRIDGE ========================
app.MapGet("/api/sync-history", async (LocalStoreService store, string companyTaxCode) =>
{
    var list = await store.GetSyncHistoriesAsync(companyTaxCode);
    return Results.Json(new { success = true, data = list });
});

app.MapPost("/api/bridge/push-to-amis", async (AmisSqlSyncService bridge, GdtSyncPayload req) =>
{
    var (ok, count, msg) = await bridge.PushToAmisAsync(req.CompanyTaxCode);
    return Results.Json(new { success = ok, count, message = msg });
});

Console.WriteLine("=================================================================");
Console.WriteLine("  FDI E-INVOICE STANDALONE (C# .NET 10) - TRA CỨU HÓA ĐƠN ĐIỆN TỬ");
Console.WriteLine($"  Giao diện Web: http://localhost:{Port}");
Console.WriteLine("=================================================================");

_ = Task.Run(async () =>
{
    await Task.Delay(1000);
    try { Process.Start(new ProcessStartInfo($"http://localhost:{Port}") { UseShellExecute = true }); }
    catch { }
});

app.Run();
