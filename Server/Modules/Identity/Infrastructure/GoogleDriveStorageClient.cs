using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using AmisAssistant.Server.Modules.Identity.Contracts;
using Microsoft.Extensions.Configuration;

namespace AmisAssistant.Server.Modules.Identity.Infrastructure;

public sealed record ManagedDriveFileMeta(
    string FileId,
    string Name,
    long SizeBytes,
    DateTime? ModifiedTimeUtc,
    IReadOnlyDictionary<string, string> AppProperties);

public sealed record LegacyWorkbookMigrationResult(
    int Moved,
    int TrashedDuplicates,
    int SkippedManual);

public interface IGoogleDriveStorageClient
{
    Task<(string Sold, string Purchase)> EnsureAccountingFoldersAsync(string token, string root, string mst, CancellationToken ct);
    Task<LegacyWorkbookMigrationResult> MigrateLegacyMonthlyWorkbooksAsync(string accessToken, string baseFolderId, IDictionary<int, string>? yearFolderCache = null, CancellationToken ct = default);
    Task<string> EnsureBankStatementsBaseFolderAsync(string accessToken, string rootFolderId, string mst, CancellationToken ct = default);
    Task<string> EnsureStepBaseFolderAsync(string accessToken, string rootFolderId, string mst, int stepIndex, CancellationToken ct = default);
    Task<string?> GetFileNameAsync(string accessToken, string fileOrFolderId, CancellationToken ct = default);
    Task NormalizeVaultRootAsync(string token, ActiveVaultRefreshTarget target, CancellationToken ct);
    Task RenameFolderAsync(string accessToken, string folderId, string newName, CancellationToken ct = default);
    Task<string> EnsureChildFolderAsync(string accessToken, string parentFolderId, string folderName, CancellationToken ct = default);
    Task PutWorkbookAsync(string token, string folder, string key, string name, Stream data, CancellationToken ct);
    Task<ManagedDriveFileMeta?> FindManagedFileAsync(string accessToken, string folderId, string appPropertyKey, string appPropertyValue, CancellationToken ct = default);
    Task<DriveVaultFileDto> UpsertManagedFileAsync(string accessToken, string folderId, string category, string appPropertyKey, string appPropertyValue, string fileName, string contentType, Stream data, IReadOnlyDictionary<string, string>? extraAppProperties = null, CancellationToken ct = default);
    Task<string> RefreshAccessTokenAsync(string refreshToken, CancellationToken ct = default);
    Task<string> EnsureRootFolderAsync(string accessToken, string folderName = "TroLyKeToan_THL", CancellationToken ct = default);
    Task<string> EnsureCategoryFolderAsync(string accessToken, string driveRootFolderId, string taxCode, string category, CancellationToken ct = default);
    Task<DriveVaultFileDto> UploadFileAsync(string accessToken, string folderId, string category, string fileName, string contentType, Stream content, CancellationToken ct = default, string? sha256=null);
    Task<IReadOnlyList<DriveVaultFileDto>> ListFilesAsync(string accessToken, string folderId, string category, CancellationToken ct = default);
    Task<(Stream Content, string FileName, string ContentType)> DownloadFileAsync(string accessToken, string fileId, CancellationToken ct = default);
}

public sealed partial class GoogleDriveStorageClient : IGoogleDriveStorageClient
{
    private readonly IHttpClientFactory _httpFactory;
    private readonly IConfiguration _config;

    public GoogleDriveStorageClient(IHttpClientFactory httpFactory, IConfiguration config)
    {
        _httpFactory = httpFactory;
        _config = config;
    }

