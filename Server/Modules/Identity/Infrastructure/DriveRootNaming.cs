using System.Net.Http.Headers;
using System.Text.Json;
using AmisAssistant.Server.Modules.Identity.Application;

namespace AmisAssistant.Server.Modules.Identity.Infrastructure;

public sealed partial class GoogleDriveStorageClient
{
    private static readonly SemaphoreSlim[] NameLocks = Enumerable.Range(0, 64)
        .Select(_ => new SemaphoreSlim(1)).ToArray();

    // A name change must never create folders, move data or run the legacy workbook migration.
    public async Task NormalizeVaultRootAsync(string token, ActiveVaultRefreshTarget target, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(target.OrganizationName) || string.IsNullOrWhiteSpace(target.RootFolderId))
            return; // Ambiguous ownership, e.g. the same folder is linked by two different organizations.

        var id = target.RootFolderId;
        var gate = NameLocks[StringComparer.Ordinal.GetHashCode(id) & 63];
        await gate.WaitAsync(ct);
        try
        {
            using var client = _httpFactory.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            const string endpoint = "https://www.googleapis.com/drive/v3/files";
            const string folderType = "application/vnd.google-apps.folder";
            using var meta = await client.GetAsync(
                $"{endpoint}/{Uri.EscapeDataString(id)}?fields=id,name,mimeType,trashed,ownedByMe,parents", ct);
            meta.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await meta.Content.ReadAsStringAsync(ct));
            var root = json.RootElement;
            if (root.GetProperty("id").GetString() != id ||
                root.GetProperty("mimeType").GetString() != folderType ||
                root.GetProperty("trashed").GetBoolean() ||
                !root.TryGetProperty("ownedByMe", out var owned) || !owned.GetBoolean() ||
                !root.TryGetProperty("parents", out var parents) || parents.GetArrayLength() != 1)
                throw new InvalidOperationException("Không xác minh được thư mục gốc hoặc quyền sở hữu.");

            var current = root.GetProperty("name").GetString()!;
            // Keep the company-specific naming convention used by OAuth for a dedicated vault.
            var mst = target.SingleTaxCode;
            var dedicated = !string.IsNullOrWhiteSpace(mst) && !string.IsNullOrWhiteSpace(target.CompanyName) &&
                (current == mst || current.StartsWith(mst + "-", StringComparison.Ordinal));
            var desired = dedicated
                ? GoogleAuthService.BuildDriveRootFolderName(mst, target.CompanyName, target.OrgId)
                : GoogleAuthService.BuildDriveRootFolderName(null, target.OrganizationName, target.OrgId);
            if (current == desired) return;

            var parent = parents[0].GetString()!;
            static string Escape(string value) => value.Replace("\\", "\\\\").Replace("'", "\\'");
            var query = Uri.EscapeDataString($"'{Escape(parent)}' in parents and trashed=false and " +
                $"mimeType='{folderType}' and name='{Escape(desired)}'");
            using var siblings = await client.GetAsync(
                $"{endpoint}?q={query}&fields=nextPageToken,incompleteSearch,files(id)&pageSize=1", ct);
            siblings.EnsureSuccessStatusCode();
            using var listing = JsonDocument.Parse(await siblings.Content.ReadAsStringAsync(ct));
            var search = listing.RootElement;
            if (search.GetProperty("files").GetArrayLength() != 0 || search.TryGetProperty("nextPageToken", out _) ||
                (search.TryGetProperty("incompleteSearch", out var partial) && partial.GetBoolean()))
                throw new InvalidOperationException("Tên thư mục trùng hoặc kết quả tìm kiếm chưa đầy đủ.");
            await RenameFolderAsync(token, id, desired, ct);
        }
        finally { gate.Release(); }
    }
}
