using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AmisAssistant.Server.Modules.FdiEInvoice.Contracts;

namespace AmisAssistant.Server.Modules.Identity.Infrastructure;

/// <summary>Module có dữ liệu cần nằm trong gói đồng bộ Drive. Mọi lần ghi gói đều hỏi lại các module này.</summary>
public interface IDriveSnapshotStreams
{
    Task<IReadOnlyDictionary<string, JsonObject>> BuildAsync(string taxCode, CancellationToken ct);
}

public static class SnapshotStream
{
    private static readonly JsonSerializerOptions Camel = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static JsonObject Replace<T>(IReadOnlyList<T> rows, string? revision = null)
    {
        var node = JsonSerializer.SerializeToNode(rows, Camel)!;
        return new JsonObject
        {
            ["revision"] = revision ?? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(node.ToJsonString())).AsSpan(0, 10)).ToLowerInvariant(),
            ["operation"] = ETaxSyncOperations.ReplaceStream,
            ["rows"] = node
        };
    }
}

/// <summary>Một file đã lưu trên Drive, đủ để tìm bản cùng nội dung và nối với hồ sơ đã duyệt.</summary>
public sealed record StoredFileRef(Guid Id, string FileName, string DriveFileId, string Sha256, DateTime UploadedAtUtc);
