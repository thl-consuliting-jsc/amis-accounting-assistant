using System.IO.Compression;
using Microsoft.Data.SqlClient;

namespace AmisAssistant.Server.Modules.Identity.Infrastructure;

public static class FeedbackPayloadCodec
{
    public const string GzipBase64 = "GZIP_B64";
    public const string RawBase64 = "RAW_B64";

    /// <summary>
    /// Nén GZip (Optimal) rồi mã hóa Base64 nếu nhỏ hơn bản gốc; ngược lại giữ RAW_B64 để không làm phình ảnh đã nén sẵn.
    /// </summary>
    public static (string Encoding, string EncodedData) Encode(byte[] rawBytes)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        {
            gz.Write(rawBytes, 0, rawBytes.Length);
        }
        var compressed = ms.ToArray();
        if (compressed.Length < rawBytes.Length)
            return (GzipBase64, Convert.ToBase64String(compressed));

        return (RawBase64, Convert.ToBase64String(rawBytes));
    }

    public static byte[] Decode(string? encoding, string encodedData)
    {
        var raw = Convert.FromBase64String(encodedData);
        if (!string.Equals(encoding, GzipBase64, StringComparison.OrdinalIgnoreCase))
            return raw;

        using var input = new MemoryStream(raw);
        using var gz = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        gz.CopyTo(output);
        return output.ToArray();
    }
}

public sealed record FeedbackAttachmentDto(
    Guid FileId,
    string FileName,
    string ContentType,
    long SizeBytes,
    string Encoding = FeedbackPayloadCodec.GzipBase64,
    int EncodedChars = 0);

public sealed record EmployeeFeedbackDto(
    Guid FeedbackId,
    Guid OrgId,
    string SenderEmail,
    string? SenderName,
    string? CompanyTaxCode,
    string Category,
    string Message,
    string Status,
    DateTime CreatedAtUtc,
    IReadOnlyList<FeedbackAttachmentDto> Attachments);

public sealed record FeedbackFileRecord(
    Guid FileId,
    Guid OrgId,
    string FileName,
    string ContentType,
    long SizeBytes,
    string? StoredPath,
    string? Encoding,
    string? EncodedData);

public sealed record FeedbackFileInput(
    Guid FileId,
    string FileName,
    string ContentType,
    long SizeBytes,
    string Encoding,
    string EncodedData);

public sealed partial class SqlIdentityRepository
{
    private volatile bool _feedbackSchemaReady;

    private async Task EnsureFeedbackSchemaAsync(SqlConnection conn, CancellationToken ct)
    {
        if (_feedbackSchemaReady) return;
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            IF SCHEMA_ID(N'audit') IS NULL EXEC(N'CREATE SCHEMA audit');
            IF OBJECT_ID(N'audit.EmployeeFeedback', N'U') IS NULL
            BEGIN
                CREATE TABLE audit.EmployeeFeedback (
                    FeedbackId      UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_audit_EmployeeFeedback PRIMARY KEY DEFAULT NEWID(),
                    OrgId           UNIQUEIDENTIFIER NOT NULL,
                    SenderSub       NVARCHAR(128)    NOT NULL,
                    SenderEmail     NVARCHAR(256)    NOT NULL,
                    SenderName      NVARCHAR(256)    NULL,
                    CompanyTaxCode  NVARCHAR(32)     NULL,
                    Category        NVARCHAR(32)     NOT NULL CONSTRAINT DF_audit_EmployeeFeedback_Category DEFAULT (N'SUGGESTION'),
                    Message         NVARCHAR(MAX)    NOT NULL,
                    Status          NVARCHAR(32)     NOT NULL CONSTRAINT DF_audit_EmployeeFeedback_Status DEFAULT (N'NEW'),
                    CreatedAtUtc    DATETIME2(3)     NOT NULL CONSTRAINT DF_audit_EmployeeFeedback_Created DEFAULT SYSUTCDATETIME()
                );
                CREATE INDEX IX_audit_EmployeeFeedback_Org_Created ON audit.EmployeeFeedback(OrgId, CreatedAtUtc DESC);
            END;
            IF OBJECT_ID(N'audit.EmployeeFeedbackFiles', N'U') IS NULL
            BEGIN
                CREATE TABLE audit.EmployeeFeedbackFiles (
                    FileId          UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_audit_EmployeeFeedbackFiles PRIMARY KEY DEFAULT NEWID(),
                    FeedbackId      UNIQUEIDENTIFIER NOT NULL,
                    FileName        NVARCHAR(260)    NOT NULL,
                    ContentType     NVARCHAR(128)    NOT NULL,
                    SizeBytes       BIGINT           NOT NULL,
                    StoredPath      NVARCHAR(512)    NULL,
                    Encoding        NVARCHAR(16)     NULL,
                    EncodedData     NVARCHAR(MAX)    NULL,
                    CONSTRAINT FK_audit_EmployeeFeedbackFiles_Feedback
                        FOREIGN KEY (FeedbackId) REFERENCES audit.EmployeeFeedback(FeedbackId) ON DELETE CASCADE
                );
            END
            ELSE
            BEGIN
                IF COL_LENGTH('audit.EmployeeFeedbackFiles', 'Encoding') IS NULL
                    ALTER TABLE audit.EmployeeFeedbackFiles ADD Encoding NVARCHAR(16) NULL;
                IF COL_LENGTH('audit.EmployeeFeedbackFiles', 'EncodedData') IS NULL
                    ALTER TABLE audit.EmployeeFeedbackFiles ADD EncodedData NVARCHAR(MAX) NULL;
            END;
            """;
        await cmd.ExecuteNonQueryAsync(ct);
        _feedbackSchemaReady = true;
    }

    public async Task<bool> IsSuperAdminAsync(Guid orgId, string googleSub, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(googleSub)) return false;
        await using var conn = await OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT TOP 1 1
            FROM core.OrganizationMembers
            WHERE OrgId = @orgId AND GoogleSub = @sub AND Status = 'ACTIVE' AND IsSuperAdmin = 1;
            """;
        cmd.Parameters.AddWithValue("@orgId", orgId);
        cmd.Parameters.AddWithValue("@sub", googleSub);
        return await cmd.ExecuteScalarAsync(ct) != null;
    }

