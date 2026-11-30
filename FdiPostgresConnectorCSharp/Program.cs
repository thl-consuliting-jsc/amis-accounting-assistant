using System.Diagnostics;
using System.Text;
using System.Text.Json;
using FdiPostgresConnector.Models;
using FdiPostgresConnector.Services;

var cfg = ConfigStore.Load();
var port = cfg.WebPort > 0 ? cfg.WebPort : 5050;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

builder.Services.AddSingleton<PostgresService>();
builder.Services.AddHttpClient();

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

// Fallback root -> wwwroot/index.html
app.MapGet("/", async context =>
{
    var indexPath = Path.Combine(app.Environment.WebRootPath ?? Path.Combine(AppContext.BaseDirectory, "wwwroot"), "index.html");
    if (!File.Exists(indexPath))
    {
        indexPath = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "index.html");
    }
    context.Response.ContentType = "text/html; charset=utf-8";
    await context.Response.SendFileAsync(indexPath);
});

app.MapGet("/api/config", () => Results.Json(ConfigStore.Load()));

app.MapPost("/api/config", async (HttpRequest req) =>
{
    var incoming = await req.ReadFromJsonAsync<ConnectorConfig>();
    if (incoming == null) return Results.BadRequest(new { success = false, message = "Dữ liệu không hợp lệ." });

    var current = ConfigStore.Load();
    current.Host = incoming.Host;
    current.Port = incoming.Port > 0 ? incoming.Port : 54331;
    current.Database = incoming.Database;
    current.Username = incoming.Username;
    current.Password = incoming.Password;
    current.MachineName = incoming.MachineName;
    current.AmisServerUrl = incoming.AmisServerUrl;
    ConfigStore.Save(current);

    return Results.Json(new { success = true, message = "Đã lưu cấu hình kết nối Máy A!" });
});

app.MapPost("/api/test-connection", async (PostgresService pg) =>
{
    var current = ConfigStore.Load();
    var res = await pg.TestConnectionAsync(current);
    return Results.Json(res);
});

app.MapGet("/api/stats", async (PostgresService pg) =>
{
    var current = ConfigStore.Load();
    var stats = await pg.GetOverviewStatsAsync(current);
    return Results.Json(stats);
});

app.MapGet("/api/invoices", async (
    PostgresService pg,
    string? invoice_type,
    string? tax_code,
    string? date_from,
    string? date_to,
    string? search,
    int limit = 50,
    int offset = 0) =>
{
    var current = ConfigStore.Load();
    var data = await pg.GetInvoicesAsync(current, invoice_type, tax_code, date_from, date_to, search, limit, offset);
    return Results.Json(data);
});

app.MapGet("/api/invoices/{invoiceId}", async (PostgresService pg, string invoiceId) =>
{
    var current = ConfigStore.Load();
    var data = await pg.GetInvoiceDetailAsync(current, invoiceId);
    return Results.Json(data);
});

app.MapGet("/api/export/invoices", async (
    PostgresService pg,
    string? invoice_type,
    string? tax_code,
    string? date_from,
    string? date_to,
    string? search) =>
{
    var current = ConfigStore.Load();
    var data = await pg.GetInvoicesAsync(current, invoice_type, tax_code, date_from, date_to, search, 5000, 0);
    var items = data["items"] as List<Dictionary<string, object?>> ?? new();
    var bytes = ExcelExporter.ExportInvoicesExcel(items, current.MachineName);
    var fileName = $"Danh_Sach_Hoa_Don_{current.MachineName}.xlsx";

    return Results.File(
        bytes,
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        fileName);
});

app.MapGet("/api/tax-filings", async (PostgresService pg, int limit = 50, int offset = 0) =>
{
    var current = ConfigStore.Load();
    var data = await pg.GetTaxFilingsAsync(current, limit, offset);
    return Results.Json(data);
});

app.MapGet("/api/cash-bank", async (PostgresService pg, string tab = "cash", int limit = 50, int offset = 0) =>
{
    var current = ConfigStore.Load();
    var data = await pg.GetCashAndBankAsync(current, tab, limit, offset);
    return Results.Json(data);
});

app.MapGet("/api/master-data", async (PostgresService pg, string tab = "partner", int limit = 50, int offset = 0) =>
{
    var current = ConfigStore.Load();
    var data = await pg.GetMasterDataAsync(current, tab, limit, offset);
    return Results.Json(data);
});

app.MapPost("/api/sync-to-amis", async (PostgresService pg, IHttpClientFactory httpFactory) =>
{
    var current = ConfigStore.Load();
    var serverUrl = (current.AmisServerUrl ?? "http://103.107.183.86:9093").TrimEnd('/');
    var invData = await pg.GetInvoicesAsync(current, null, null, null, null, null, 500, 0);
    var invoices = invData["items"] as List<Dictionary<string, object?>> ?? new();

    if (invoices.Count == 0)
    {
        return Results.Json(new { success = true, message = "Không có hóa đơn mới nào tại Máy A để đồng bộ." });
    }

    var targetApi = $"{serverUrl}/api/accounting/sync/invoices";
    try
    {
        var client = httpFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(15);
        var payload = JsonSerializer.Serialize(new
        {
            source = "FDI_POSTGRES_MAY_A_CSHARP",
            machineName = current.MachineName,
            invoices
        });

        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        var resp = await client.PostAsync(targetApi, content);
        var respBody = await resp.Content.ReadAsStringAsync();

        if (resp.IsSuccessStatusCode)
        {
            return Results.Json(new
            {
                success = true,
                message = $"Đã đồng bộ thành công {invoices.Count} hóa đơn sang VPS AmisAssistant!"
            });
        }

        return Results.Json(new
        {
            success = false,
            message = $"VPS phản hồi HTTP {(int)resp.StatusCode}: {respBody[..Math.Min(200, respBody.Length)]}"
        });
    }
    catch (Exception ex)
    {
        return Results.Json(new
        {
            success = false,
            message = $"Lỗi gửi dữ liệu tới VPS ({targetApi}): {ex.Message}"
        });
    }
});

Console.WriteLine("============================================================");
Console.WriteLine("  FDI POSTGRES CONNECTOR (C# .NET 10) - KẾT NỐI MÁY A");
Console.WriteLine($"  Giao diện Web: http://localhost:{port}");
Console.WriteLine($"  Máy A Target:  {cfg.Host}:{cfg.Port}");
Console.WriteLine("============================================================");

// Tự động mở trình duyệt sau 1.2 giây
_ = Task.Run(async () =>
{
    await Task.Delay(1200);
    try
    {
        Process.Start(new ProcessStartInfo($"http://localhost:{port}") { UseShellExecute = true });
    }
    catch { }
});

app.Run();