    public async Task<string> RefreshAccessTokenAsync(string refreshToken, CancellationToken ct = default)
    {
        var clientId = _config["GoogleOAuth:ClientId"];
        var clientSecret = _config["GoogleOAuth:ClientSecret"];
        if (string.IsNullOrWhiteSpace(clientId)) clientId=_config["Authentication:Google:ClientId"];
        if (string.IsNullOrWhiteSpace(clientSecret)) clientSecret=_config["Authentication:Google:ClientSecret"];
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
        {
            throw new InvalidOperationException(
                "Chưa cấu hình GoogleOAuth:ClientId và GoogleOAuth:ClientSecret trên máy chủ để làm mới token Drive.");
        }

        var client = _httpFactory.CreateClient();
        using var body = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["client_secret"] = clientSecret,
            ["refresh_token"] = refreshToken,
            ["grant_type"] = "refresh_token"
        });

        using var res = await client.PostAsync("https://oauth2.googleapis.com/token", body, ct);
        var json = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Không làm mới được Google Drive token (HTTP {(int)res.StatusCode}): {json}");
        }

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("access_token", out var tokenEl))
        {
            var token = tokenEl.GetString();
            if (!string.IsNullOrWhiteSpace(token)) return token;
        }

        throw new InvalidOperationException("Google OAuth không trả về access_token hợp lệ.");
    }

    public async Task<string> EnsureRootFolderAsync(
        string accessToken,
        string folderName = "TroLyKeToan_THL",
        CancellationToken ct = default)
    {
        return await FindOrCreateFolderAsync(accessToken, "root", folderName, ct);
    }

    public async Task<string> EnsureCategoryFolderAsync(
        string accessToken,
        string driveRootFolderId,
        string taxCode,
        string category,
        CancellationToken ct = default)
    {
        var companyFolderId = await FindOrCreateFolderAsync(accessToken, driveRootFolderId, taxCode, ct);
        var normalizedCat = DriveVaultCategories.Normalize(category);
        return await FindOrCreateFolderAsync(accessToken, companyFolderId, normalizedCat, ct);
    }

    public async Task<DriveVaultFileDto> UploadFileAsync(
        string accessToken,
        string folderId,
        string category,
        string fileName,
        string contentType,
        Stream content,
        CancellationToken ct = default,string? sha256=null)
    {
        var client = _httpFactory.CreateClient();
        if(sha256!=null)
        {
            if(!System.Text.RegularExpressions.Regex.IsMatch(sha256,"^[A-F0-9]{64}$"))throw new ArgumentException("Invalid checksum");
            // Recover the prior upload if Google committed it before the HTTP reply was lost.
            var query=Uri.EscapeDataString($"'{folderId}' in parents and trashed=false and appProperties has {{ key='thlSha256' and value='{sha256}' }}");
            using var lookup=new HttpRequestMessage(HttpMethod.Get,$"https://www.googleapis.com/drive/v3/files?q={query}&fields=files(id,name,mimeType,size,modifiedTime,sha256Checksum)");
            lookup.Headers.Authorization=new AuthenticationHeaderValue("Bearer",accessToken);
            using var found=await client.SendAsync(lookup,ct);
            found.EnsureSuccessStatusCode();
            using var result=JsonDocument.Parse(await found.Content.ReadAsStringAsync(ct));
            foreach(var item in result.RootElement.GetProperty("files").EnumerateArray())
                if(item.TryGetProperty("sha256Checksum",out var checksum) && string.Equals(checksum.GetString(),sha256,StringComparison.OrdinalIgnoreCase))
                    return ParseFileDto(item,category);
        }
        var boundary = $"thl_drive_{Guid.NewGuid():N}";
        var metadataJson = JsonSerializer.Serialize(new
        {
            name = fileName,
            appProperties = sha256==null ? null : new { thlSha256=sha256 },
            parents = new[] { folderId }
        });

        using var multipart = new MultipartContent("related", boundary);
        multipart.Add(new StringContent(metadataJson, Encoding.UTF8, "application/json"));

        var fileContent = new StreamContent(content);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue(
            string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType);
        multipart.Add(fileContent);

        using var req = new HttpRequestMessage(
            HttpMethod.Post,
            "https://www.googleapis.com/upload/drive/v3/files?uploadType=multipart&fields=id,name,mimeType,size,modifiedTime,webViewLink");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        req.Content = multipart;

        using var res = await client.SendAsync(req, ct);
        var json = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Tải tệp lên Google Drive thất bại (HTTP {(int)res.StatusCode}): {json}");
        }

        using var doc = JsonDocument.Parse(json);
        return ParseFileDto(doc.RootElement, category);
    }

    public async Task<IReadOnlyList<DriveVaultFileDto>> ListFilesAsync(
        string accessToken,
        string folderId,
        string category,
        CancellationToken ct = default)
    {
        var client = _httpFactory.CreateClient();
        var query = Uri.EscapeDataString($"'{folderId}' in parents and trashed = false and mimeType != 'application/vnd.google-apps.folder'");
        var url = $"https://www.googleapis.com/drive/v3/files?q={query}&orderBy=modifiedTime desc&pageSize=100&fields=files(id,name,mimeType,size,modifiedTime,webViewLink)";

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        using var res = await client.SendAsync(req, ct);
        var json = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Không đọc được danh sách tệp trên Google Drive (HTTP {(int)res.StatusCode}): {json}");
        }

        using var doc = JsonDocument.Parse(json);
        var list = new List<DriveVaultFileDto>();
        if (doc.RootElement.TryGetProperty("files", out var filesEl) && filesEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in filesEl.EnumerateArray())
            {
                list.Add(ParseFileDto(item, category));
            }
        }
        return list;
    }

    public async Task<(Stream Content, string FileName, string ContentType)> DownloadFileAsync(
        string accessToken,
        string fileId,
        CancellationToken ct = default)
    {
        var client = _httpFactory.CreateClient();

        using var metaReq = new HttpRequestMessage(
            HttpMethod.Get,
            $"https://www.googleapis.com/drive/v3/files/{Uri.EscapeDataString(fileId)}?fields=id,name,mimeType");
        metaReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var metaRes = await client.SendAsync(metaReq, ct);
        var metaJson = await metaRes.Content.ReadAsStringAsync(ct);
        if (!metaRes.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Không tìm thấy tệp trên Google Drive (HTTP {(int)metaRes.StatusCode}): {metaJson}");
        }

        using var metaDoc = JsonDocument.Parse(metaJson);
        var fileName = metaDoc.RootElement.TryGetProperty("name", out var n) ? n.GetString() ?? fileId : fileId;
        var mimeType = metaDoc.RootElement.TryGetProperty("mimeType", out var m) ? m.GetString() ?? "application/octet-stream" : "application/octet-stream";

        using var dlReq = new HttpRequestMessage(
            HttpMethod.Get,
            $"https://www.googleapis.com/drive/v3/files/{Uri.EscapeDataString(fileId)}?alt=media");
        dlReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        var dlRes = await client.SendAsync(dlReq, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!dlRes.IsSuccessStatusCode)
        {
            var err = await dlRes.Content.ReadAsStringAsync(ct);
            dlRes.Dispose();
            throw new InvalidOperationException($"Không tải được tệp từ Google Drive (HTTP {(int)dlRes.StatusCode}): {err}");
        }

        var ms = new MemoryStream();
        using (dlRes)
        {
            await dlRes.Content.CopyToAsync(ms, ct);
        }
        ms.Position = 0;
        return (ms, fileName, mimeType);
    }

    private async Task<string> FindOrCreateFolderAsync(
        string accessToken,
        string parentId,
        string folderName,
        CancellationToken ct)
    {
        var client = _httpFactory.CreateClient();
        var escapedName = folderName.Replace("'", "\\'");
        var q = Uri.EscapeDataString($"name = '{escapedName}' and '{parentId}' in parents and mimeType = 'application/vnd.google-apps.folder' and trashed = false");
        using var findReq = new HttpRequestMessage(
            HttpMethod.Get,
            $"https://www.googleapis.com/drive/v3/files?q={q}&pageSize=1&fields=files(id,name)");
        findReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        using var findRes = await client.SendAsync(findReq, ct);
        var findJson = await findRes.Content.ReadAsStringAsync(ct);
        if (!findRes.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Không kiểm tra được thư mục Google Drive (HTTP {(int)findRes.StatusCode}): {findJson}");
        }

        using (var findDoc = JsonDocument.Parse(findJson))
        {
            if (findDoc.RootElement.TryGetProperty("files", out var files) &&
                files.ValueKind == JsonValueKind.Array &&
                files.GetArrayLength() > 0)
            {
                var existingId = files[0].GetProperty("id").GetString();
                if (!string.IsNullOrWhiteSpace(existingId)) return existingId;
            }
        }

        var createBody = JsonSerializer.Serialize(new
        {
            name = folderName,
            mimeType = "application/vnd.google-apps.folder",
            parents = new[] { parentId }
        });
        using var createReq = new HttpRequestMessage(HttpMethod.Post, "https://www.googleapis.com/drive/v3/files?fields=id");
        createReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        createReq.Content = new StringContent(createBody, Encoding.UTF8, "application/json");

        using var createRes = await client.SendAsync(createReq, ct);
        var createJson = await createRes.Content.ReadAsStringAsync(ct);
        if (!createRes.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Không tạo được thư mục '{folderName}' trên Google Drive (HTTP {(int)createRes.StatusCode}): {createJson}");
        }

        using var createDoc = JsonDocument.Parse(createJson);
        return createDoc.RootElement.GetProperty("id").GetString()
               ?? throw new InvalidOperationException("Google Drive không trả về mã thư mục mới.");
    }

    private static DriveVaultFileDto ParseFileDto(JsonElement el, string category)
    {
        var id = el.TryGetProperty("id", out var i) ? i.GetString() ?? "" : "";
        var name = el.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
        var mime = el.TryGetProperty("mimeType", out var m) ? m.GetString() ?? "application/octet-stream" : "application/octet-stream";
        long size = el.TryGetProperty("size", out var s) && long.TryParse(s.GetString(), out var sv) ? sv : 0;
        DateTime? modified = el.TryGetProperty("modifiedTime", out var mt) && DateTime.TryParse(mt.GetString(), out var dt)
            ? dt.ToUniversalTime()
            : null;
        var link = el.TryGetProperty("webViewLink", out var w) ? w.GetString() : null;

        return new DriveVaultFileDto(id, name, mime, size, DriveVaultCategories.Normalize(category), modified, link);
    }
}