    public async Task<Guid> CreateFeedbackAsync(
        Guid orgId,
        string senderSub,
        string senderEmail,
        string? senderName,
        string? taxCode,
        string category,
        string message,
        IReadOnlyList<FeedbackFileInput> files,
        CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await EnsureFeedbackSchemaAsync(conn, ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var feedbackId = Guid.NewGuid();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO audit.EmployeeFeedback(FeedbackId, OrgId, SenderSub, SenderEmail, SenderName, CompanyTaxCode, Category, Message, Status)
                VALUES(@id, @orgId, @sub, @email, @name, @mst, @cat, @msg, N'NEW');
                """;
            cmd.Parameters.AddWithValue("@id", feedbackId);
            cmd.Parameters.AddWithValue("@orgId", orgId);
            cmd.Parameters.AddWithValue("@sub", senderSub);
            cmd.Parameters.AddWithValue("@email", senderEmail);
            cmd.Parameters.AddWithValue("@name", (object?)senderName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@mst", string.IsNullOrWhiteSpace(taxCode) ? DBNull.Value : taxCode.Trim());
            cmd.Parameters.AddWithValue("@cat", category);
            cmd.Parameters.AddWithValue("@msg", message);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        foreach (var f in files)
        {
            await using var fCmd = conn.CreateCommand();
            fCmd.Transaction = tx;
            fCmd.CommandText = """
                INSERT INTO audit.EmployeeFeedbackFiles(FileId, FeedbackId, FileName, ContentType, SizeBytes, StoredPath, Encoding, EncodedData)
                VALUES(@fileId, @feedbackId, @name, @contentType, @size, N'', @encoding, @encodedData);
                """;
            fCmd.Parameters.AddWithValue("@fileId", f.FileId);
            fCmd.Parameters.AddWithValue("@feedbackId", feedbackId);
            fCmd.Parameters.AddWithValue("@name", f.FileName);
            fCmd.Parameters.AddWithValue("@contentType", f.ContentType);
            fCmd.Parameters.AddWithValue("@size", f.SizeBytes);
            fCmd.Parameters.AddWithValue("@encoding", f.Encoding);
            fCmd.Parameters.AddWithValue("@encodedData", f.EncodedData);
            await fCmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return feedbackId;
    }

    public async Task<IReadOnlyList<EmployeeFeedbackDto>> ListFeedbackForOrgAsync(Guid orgId, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await EnsureFeedbackSchemaAsync(conn, ct);
        var items = new List<(Guid Id, Guid OrgId, string Email, string? Name, string? Mst, string Cat, string Msg, string Status, DateTime Created)>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT TOP 200 FeedbackId, OrgId, SenderEmail, SenderName, CompanyTaxCode, Category, Message, Status, CreatedAtUtc
                FROM audit.EmployeeFeedback
                WHERE OrgId = @orgId
                ORDER BY CreatedAtUtc DESC;
                """;
            cmd.Parameters.AddWithValue("@orgId", orgId);
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            while (await rd.ReadAsync(ct))
            {
                items.Add((
                    rd.GetGuid(0),
                    rd.GetGuid(1),
                    rd.GetString(2),
                    rd.IsDBNull(3) ? null : rd.GetString(3),
                    rd.IsDBNull(4) ? null : rd.GetString(4),
                    rd.GetString(5),
                    rd.GetString(6),
                    rd.GetString(7),
                    rd.GetDateTime(8)));
            }
        }

        var filesByFeedback = new Dictionary<Guid, List<FeedbackAttachmentDto>>();
        if (items.Count > 0)
        {
            await using var fCmd = conn.CreateCommand();
            fCmd.CommandText = """
                SELECT ff.FeedbackId, ff.FileId, ff.FileName, ff.ContentType, ff.SizeBytes,
                       ISNULL(ff.Encoding, N'RAW_B64'), ISNULL(LEN(ff.EncodedData), 0)
                FROM audit.EmployeeFeedbackFiles ff
                JOIN audit.EmployeeFeedback f ON f.FeedbackId = ff.FeedbackId
                WHERE f.OrgId = @orgId
                ORDER BY ff.FileName ASC;
                """;
            fCmd.Parameters.AddWithValue("@orgId", orgId);
            await using var rd = await fCmd.ExecuteReaderAsync(ct);
            while (await rd.ReadAsync(ct))
            {
                var fbId = rd.GetGuid(0);
                if (!filesByFeedback.TryGetValue(fbId, out var list))
                {
                    list = [];
                    filesByFeedback[fbId] = list;
                }
                list.Add(new FeedbackAttachmentDto(
                    rd.GetGuid(1),
                    rd.GetString(2),
                    rd.GetString(3),
                    rd.GetInt64(4),
                    rd.GetString(5),
                    Convert.ToInt32(rd.GetValue(6))));
            }
        }

        return items.Select(i => new EmployeeFeedbackDto(
            i.Id,
            i.OrgId,
            i.Email,
            i.Name,
            i.Mst,
            i.Cat,
            i.Msg,
            i.Status,
            i.Created,
            filesByFeedback.TryGetValue(i.Id, out var att) ? att : [])).ToList();
    }

