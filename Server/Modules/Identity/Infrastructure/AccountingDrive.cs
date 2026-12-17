using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace AmisAssistant.Server.Modules.Identity.Infrastructure;

public sealed partial class GoogleDriveStorageClient
{
    private static readonly string[] Steps =
    [
        "Bước 1 - Tải bảng kê hóa đơn từ Tổng cục Thuế",
        "Bước 2 - Tải sao kê ngân hàng",
        "Bước 3 - Bảng lương, BHXH",
        "Bước 4 - Hồ sơ hợp đồng, nghiệm thu, quyết toán",
        "Bước 5 - Phân loại & hạch toán chứng từ",
        "Bước 6 - File nhập AMIS",
        "Bước 7 - Khóa sổ cuối tháng",
        "Bước 8 - Đối chiếu số liệu",
        "Bước 9 - Báo cáo tháng & bàn giao",
        "Nhóm A - Dữ liệu nền"
    ];

    public async Task<(string Sold, string Purchase)> EnsureAccountingFoldersAsync(
        string token, string root, string mst, CancellationToken ct)
    {
        var company = await FindOrCreateFolderAsync(token, root, mst, ct);
        var invoices = await FindOrCreateFolderAsync(token, company, Steps[0], ct);
        foreach (var step in Steps.Skip(1))
            await FindOrCreateFolderAsync(token, company, step, ct);
        return (await FindOrCreateFolderAsync(token, invoices, "1. Hóa đơn đầu ra", ct),
                await FindOrCreateFolderAsync(token, invoices, "2. Hóa đơn đầu vào", ct));
    }

    // Identify generated reports independently of display names. Never overwrite a manual upload.
    public async Task PutWorkbookAsync(string token, string folder, string key, string name, Stream data, CancellationToken ct)
    {
        const string mime = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
        using var client = _httpFactory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var q = Uri.EscapeDataString($"'{folder}' in parents and trashed=false and appProperties has {{ key='thlMonthly' and value='{key}' }}");
        using var list = await client.GetAsync($"https://www.googleapis.com/drive/v3/files?q={q}&pageSize=2&fields=nextPageToken,files(id)", ct);
        list.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await list.Content.ReadAsStringAsync(ct));
        var files = doc.RootElement.GetProperty("files");
        if (files.GetArrayLength() > 1 || doc.RootElement.TryGetProperty("nextPageToken", out _))
            throw new InvalidOperationException("Trùng mã bảng kê trên Drive.");
        const string url = "https://www.googleapis.com/upload/drive/v3/files";
        using var content = new StreamContent(data);
        content.Headers.ContentType = new MediaTypeHeaderValue(mime);
        if (files.GetArrayLength() == 1)
        {
            var id = files[0].GetProperty("id").GetString();
            using var update = await client.PatchAsync($"{url}/{id}?uploadType=media", content, ct);
            update.EnsureSuccessStatusCode();
            return;
        }
        using var body = new MultipartContent("related");
        var metadata = new { name, parents = new[] { folder }, appProperties = new { thlMonthly = key } };
        body.Add(new StringContent(JsonSerializer.Serialize(metadata), Encoding.UTF8, "application/json"));
        body.Add(content);
        using var create = await client.PostAsync(url + "?uploadType=multipart", body, ct);
        create.EnsureSuccessStatusCode();
    }
}
