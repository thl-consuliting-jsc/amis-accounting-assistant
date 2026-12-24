using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using AmisAssistant.Server.Modules.Identity.Contracts;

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
        var invoicesTask = FindOrCreateFolderAsync(token, company, Steps[0], ct);
        var otherStepTasks = Steps.Skip(1).Select(step => FindOrCreateFolderAsync(token, company, step, ct)).ToArray();
        var invoices = await invoicesTask;
        var soldTask = FindOrCreateFolderAsync(token, invoices, "1. Hóa đơn đầu ra", ct);
        var purchaseTask = FindOrCreateFolderAsync(token, invoices, "2. Hóa đơn đầu vào", ct);
        await Task.WhenAll(otherStepTasks);
        return (await soldTask, await purchaseTask);
    }

    public async Task<string> EnsureBankStatementsBaseFolderAsync(
        string accessToken, string rootFolderId, string mst, CancellationToken ct = default)
    {
        var company = await FindOrCreateFolderAsync(accessToken, rootFolderId, mst, ct);
        return await FindOrCreateFolderAsync(accessToken, company, Steps[1], ct);
    }

    public async Task<string> EnsureStepBaseFolderAsync(
        string accessToken, string rootFolderId, string mst, int stepIndex, CancellationToken ct = default)
    {
        if (stepIndex < 0 || stepIndex >= Steps.Length)
            throw new ArgumentOutOfRangeException(nameof(stepIndex));
        var company = await FindOrCreateFolderAsync(accessToken, rootFolderId, mst, ct);
        return await FindOrCreateFolderAsync(accessToken, company, Steps[stepIndex], ct);
    }

    public async Task<string?> GetFileNameAsync(
        string accessToken, string fileOrFolderId, CancellationToken ct = default)
    {
        using var client = _httpFactory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var res = await client.GetAsync(
            $"https://www.googleapis.com/drive/v3/files/{Uri.EscapeDataString(fileOrFolderId)}?fields=id,name", ct);
        if (!res.IsSuccessStatusCode) return null;
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        return doc.RootElement.TryGetProperty("name", out var n) ? n.GetString() : null;
    }

    public async Task RenameFolderAsync(
        string accessToken, string folderId, string newName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(folderId)) throw new ArgumentException("Thiếu mã thư mục Google Drive.");
        if (string.IsNullOrWhiteSpace(newName)) throw new ArgumentException("Tên thư mục mới không được rỗng.");
        using var client = _httpFactory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        var payload = JsonSerializer.Serialize(new { name = newName.Trim() });
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var res = await client.PatchAsync(
            $"https://www.googleapis.com/drive/v3/files/{Uri.EscapeDataString(folderId)}?fields=id,name",
            content,
            ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
            throw new InvalidOperationException($"Đổi tên thư mục Google Drive thất bại (HTTP {(int)res.StatusCode}): {body}");
    }

    public Task<string> EnsureChildFolderAsync(
        string accessToken, string parentFolderId, string folderName, CancellationToken ct = default) =>
        FindOrCreateFolderAsync(accessToken, parentFolderId, folderName, ct);

    public static bool TryExtractYearFromMonthlyKey(string? key, out int year)
    {
        year = 0;
        if (string.IsNullOrWhiteSpace(key)) return false;
        var parts = key.Split('-');
        return parts.Length >= 2 && parts[1].Length >= 4 &&
               int.TryParse(parts[1][..4], out year) && year is >= 2000 and <= 2100;
    }

    /// <summary>
    /// Tự động gom/chuyển các tệp bảng kê cũ (nhận diện qua appProperties.thlMonthly) đang nằm phẳng trực tiếp
    /// trong thư mục 1. Hóa đơn đầu ra / 2. Hóa đơn đầu vào vào đúng thư mục Năm YYYY tương ứng.
    /// Nếu thư mục Năm YYYY đã có tệp cùng mã thlMonthly thì chuyển bản phẳng trùng vào thùng rác (trashed=true).
    /// Tuyệt đối bỏ qua tệp người dùng tự tải tay (không có appProperties.thlMonthly).
    /// </summary>
    public async Task<LegacyWorkbookMigrationResult> MigrateLegacyMonthlyWorkbooksAsync(
        string accessToken,
        string baseFolderId,
        IDictionary<int, string>? yearFolderCache = null,
        CancellationToken ct = default)
    {
        var cache = yearFolderCache ?? new Dictionary<int, string>();
        int moved = 0, trashedDuplicates = 0, skippedManual = 0;

        using var client = _httpFactory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        var legacyFiles = new List<(string Id, string Name, string? MonthlyKey)>();
        string? pageToken = null;
        var q = Uri.EscapeDataString($"'{baseFolderId}' in parents and trashed=false and mimeType != 'application/vnd.google-apps.folder'");
        do
        {
            var url = $"https://www.googleapis.com/drive/v3/files?q={q}&orderBy=modifiedTime desc&pageSize=100&fields=nextPageToken,files(id,name,appProperties)";
            if (!string.IsNullOrEmpty(pageToken))
                url += $"&pageToken={Uri.EscapeDataString(pageToken)}";

            using var listRes = await client.GetAsync(url, ct);
            listRes.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await listRes.Content.ReadAsStringAsync(ct));
            if (doc.RootElement.TryGetProperty("files", out var filesEl) && filesEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in filesEl.EnumerateArray())
                {
                    var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                    if (string.IsNullOrWhiteSpace(id)) continue;
                    var name = item.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                    string? monthlyKey = null;
                    if (item.TryGetProperty("appProperties", out var apEl) &&
                        apEl.ValueKind == JsonValueKind.Object &&
                        apEl.TryGetProperty("thlMonthly", out var kmEl) &&
                        kmEl.ValueKind == JsonValueKind.String)
                    {
                        monthlyKey = kmEl.GetString();
                    }
                    legacyFiles.Add((id, name, monthlyKey));
                }
            }
            pageToken = doc.RootElement.TryGetProperty("nextPageToken", out var ntEl) ? ntEl.GetString() : null;
        }
        while (!string.IsNullOrWhiteSpace(pageToken));

        if (legacyFiles.Count == 0)
            return new LegacyWorkbookMigrationResult(0, 0, 0);

        var migratedKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in legacyFiles)
        {
            if (string.IsNullOrWhiteSpace(file.MonthlyKey) ||
                !TryExtractYearFromMonthlyKey(file.MonthlyKey, out int year))
            {
                skippedManual++;
                continue;
            }

            if (!cache.TryGetValue(year, out var yearFolderId))
            {
                yearFolderId = await EnsureChildFolderAsync(accessToken, baseFolderId, $"Năm {year}", ct);
                cache[year] = yearFolderId;
            }

            bool alreadyInYearFolder = migratedKeys.Contains(file.MonthlyKey) ||
                await FindManagedFileAsync(accessToken, yearFolderId, "thlMonthly", file.MonthlyKey, ct) != null;

            if (alreadyInYearFolder)
            {
                using var trashBody = new StringContent("{\"trashed\":true}", Encoding.UTF8, "application/json");
                using var trashRes = await client.PatchAsync(
                    $"https://www.googleapis.com/drive/v3/files/{Uri.EscapeDataString(file.Id)}?fields=id,trashed",
                    trashBody,
                    ct);
                trashRes.EnsureSuccessStatusCode();
                trashedDuplicates++;
            }
            else
            {
                var moveUrl = $"https://www.googleapis.com/drive/v3/files/{Uri.EscapeDataString(file.Id)}" +
                    $"?addParents={Uri.EscapeDataString(yearFolderId)}&removeParents={Uri.EscapeDataString(baseFolderId)}&fields=id,parents";
                using var moveBody = new StringContent("{}", Encoding.UTF8, "application/json");
                using var moveRes = await client.PatchAsync(moveUrl, moveBody, ct);
                moveRes.EnsureSuccessStatusCode();
                migratedKeys.Add(file.MonthlyKey);
                moved++;
            }
        }

        return new LegacyWorkbookMigrationResult(moved, trashedDuplicates, skippedManual);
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

    public async Task<ManagedDriveFileMeta?> FindManagedFileAsync(
        string accessToken,
        string folderId,
        string appPropertyKey,
        string appPropertyValue,
        CancellationToken ct = default)
    {
        var escapedKey = appPropertyKey.Replace("'", "\\'");
        var escapedVal = appPropertyValue.Replace("'", "\\'");
        using var client = _httpFactory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        var q = Uri.EscapeDataString(
            $"'{folderId}' in parents and trashed=false and appProperties has {{ key='{escapedKey}' and value='{escapedVal}' }}");
        var url = $"https://www.googleapis.com/drive/v3/files?q={q}&orderBy=modifiedTime desc&pageSize=1&fields=files(id,name,size,modifiedTime,appProperties)";
        using var res = await client.GetAsync(url, ct);
        res.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        var files = doc.RootElement.GetProperty("files");
        if (files.GetArrayLength() == 0) return null;

        var item = files[0];
        var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
        if (string.IsNullOrWhiteSpace(id)) return null;
        var name = item.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
        long size = item.TryGetProperty("size", out var sEl) && long.TryParse(sEl.GetString(), out var sv) ? sv : 0;
        DateTime? mod = item.TryGetProperty("modifiedTime", out var mtEl) && DateTime.TryParse(mtEl.GetString(), out var dt)
            ? dt.ToUniversalTime()
            : null;
        var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (item.TryGetProperty("appProperties", out var apEl) && apEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in apEl.EnumerateObject())
            {
                if (p.Value.ValueKind == JsonValueKind.String)
                    props[p.Name] = p.Value.GetString() ?? "";
            }
        }
        return new ManagedDriveFileMeta(id, name, size, mod, props);
    }

    public async Task<DriveVaultFileDto> UpsertManagedFileAsync(
        string accessToken,
        string folderId,
        string category,
        string appPropertyKey,
        string appPropertyValue,
        string fileName,
        string contentType,
        Stream data,
        IReadOnlyDictionary<string, string>? extraAppProperties = null,
        CancellationToken ct = default)
    {
        var props = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [appPropertyKey] = appPropertyValue
        };
        if (extraAppProperties != null)
        {
            foreach (var kv in extraAppProperties)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null)
                    props[kv.Key] = kv.Value;
            }
        }

        var existing = await FindManagedFileAsync(accessToken, folderId, appPropertyKey, appPropertyValue, ct);
        string mime = string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType;
        using var client = _httpFactory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        const string uploadUrl = "https://www.googleapis.com/upload/drive/v3/files";
        const string fields = "id,name,mimeType,size,modifiedTime,webViewLink";

        if (existing != null)
        {
            using var content = new StreamContent(data);
            content.Headers.ContentType = new MediaTypeHeaderValue(mime);
            using var updateMedia = await client.PatchAsync($"{uploadUrl}/{Uri.EscapeDataString(existing.FileId)}?uploadType=media&fields={fields}", content, ct);
            var updateJson = await updateMedia.Content.ReadAsStringAsync(ct);
            if (!updateMedia.IsSuccessStatusCode)
                throw new InvalidOperationException($"Cập nhật gói dữ liệu trên Google Drive thất bại (HTTP {(int)updateMedia.StatusCode}): {updateJson}");

            var metaPayload = JsonSerializer.Serialize(new { name = fileName, appProperties = props });
            using var metaContent = new StringContent(metaPayload, Encoding.UTF8, "application/json");
            using var updateMeta = await client.PatchAsync($"https://www.googleapis.com/drive/v3/files/{Uri.EscapeDataString(existing.FileId)}?fields={fields}", metaContent, ct);
            var metaJson = await updateMeta.Content.ReadAsStringAsync(ct);
            if (!updateMeta.IsSuccessStatusCode)
                throw new InvalidOperationException($"Cập nhật metadata gói dữ liệu Drive thất bại (HTTP {(int)updateMeta.StatusCode}): {metaJson}");

            using var doc = JsonDocument.Parse(metaJson);
            return ParseFileDto(doc.RootElement, category);
        }

        var boundary = $"thl_managed_{Guid.NewGuid():N}";
        using var multipart = new MultipartContent("related", boundary);
        var createMeta = JsonSerializer.Serialize(new
        {
            name = fileName,
            parents = new[] { folderId },
            appProperties = props
        });
        multipart.Add(new StringContent(createMeta, Encoding.UTF8, "application/json"));
        var streamContent = new StreamContent(data);
        streamContent.Headers.ContentType = new MediaTypeHeaderValue(mime);
        multipart.Add(streamContent);

        using var create = await client.PostAsync($"{uploadUrl}?uploadType=multipart&fields={fields}", multipart, ct);
        var createJson = await create.Content.ReadAsStringAsync(ct);
        if (!create.IsSuccessStatusCode)
            throw new InvalidOperationException($"Tạo gói dữ liệu mới trên Google Drive thất bại (HTTP {(int)create.StatusCode}): {createJson}");

        using var createdDoc = JsonDocument.Parse(createJson);
        return ParseFileDto(createdDoc.RootElement, category);
    }
}