    public async Task<FeedbackFileRecord?> GetFeedbackFileAsync(Guid orgId, Guid fileId, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await EnsureFeedbackSchemaAsync(conn, ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT ff.FileId, f.OrgId, ff.FileName, ff.ContentType, ff.SizeBytes, ff.StoredPath, ff.Encoding, ff.EncodedData
            FROM audit.EmployeeFeedbackFiles ff
            JOIN audit.EmployeeFeedback f ON f.FeedbackId = ff.FeedbackId
            WHERE ff.FileId = @fileId AND f.OrgId = @orgId;
            """;
        cmd.Parameters.AddWithValue("@fileId", fileId);
        cmd.Parameters.AddWithValue("@orgId", orgId);
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        if (!await rd.ReadAsync(ct)) return null;
        return new FeedbackFileRecord(
            rd.GetGuid(0),
            rd.GetGuid(1),
            rd.GetString(2),
            rd.GetString(3),
            rd.GetInt64(4),
            rd.IsDBNull(5) ? null : rd.GetString(5),
            rd.IsDBNull(6) ? null : rd.GetString(6),
            rd.IsDBNull(7) ? null : rd.GetString(7));
    }

    public async Task<bool> UpdateFeedbackStatusAsync(Guid orgId, Guid feedbackId, string status, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await EnsureFeedbackSchemaAsync(conn, ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE audit.EmployeeFeedback
            SET Status = @status
            WHERE FeedbackId = @feedbackId AND OrgId = @orgId;
            """;
        cmd.Parameters.AddWithValue("@status", status);
        cmd.Parameters.AddWithValue("@feedbackId", feedbackId);
        cmd.Parameters.AddWithValue("@orgId", orgId);
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }
}
