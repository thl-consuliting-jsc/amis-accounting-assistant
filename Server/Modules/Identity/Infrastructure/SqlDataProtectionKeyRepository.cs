using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace AmisAssistant.Server.Modules.Identity.Infrastructure;

/// <summary>
/// Lưu trữ bộ khóa ASP.NET Core DataProtection bền vững trong SQL Server (HUNG_DB3 · storage.DataProtectionKeys).
/// Khắc phục triệt để lỗi IIS AppPool (LoadUserProfile=false) hoặc mỗi lần deploy/restart bị mất khóa tạm trong RAM
/// khiến EncryptedRefreshToken của Kho Google Drive không còn giải mã được.
/// </summary>
public sealed class SqlDataProtectionKeyRepository : IXmlRepository
{
    private readonly string _connectionString;
    private readonly ILogger<SqlDataProtectionKeyRepository>? _logger;
    private readonly object _schemaLock = new();
    private bool _schemaEnsured;

    public SqlDataProtectionKeyRepository(
        string connectionString,
        ILogger<SqlDataProtectionKeyRepository>? logger = null)
    {
        _connectionString = connectionString;
        _logger = logger;
    }

    public IReadOnlyCollection<XElement> GetAllElements()
    {
        try
        {
            using var conn = OpenConnection();
            EnsureSchema(conn);

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT XmlPayload FROM storage.DataProtectionKeys ORDER BY KeyId ASC;";
            var list = new List<XElement>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                if (reader.IsDBNull(0)) continue;
                var xml = reader.GetString(0);
                if (!string.IsNullOrWhiteSpace(xml))
                {
                    list.Add(XElement.Parse(xml));
                }
            }
            return list.AsReadOnly();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Không đọc được khóa DataProtection từ HUNG_DB3 (storage.DataProtectionKeys).");
            return Array.Empty<XElement>();
        }
    }

    public void StoreElement(XElement element, string friendlyName)
    {
        ArgumentNullException.ThrowIfNull(element);
        using var conn = OpenConnection();
        EnsureSchema(conn);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO storage.DataProtectionKeys (FriendlyName, XmlPayload, CreatedAtUtc)
            VALUES (@name, @xml, SYSUTCDATETIME());
            """;
        cmd.Parameters.AddWithValue("@name", string.IsNullOrWhiteSpace(friendlyName) ? "key" : friendlyName[..Math.Min(friendlyName.Length, 256)]);
        cmd.Parameters.AddWithValue("@xml", element.ToString(SaveOptions.DisableFormatting));
        cmd.ExecuteNonQuery();
    }

    private SqlConnection OpenConnection()
    {
        var conn = new SqlConnection(_connectionString);
        conn.Open();
        return conn;
    }

    private void EnsureSchema(SqlConnection conn)
    {
        if (_schemaEnsured) return;
        lock (_schemaLock)
        {
            if (_schemaEnsured) return;
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                IF SCHEMA_ID('storage') IS NULL
                    EXEC('CREATE SCHEMA storage');
                IF OBJECT_ID('storage.DataProtectionKeys', 'U') IS NULL
                BEGIN
                    CREATE TABLE storage.DataProtectionKeys (
                        KeyId INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                        FriendlyName NVARCHAR(256) NOT NULL,
                        XmlPayload NVARCHAR(MAX) NOT NULL,
                        CreatedAtUtc DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME()
                    );
                END
                """;
            cmd.ExecuteNonQuery();
            _schemaEnsured = true;
        }
    }
}
