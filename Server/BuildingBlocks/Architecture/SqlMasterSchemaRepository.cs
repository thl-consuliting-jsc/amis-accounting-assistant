using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace AmisAssistant.Server.BuildingBlocks.Architecture;

/// <summary>
/// Kho lưu trữ cấu trúc Master trên SQL Server HUNG_DB4 — bản main(server).
/// Tự động khởi tạo DB HUNG_DB4, đồng bộ danh mục 7 phân hệ ADR-001, lưu trữ kịch bản
/// PostgreSQL DDL cho PGlite máy khách, và tự động phát hiện bảng/cột mới thêm trên HUNG_DB4
/// để sinh bản nâng cấp tăng dần (CREATE TABLE / ALTER TABLE ADD COLUMN IF NOT EXISTS) đẩy xuống Client.
/// </summary>
public sealed class SqlMasterSchemaRepository : IMasterSchemaStore
{
    private static readonly string[] ManagedModuleSchemas =
        ["core", "etax", "bank", "amis", "audit", "cflow", "portal"];

    private static readonly Regex SafeSqlIdentifier =
        new(@"^[a-zA-Z_][a-zA-Z0-9_]{0,62}$", RegexOptions.Compiled);

    private readonly string? _connectionString;
    private readonly string _masterDbName;
    private readonly ILogger<SqlMasterSchemaRepository> _logger;
    private readonly SemaphoreSlim _syncLock = new(1, 1);
    private readonly InMemoryMasterSchemaStore _fallback = new();
    private volatile bool _sqlAvailable;

    public SqlMasterSchemaRepository(IConfiguration configuration, ILogger<SqlMasterSchemaRepository> logger)
    {
        _logger = logger;
        (_connectionString, _masterDbName) = ResolveMasterConnectionString(configuration);
    }

    public string MasterDatabaseName => _masterDbName;
    public bool IsConnected => _sqlAvailable;

    public static (string? ConnectionString, string DbName) ResolveMasterConnectionString(IConfiguration configuration)
    {
        string? explicitMaster = configuration.GetConnectionString("MasterDb")
            ?? configuration.GetConnectionString("MasterSchemaDb");
        if (!string.IsNullOrWhiteSpace(explicitMaster))
        {
            var b = new SqlConnectionStringBuilder(explicitMaster);
            if (string.IsNullOrWhiteSpace(b.InitialCatalog))
                b.InitialCatalog = "HUNG_DB4";
            return (b.ConnectionString, b.InitialCatalog);
        }

        string? baseCs = configuration.GetConnectionString("IdentityDb")
            ?? configuration.GetConnectionString("DefaultConnection");
        if (string.IsNullOrWhiteSpace(baseCs))
            return (null, "IN_MEMORY_MASTER");

        var derived = new SqlConnectionStringBuilder(baseCs)
        {
            InitialCatalog = "HUNG_DB4"
        };
        return (derived.ConnectionString, "HUNG_DB4");
    }

    public async Task InitializeAndSyncAsync(
        IReadOnlyList<IModuleDescriptor> codeModules,
        IReadOnlyList<ClientSqlMigration> codeMigrations,
        CancellationToken ct = default)
    {
        await _fallback.InitializeAndSyncAsync(codeModules, codeMigrations, ct);

        if (string.IsNullOrWhiteSpace(_connectionString))
            return;

        await _syncLock.WaitAsync(ct);
        try
        {
            await EnsureDatabaseAndBaselineScriptAsync(ct);

            await using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync(ct);

            int existingColumnCatalogCount = await conn.ExecuteScalarAsync<int>(
                "SELECT COUNT(1) FROM meta.SchemaColumnCatalog;");

            int newlyInsertedCodeMigrations = 0;
            string combinedNewCodeSql = string.Empty;

            await UpsertModulesAsync(conn, codeModules);
            (newlyInsertedCodeMigrations, combinedNewCodeSql) = await UpsertCodeMigrationsAsync(conn, codeMigrations);
            await SeedCanonicalCatalogsAsync(conn);

            int liveTableCount = await conn.ExecuteScalarAsync<int>(@"
                SELECT COUNT(1)
                FROM sys.tables t
                INNER JOIN sys.schemas s ON s.schema_id = t.schema_id
                WHERE LOWER(s.name) IN ('core', 'etax', 'bank', 'amis', 'audit', 'cflow', 'portal')
                  AND t.is_ms_shipped = 0;");
            int customMigCount = await conn.ExecuteScalarAsync<int>(
                "SELECT COUNT(1) FROM meta.ClientSchemaMigrations WHERE Origin <> N'CODE_SEED';");

            if (existingColumnCatalogCount == 0 ||
                (customMigCount == 0 && liveTableCount <= GetCanonicalTableCatalog().Count))
            {
                // Khởi tạo baseline cho toàn bộ bảng/cột chuẩn của v1..v4 chỉ bằng 1 câu lệnh SQL duy nhất
                int maxCodeVer = codeMigrations.Count == 0 ? 4 : codeMigrations.Max(m => m.Version);
                await SnapshotCurrentSqlColumnsIntoCatalogAsync(conn, maxCodeVer, filterSqlReference: null);
            }
            else if (newlyInsertedCodeMigrations > 0 && !string.IsNullOrWhiteSpace(combinedNewCodeSql))
            {
                int maxCodeVer = codeMigrations.Max(m => m.Version);
                await SnapshotCurrentSqlColumnsIntoCatalogAsync(conn, maxCodeVer, filterSqlReference: combinedNewCodeSql);
            }

            int maxVer = await conn.ExecuteScalarAsync<int>(
                "SELECT ISNULL(MAX(Version), 1) FROM meta.ClientSchemaMigrations WHERE IsActive = 1;");
            await conn.ExecuteAsync(@"
                UPDATE meta.SystemState
                SET DbSchemaVersion = @MaxVer,
                    MasterDbName = DB_NAME(),
                    UpdatedAtUtc = SYSUTCDATETIME()
                WHERE MasterKey = N'MAIN';",
                new { MaxVer = maxVer });

            _sqlAvailable = true;
        }
        catch (Exception ex)
        {
            _sqlAvailable = false;
            _logger.LogWarning(ex, "Không kết nối được HUNG_DB4 ({Db}); tạm thời dùng bộ nhớ cục bộ.", _masterDbName);
            return;
        }
        finally
        {
            _syncLock.Release();
        }

        // Quét ngay xem trên HUNG_DB4 có bảng/cột mới nào được DBA/Dev thêm trực tiếp hay không
        await DetectAndPublishMasterDiffAsync("STARTUP_SYNC", ct);
    }

    public async Task<IReadOnlyList<ClientSqlMigration>> LoadActiveMigrationsAsync(CancellationToken ct = default)
    {
        if (!_sqlAvailable || string.IsNullOrWhiteSpace(_connectionString))
            return await _fallback.LoadActiveMigrationsAsync(ct);

        try
        {
            await using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync(ct);
            var rows = await conn.QueryAsync<SqlMigrationRow>(@"
                SELECT Version, ModuleId, MigrationName, PostgresSql, Description, Origin
                FROM meta.ClientSchemaMigrations
                WHERE IsActive = 1
                ORDER BY Version ASC;");

            return rows.Select(r => new ClientSqlMigration(
                Version: r.Version,
                ModuleId: r.ModuleId,
                Name: r.MigrationName,
                PostgresSql: r.PostgresSql,
                Description: r.Description,
                Origin: r.Origin)).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Lỗi đọc meta.ClientSchemaMigrations từ HUNG_DB4; dùng bản dự phòng.");
            return await _fallback.LoadActiveMigrationsAsync(ct);
        }
    }

    public async Task<ClientSqlMigration> RegisterCustomMigrationAsync(
        string moduleId,
        string name,
        string postgresSql,
        string? description,
        string actor,
        string origin = "ADMIN_SQL",
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(moduleId))
            throw new ArgumentException("Thiếu mã phân hệ (moduleId).");
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Thiếu tên bản nâng cấp (name).");
        if (string.IsNullOrWhiteSpace(postgresSql))
            throw new ArgumentException("Thiếu câu lệnh PostgreSQL DDL (postgresSql).");

        string normModule = moduleId.Trim().ToLowerInvariant();
        string normName = name.Trim();
        string trimmedSql = postgresSql.Trim();

        if (!_sqlAvailable || string.IsNullOrWhiteSpace(_connectionString))
        {
            return await _fallback.RegisterCustomMigrationAsync(normModule, normName, trimmedSql, description, actor, origin, ct);
        }

        await _syncLock.WaitAsync(ct);
        try
        {
            await using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);

            int nextVersion = await conn.ExecuteScalarAsync<int>(
                "SELECT ISNULL(MAX(Version), 0) + 1 FROM meta.ClientSchemaMigrations WITH (UPDLOCK, HOLDLOCK);",
                transaction: tx);

            string finalName = Regex.IsMatch(normName, @"^\d{3}_")
                ? normName
                : $"{nextVersion:D3}_{normName}";
            string checksum = ComputeSha256(trimmedSql);

            await conn.ExecuteAsync(@"
                INSERT INTO meta.ClientSchemaMigrations
                    (Version, ModuleId, MigrationName, Description, PostgresSql, ChecksumSha256, Origin, IsActive, CreatedBy)
                VALUES
                    (@Version, @ModuleId, @MigrationName, @Description, @PostgresSql, @Checksum, @Origin, 1, @Actor);

                UPDATE meta.SystemState
                SET DbSchemaVersion = @Version,
                    UpdatedAtUtc = SYSUTCDATETIME(),
                    UpdatedBy = @Actor
                WHERE MasterKey = N'MAIN';",
                new
                {
                    Version = nextVersion,
                    ModuleId = normModule,
                    MigrationName = finalName,
                    Description = description,
                    PostgresSql = trimmedSql,
                    Checksum = checksum,
                    Origin = origin,
                    Actor = string.IsNullOrWhiteSpace(actor) ? "OWNER" : actor
                },
                transaction: tx);

            await tx.CommitAsync(ct);

            var created = new ClientSqlMigration(nextVersion, normModule, finalName, trimmedSql, description, origin);
            await _fallback.RegisterCustomMigrationAsync(normModule, finalName, trimmedSql, description, actor, origin, ct);
            return created;
        }
        finally
        {
            _syncLock.Release();
        }
    }

    /// <summary>
    /// Tự động quét cấu trúc thực tế của 7 schema (core, etax, bank, amis, audit, cflow, portal) trên HUNG_DB4.
    /// Nếu phát hiện bảng mới hoặc cột mới chưa từng phát hành xuống PGlite máy khách,
    /// tự động sinh bản Migration PostgreSQL idempotent (CREATE TABLE IF NOT EXISTS / ALTER TABLE ADD COLUMN IF NOT EXISTS)
    /// và tăng DbSchemaVersion để mọi máy khách tự động nâng cấp cấu trúc ở ổ C:.
    /// </summary>
    public async Task<IReadOnlyList<ClientSqlMigration>> DetectAndPublishMasterDiffAsync(
        string actor = "MASTER_DIFF_SCANNER",
        CancellationToken ct = default)
    {
        if (!_sqlAvailable || string.IsNullOrWhiteSpace(_connectionString))
            return Array.Empty<ClientSqlMigration>();

        await _syncLock.WaitAsync(ct);
        try
        {
            await using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync(ct);

            var liveColumns = (await QueryLiveMasterColumnsAsync(conn)).ToList();
            if (liveColumns.Count == 0)
                return Array.Empty<ClientSqlMigration>();

            var knownSet = new HashSet<string>(
                await conn.QueryAsync<string>(@"
                    SELECT LOWER(SchemaName + N'.' + TableName + N'.' + ColumnName)
                    FROM meta.SchemaColumnCatalog;"),
                StringComparer.OrdinalIgnoreCase);

            var missingColumns = liveColumns
                .Where(c => SafeSqlIdentifier.IsMatch(c.SchemaName) &&
                            SafeSqlIdentifier.IsMatch(c.TableName) &&
                            SafeSqlIdentifier.IsMatch(c.ColumnName) &&
                            !knownSet.Contains($"{c.SchemaName}.{c.TableName}.{c.ColumnName}"))
                .ToList();

            if (missingColumns.Count == 0)
                return Array.Empty<ClientSqlMigration>();

            var knownTables = new HashSet<string>(
                await conn.QueryAsync<string>(@"
                    SELECT DISTINCT LOWER(SchemaName + N'.' + TableName)
                    FROM meta.SchemaColumnCatalog;"),
                StringComparer.OrdinalIgnoreCase);

            var generated = new List<ClientSqlMigration>();

            foreach (var moduleGroup in missingColumns.GroupBy(c => c.SchemaName.ToLowerInvariant()))
            {
                string schema = moduleGroup.Key;
                var ddlBuilder = new StringBuilder();
                ddlBuilder.AppendLine($"CREATE SCHEMA IF NOT EXISTS \"{schema}\";");
                ddlBuilder.AppendLine();

                var newTableNames = new List<string>();
                var alteredTableNames = new List<string>();

                foreach (var tableGroup in moduleGroup.GroupBy(c => c.TableName.ToLowerInvariant()))
                {
                    string table = tableGroup.Key;
                    string tableKey = $"{schema}.{table}";

                    if (!knownTables.Contains(tableKey))
                    {
                        // Bảng hoàn toàn mới trên HUNG_DB4 -> sinh CREATE TABLE IF NOT EXISTS đầy đủ các cột và khóa chính
                        var allColsOfNewTable = liveColumns
                            .Where(c => c.SchemaName.Equals(schema, StringComparison.OrdinalIgnoreCase) &&
                                        c.TableName.Equals(table, StringComparison.OrdinalIgnoreCase))
                            .OrderBy(c => c.ColumnId)
                            .ToList();

                        ddlBuilder.AppendLine($"CREATE TABLE IF NOT EXISTS \"{schema}\".\"{table}\" (");
                        var colDefs = new List<string>();
                        var pkCols = allColsOfNewTable.Where(c => c.IsPrimaryKey).OrderBy(c => c.PkOrdinal).ToList();

                        foreach (var col in allColsOfNewTable)
                        {
                            string pgColName = col.ColumnName.ToLowerInvariant();
                            string pgType = MapSqlServerTypeToPostgres(col);
                            string nullClause = !col.IsNullable
                                ? $" NOT NULL DEFAULT {DefaultLiteralForPostgresType(pgType, pgColName)}"
                                : string.Empty;
                            if (col.IsPrimaryKey && pkCols.Count == 1)
                            {
                                nullClause = " NOT NULL";
                            }
                            colDefs.Add($"    \"{pgColName}\" {pgType}{nullClause}");
                        }

                        if (pkCols.Count > 0)
                        {
                            string pkList = string.Join(", ", pkCols.Select(p => $"\"{p.ColumnName.ToLowerInvariant()}\""));
                            colDefs.Add($"    PRIMARY KEY ({pkList})");
                        }

                        ddlBuilder.AppendLine(string.Join(",\n", colDefs));
                        ddlBuilder.AppendLine(");");
                        ddlBuilder.AppendLine();
                        newTableNames.Add($"{schema}.{table}");
                    }
                    else
                    {
                        // Bảng đã có ở máy khách -> sinh ALTER TABLE ... ADD COLUMN IF NOT EXISTS an toàn không mất dữ liệu cũ
                        foreach (var col in tableGroup.OrderBy(c => c.ColumnId))
                        {
                            string pgColName = col.ColumnName.ToLowerInvariant();
                            string pgType = MapSqlServerTypeToPostgres(col);
                            string nullAndDefault = !col.IsNullable
                                ? $" NOT NULL DEFAULT {DefaultLiteralForPostgresType(pgType, pgColName)}"
                                : string.Empty;
                            ddlBuilder.AppendLine(
                                $"ALTER TABLE \"{schema}\".\"{table}\" ADD COLUMN IF NOT EXISTS \"{pgColName}\" {pgType}{nullAndDefault};");
                        }
                        ddlBuilder.AppendLine();
                        alteredTableNames.Add($"{schema}.{table}");
                    }
                }

                string postgresDdl = ddlBuilder.ToString().Trim();
                string summaryDesc = BuildDiffDescription(schema, newTableNames, alteredTableNames);

                await using var tx = await conn.BeginTransactionAsync(ct);
                int nextVer = await conn.ExecuteScalarAsync<int>(
                    "SELECT ISNULL(MAX(Version), 0) + 1 FROM meta.ClientSchemaMigrations WITH (UPDLOCK, HOLDLOCK);",
                    transaction: tx);

                string stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
                string migName = $"{nextVer:D3}_{schema}_master_sync_{stamp}";
                string checksum = ComputeSha256(postgresDdl);

                await conn.ExecuteAsync(@"
                    INSERT INTO meta.ClientSchemaMigrations
                        (Version, ModuleId, MigrationName, Description, PostgresSql, ChecksumSha256, Origin, IsActive, CreatedBy)
                    VALUES
                        (@Version, @ModuleId, @MigrationName, @Description, @PostgresSql, @Checksum, N'MASTER_DIFF', 1, @Actor);

                    UPDATE meta.SystemState
                    SET DbSchemaVersion = @Version,
                        UpdatedAtUtc = SYSUTCDATETIME(),
                        UpdatedBy = @Actor
                    WHERE MasterKey = N'MAIN';",
                    new
                    {
                        Version = nextVer,
                        ModuleId = schema,
                        MigrationName = migName,
                        Description = summaryDesc,
                        PostgresSql = postgresDdl,
                        Checksum = checksum,
                        Actor = actor
                    },
                    transaction: tx);

                foreach (var tableGroup in moduleGroup.GroupBy(c => c.TableName.ToLowerInvariant()))
                {
                    string table = tableGroup.Key;
                    var tableCols = liveColumns
                        .Where(c => c.SchemaName.Equals(schema, StringComparison.OrdinalIgnoreCase) &&
                                    c.TableName.Equals(table, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    string pkCols = string.Join(",", tableCols.Where(c => c.IsPrimaryKey).OrderBy(c => c.PkOrdinal).Select(c => c.ColumnName.ToLowerInvariant()));
                    if (string.IsNullOrWhiteSpace(pkCols)) pkCols = "id";

                    await conn.ExecuteAsync(@"
                        MERGE meta.SchemaTableCatalog AS target
                        USING (SELECT @SchemaName AS SchemaName, @TableName AS TableName) AS src
                        ON target.SchemaName = src.SchemaName AND target.TableName = src.TableName
                        WHEN NOT MATCHED THEN
                            INSERT (SchemaName, TableName, ModuleId, IntroducedInVersion, PrimaryKeyColumns, Purpose, IsExtensible)
                            VALUES (@SchemaName, @TableName, @ModuleId, @Ver, @PkCols, @Purpose, 1)
                        WHEN MATCHED THEN
                            UPDATE SET UpdatedAtUtc = SYSUTCDATETIME();",
                        new
                        {
                            SchemaName = schema,
                            TableName = table,
                            ModuleId = schema,
                            Ver = nextVer,
                            PkCols = pkCols,
                            Purpose = $"Đồng bộ tự động từ HUNG_DB4 main(server) ở phiên bản v{nextVer}"
                        },
                        transaction: tx);
                }

                foreach (var col in moduleGroup)
                {
                    await conn.ExecuteAsync(@"
                        MERGE meta.SchemaColumnCatalog AS target
                        USING (SELECT @SchemaName AS SchemaName, @TableName AS TableName, @ColumnName AS ColumnName) AS src
                        ON target.SchemaName = src.SchemaName AND target.TableName = src.TableName AND target.ColumnName = src.ColumnName
                        WHEN NOT MATCHED THEN
                            INSERT (SchemaName, TableName, ColumnName, PostgresType, IsNullable, IntroducedInVersion)
                            VALUES (@SchemaName, @TableName, @ColumnName, @PgType, @IsNullable, @Ver);",
                        new
                        {
                            SchemaName = col.SchemaName.ToLowerInvariant(),
                            TableName = col.TableName.ToLowerInvariant(),
                            ColumnName = col.ColumnName.ToLowerInvariant(),
                            PgType = MapSqlServerTypeToPostgres(col),
                            col.IsNullable,
                            Ver = nextVer
                        },
                        transaction: tx);
                }

                await tx.CommitAsync(ct);

                var created = new ClientSqlMigration(nextVer, schema, migName, postgresDdl, summaryDesc, "MASTER_DIFF");
                generated.Add(created);
                _logger.LogInformation(
                    "Đã phát hiện thay đổi cấu trúc trên HUNG_DB4 và phát hành Migration v{Ver} ({Name}): {Desc}",
                    nextVer, migName, summaryDesc);
            }

            return generated;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Lỗi khi quét chênh lệch cấu trúc trên HUNG_DB4.");
            return Array.Empty<ClientSqlMigration>();
        }
        finally
        {
            _syncLock.Release();
        }
    }

    public async Task<MasterSchemaStatusDto> GetStatusAsync(
        int currentSchemaVersion,
        int currentRuleVersion,
        CancellationToken ct = default)
    {
        if (!_sqlAvailable || string.IsNullOrWhiteSpace(_connectionString))
            return await _fallback.GetStatusAsync(currentSchemaVersion, currentRuleVersion, ct);

        await using var conn = new SqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        int moduleCount = await conn.ExecuteScalarAsync<int>("SELECT COUNT(1) FROM meta.Modules WHERE IsEnabled = 1;");
        int migCount = await conn.ExecuteScalarAsync<int>("SELECT COUNT(1) FROM meta.ClientSchemaMigrations WHERE IsActive = 1;");
        var updatedAt = await conn.ExecuteScalarAsync<DateTime?>("SELECT UpdatedAtUtc FROM meta.SystemState WHERE MasterKey = N'MAIN';")
            ?? DateTime.UtcNow;

        var tables = (await conn.QueryAsync<MasterTableCatalogEntryDto>(@"
            SELECT SchemaName, TableName, ModuleId, IntroducedInVersion, PrimaryKeyColumns, Purpose, IsExtensible
            FROM meta.SchemaTableCatalog
            ORDER BY IntroducedInVersion ASC, SchemaName ASC, TableName ASC;")).ToList();

        var streams = (await conn.QueryAsync<MasterSyncStreamCatalogEntryDto>(@"
            SELECT StreamKey, ModuleId, TargetSchema, TargetTable, RequiredPermission, MinSchemaVersion, Description
            FROM meta.SyncStreamCatalog
            WHERE IsActive = 1
            ORDER BY ModuleId ASC, StreamKey ASC;")).ToList();

        return new MasterSchemaStatusDto(
            MasterDatabaseName: _masterDbName,
            IsPersistenceConnected: true,
            CurrentDbSchemaVersion: currentSchemaVersion,
            CurrentRuleVersion: currentRuleVersion,
            TotalModules: moduleCount,
            TotalMigrations: migCount,
            TotalTables: tables.Count,
            LastSyncedAtUtc: updatedAt,
            Tables: tables,
            Streams: streams);
    }

    public async Task RecordClientTelemetryAsync(
        string companyTaxCode,
        string actorKey,
        int clientSchemaVersion,
        long lastSequence,
        CancellationToken ct = default)
    {
        if (!_sqlAvailable || string.IsNullOrWhiteSpace(_connectionString))
            return;

        try
        {
            await using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync(ct);
            await conn.ExecuteAsync(@"
                MERGE meta.ClientNodeTelemetry AS target
                USING (SELECT @TaxCode AS CompanyTaxCode, @ActorKey AS ActorKey) AS src
                ON target.CompanyTaxCode = src.CompanyTaxCode AND target.ActorKey = src.ActorKey
                WHEN MATCHED THEN
                    UPDATE SET ClientSchemaVersion = @Ver, LastSequence = @Seq, ReportedAtUtc = SYSUTCDATETIME()
                WHEN NOT MATCHED THEN
                    INSERT (CompanyTaxCode, ActorKey, ClientSchemaVersion, LastSequence)
                    VALUES (@TaxCode, @ActorKey, @Ver, @Seq);",
                new
                {
                    TaxCode = (companyTaxCode ?? "").Trim().ToUpperInvariant(),
                    ActorKey = string.IsNullOrWhiteSpace(actorKey) ? "anonymous" : actorKey.Trim(),
                    Ver = clientSchemaVersion,
                    Seq = Math.Max(0, lastSequence)
                });
        }
        catch
        {
            // Telemetry không làm gián đoạn luồng nghiệp vụ chính.
        }
    }

    private async Task EnsureDatabaseAndBaselineScriptAsync(CancellationToken ct)
    {
        var builder = new SqlConnectionStringBuilder(_connectionString!);
        string targetDb = builder.InitialCatalog;
        if (!string.IsNullOrWhiteSpace(targetDb))
        {
            var masterBuilder = new SqlConnectionStringBuilder(_connectionString!)
            {
                InitialCatalog = "master"
            };
            await using var masterConn = new SqlConnection(masterBuilder.ConnectionString);
            await masterConn.OpenAsync(ct);
            await using var dbCmd = masterConn.CreateCommand();
            dbCmd.CommandText = $"IF DB_ID(@dbName) IS NULL CREATE DATABASE [{targetDb.Replace("]", "]]")}];";
            dbCmd.Parameters.AddWithValue("@dbName", targetDb);
            await dbCmd.ExecuteNonQueryAsync(ct);
        }

        string? sqlPath = ResolveInitScriptPath("001_init_hung_db4.sql");
        if (sqlPath != null && File.Exists(sqlPath))
        {
            await using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync(ct);

            // Nếu HUNG_DB4 đã có đủ 28+ bảng chuẩn thì không cần chạy lại 38 batch khởi tạo qua mạng WAN
            int existingTables = await conn.ExecuteScalarAsync<int>(@"
                SELECT COUNT(1)
                FROM sys.tables t
                INNER JOIN sys.schemas s ON s.schema_id = t.schema_id
                WHERE LOWER(s.name) IN ('meta', 'core', 'etax', 'bank', 'amis', 'audit', 'cflow', 'portal')
                  AND t.is_ms_shipped = 0;");
            if (existingTables >= 35)
                return;

            string script = await File.ReadAllTextAsync(sqlPath, ct);
            var batches = Regex.Split(script, @"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)
                .Where(b => !string.IsNullOrWhiteSpace(b))
                .ToList();

            // Gộp các batch CREATE TABLE không phải CREATE SCHEMA để giảm tối đa số lượt round-trip WAN
            foreach (var batch in batches)
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = batch;
                cmd.CommandTimeout = 60;
                await cmd.ExecuteNonQueryAsync(ct);
            }
        }
    }

    private static async Task UpsertModulesAsync(SqlConnection conn, IReadOnlyList<IModuleDescriptor> modules)
    {
        int order = 10;
        foreach (var m in modules)
        {
            string capsJson = JsonSerializer.Serialize(m.Capabilities);
            await conn.ExecuteAsync(@"
                MERGE meta.Modules AS target
                USING (SELECT @ModuleId AS ModuleId) AS src
                ON target.ModuleId = src.ModuleId
                WHEN MATCHED THEN
                    UPDATE SET
                        SchemaName = @ModuleId,
                        DisplayName = @DisplayName,
                        ModuleVersion = @Version,
                        RequiredClientSchemaVersion = @ReqVer,
                        CapabilitiesJson = @Caps,
                        UpdatedAtUtc = SYSUTCDATETIME()
                WHEN NOT MATCHED THEN
                    INSERT (ModuleId, SchemaName, DisplayName, ModuleVersion, RequiredClientSchemaVersion, CapabilitiesJson, IsEnabled, SortOrder)
                    VALUES (@ModuleId, @ModuleId, @DisplayName, @Version, @ReqVer, @Caps, 1, @SortOrder);",
                new
                {
                    ModuleId = m.ModuleId.ToLowerInvariant(),
                    m.DisplayName,
                    m.Version,
                    ReqVer = m.RequiredClientSchemaVersion,
                    Caps = capsJson,
                    SortOrder = order
                });
            order += 10;
        }
    }

    private static async Task<(int NewlyInsertedCount, string CombinedNewSql)> UpsertCodeMigrationsAsync(
        SqlConnection conn,
        IReadOnlyList<ClientSqlMigration> migrations)
    {
        var existingVersions = new HashSet<int>(
            await conn.QueryAsync<int>("SELECT Version FROM meta.ClientSchemaMigrations;"));

        int newlyInserted = 0;
        var sbNewSql = new StringBuilder();

        foreach (var mig in migrations.OrderBy(m => m.Version))
        {
            string checksum = ComputeSha256(mig.PostgresSql);
            if (!existingVersions.Contains(mig.Version))
            {
                newlyInserted++;
                sbNewSql.AppendLine(mig.PostgresSql);
            }

            await conn.ExecuteAsync(@"
                MERGE meta.ClientSchemaMigrations AS target
                USING (SELECT @Version AS Version) AS src
                ON target.Version = src.Version
                WHEN MATCHED AND target.Origin = N'CODE_SEED' THEN
                    UPDATE SET
                        ModuleId = @ModuleId,
                        MigrationName = @Name,
                        Description = COALESCE(@Description, target.Description),
                        PostgresSql = @PostgresSql,
                        ChecksumSha256 = @Checksum,
                        UpdatedAtUtc = SYSUTCDATETIME()
                WHEN NOT MATCHED THEN
                    INSERT (Version, ModuleId, MigrationName, Description, PostgresSql, ChecksumSha256, Origin, IsActive, CreatedBy)
                    VALUES (@Version, @ModuleId, @Name, @Description, @PostgresSql, @Checksum, N'CODE_SEED', 1, N'CODE_SEED');",
                new
                {
                    mig.Version,
                    ModuleId = mig.ModuleId.ToLowerInvariant(),
                    mig.Name,
                    mig.Description,
                    mig.PostgresSql,
                    Checksum = checksum
                });
        }

        return (newlyInserted, sbNewSql.ToString());
    }

    private static async Task SeedCanonicalCatalogsAsync(SqlConnection conn)
    {
        var canonicalTables = GetCanonicalTableCatalog();
        int existingTables = await conn.ExecuteScalarAsync<int>("SELECT COUNT(1) FROM meta.SchemaTableCatalog;");
        if (existingTables < canonicalTables.Count)
        {
            await conn.ExecuteAsync(@"
                MERGE meta.SchemaTableCatalog AS target
                USING (SELECT @SchemaName AS SchemaName, @TableName AS TableName) AS src
                ON target.SchemaName = src.SchemaName AND target.TableName = src.TableName
                WHEN MATCHED THEN
                    UPDATE SET
                        ModuleId = @ModuleId,
                        IntroducedInVersion = @IntroducedInVersion,
                        PrimaryKeyColumns = @PrimaryKeyColumns,
                        Purpose = @Purpose,
                        IsExtensible = @IsExtensible,
                        UpdatedAtUtc = SYSUTCDATETIME()
                WHEN NOT MATCHED THEN
                    INSERT (SchemaName, TableName, ModuleId, IntroducedInVersion, PrimaryKeyColumns, Purpose, IsExtensible)
                    VALUES (@SchemaName, @TableName, @ModuleId, @IntroducedInVersion, @PrimaryKeyColumns, @Purpose, @IsExtensible);",
                canonicalTables);
        }

        var canonicalStreams = GetCanonicalStreamCatalog();
        int existingStreams = await conn.ExecuteScalarAsync<int>("SELECT COUNT(1) FROM meta.SyncStreamCatalog;");
        if (existingStreams < canonicalStreams.Count)
        {
            await conn.ExecuteAsync(@"
                MERGE meta.SyncStreamCatalog AS target
                USING (SELECT @StreamKey AS StreamKey) AS src
                ON target.StreamKey = src.StreamKey
                WHEN MATCHED THEN
                    UPDATE SET
                        ModuleId = @ModuleId,
                        TargetSchema = @TargetSchema,
                        TargetTable = @TargetTable,
                        RequiredPermission = @RequiredPermission,
                        MinSchemaVersion = @MinSchemaVersion,
                        Description = @Description,
                        UpdatedAtUtc = SYSUTCDATETIME()
                WHEN NOT MATCHED THEN
                    INSERT (StreamKey, ModuleId, TargetSchema, TargetTable, RequiredPermission, MinSchemaVersion, IsActive, Description)
                    VALUES (@StreamKey, @ModuleId, @TargetSchema, @TargetTable, @RequiredPermission, @MinSchemaVersion, 1, @Description);",
                canonicalStreams);
        }
    }

    private static async Task SnapshotCurrentSqlColumnsIntoCatalogAsync(
        SqlConnection conn,
        int versionTag,
        string? filterSqlReference)
    {
        if (filterSqlReference == null)
        {
            // Thực hiện 1 câu lệnh INSERT ... SELECT duy nhất ngay trên SQL Server (~5ms thay vì 340 lượt mạng WAN)
            await conn.ExecuteAsync(@"
                INSERT INTO meta.SchemaColumnCatalog (SchemaName, TableName, ColumnName, PostgresType, IsNullable, IntroducedInVersion)
                SELECT
                    LOWER(s.name),
                    LOWER(t.name),
                    LOWER(c.name),
                    CASE
                        WHEN LOWER(c.name) LIKE N'%\_json' ESCAPE N'\' THEN N'JSONB'
                        WHEN LOWER(ty.name) = N'bit' THEN N'BOOLEAN'
                        WHEN LOWER(ty.name) IN (N'tinyint', N'smallint', N'int') THEN N'INTEGER'
                        WHEN LOWER(ty.name) = N'bigint' THEN N'BIGINT'
                        WHEN LOWER(ty.name) IN (N'decimal', N'numeric') THEN
                            N'NUMERIC(' + CAST(CASE WHEN c.precision > 0 THEN c.precision ELSE 18 END AS NVARCHAR(10)) + N', ' + CAST(c.scale AS NVARCHAR(10)) + N')'
                        WHEN LOWER(ty.name) IN (N'money', N'smallmoney') THEN N'NUMERIC(18, 2)'
                        WHEN LOWER(ty.name) IN (N'float', N'real') THEN N'DOUBLE PRECISION'
                        WHEN LOWER(ty.name) = N'date' THEN N'DATE'
                        WHEN LOWER(ty.name) IN (N'datetime', N'datetime2', N'smalldatetime', N'datetimeoffset') THEN N'TIMESTAMPTZ'
                        WHEN LOWER(ty.name) IN (N'binary', N'varbinary', N'image') THEN N'BYTEA'
                        ELSE N'TEXT'
                    END,
                    c.is_nullable,
                    @Ver
                FROM sys.tables t
                INNER JOIN sys.schemas s ON s.schema_id = t.schema_id
                INNER JOIN sys.columns c ON c.object_id = t.object_id
                INNER JOIN sys.types ty ON ty.user_type_id = c.user_type_id
                WHERE LOWER(s.name) IN (N'core', N'etax', N'bank', N'amis', N'audit', N'cflow', N'portal')
                  AND t.is_ms_shipped = 0
                  AND NOT EXISTS (
                      SELECT 1
                      FROM meta.SchemaColumnCatalog cat
                      WHERE cat.SchemaName = LOWER(s.name)
                        AND cat.TableName = LOWER(t.name)
                        AND cat.ColumnName = LOWER(c.name)
                  );",
                new { Ver = versionTag });
            return;
        }

        var cols = (await QueryLiveMasterColumnsAsync(conn))
            .Where(col => filterSqlReference.Contains(col.ColumnName, StringComparison.OrdinalIgnoreCase))
            .Select(col => new
            {
                SchemaName = col.SchemaName.ToLowerInvariant(),
                TableName = col.TableName.ToLowerInvariant(),
                ColumnName = col.ColumnName.ToLowerInvariant(),
                PgType = MapSqlServerTypeToPostgres(col),
                col.IsNullable,
                Ver = versionTag
            })
            .ToList();

        if (cols.Count > 0)
        {
            await conn.ExecuteAsync(@"
                MERGE meta.SchemaColumnCatalog AS target
                USING (SELECT @SchemaName AS SchemaName, @TableName AS TableName, @ColumnName AS ColumnName) AS src
                ON target.SchemaName = src.SchemaName AND target.TableName = src.TableName AND target.ColumnName = src.ColumnName
                WHEN NOT MATCHED THEN
                    INSERT (SchemaName, TableName, ColumnName, PostgresType, IsNullable, IntroducedInVersion)
                    VALUES (@SchemaName, @TableName, @ColumnName, @PgType, @IsNullable, @Ver);",
                cols);
        }
    }

    private static async Task<IEnumerable<LiveSqlColumnInfo>> QueryLiveMasterColumnsAsync(SqlConnection conn)
    {
        return await conn.QueryAsync<LiveSqlColumnInfo>(@"
            SELECT
                LOWER(s.name) AS SchemaName,
                LOWER(t.name) AS TableName,
                LOWER(c.name) AS ColumnName,
                c.column_id   AS ColumnId,
                LOWER(ty.name) AS SqlTypeName,
                c.max_length  AS MaxLength,
                c.precision   AS NumericPrecision,
                c.scale       AS NumericScale,
                c.is_nullable AS IsNullable,
                CAST(CASE WHEN pk.column_id IS NOT NULL THEN 1 ELSE 0 END AS BIT) AS IsPrimaryKey,
                ISNULL(pk.key_ordinal, 0) AS PkOrdinal
            FROM sys.tables t
            INNER JOIN sys.schemas s ON s.schema_id = t.schema_id
            INNER JOIN sys.columns c ON c.object_id = t.object_id
            INNER JOIN sys.types ty ON ty.user_type_id = c.user_type_id
            OUTER APPLY (
                SELECT ic.column_id, ic.key_ordinal
                FROM sys.indexes i
                INNER JOIN sys.index_columns ic
                    ON ic.object_id = i.object_id AND ic.index_id = i.index_id
                WHERE i.object_id = t.object_id AND i.is_primary_key = 1 AND ic.column_id = c.column_id
            ) pk
            WHERE LOWER(s.name) IN ('core', 'etax', 'bank', 'amis', 'audit', 'cflow', 'portal')
              AND t.is_ms_shipped = 0
            ORDER BY s.name, t.name, c.column_id;");
    }

    private static string MapSqlServerTypeToPostgres(LiveSqlColumnInfo col)
    {
        if (col.ColumnName.EndsWith("_json", StringComparison.OrdinalIgnoreCase))
            return "JSONB";

        return col.SqlTypeName switch
        {
            "bit" => "BOOLEAN",
            "tinyint" or "smallint" or "int" => "INTEGER",
            "bigint" => "BIGINT",
            "decimal" or "numeric" => col.NumericPrecision > 0
                ? $"NUMERIC({col.NumericPrecision}, {col.NumericScale})"
                : "NUMERIC(18, 2)",
            "money" or "smallmoney" => "NUMERIC(18, 2)",
            "float" or "real" => "DOUBLE PRECISION",
            "date" => "DATE",
            "datetime" or "datetime2" or "smalldatetime" or "datetimeoffset" => "TIMESTAMPTZ",
            "binary" or "varbinary" or "image" => "BYTEA",
            _ => "TEXT"
        };
    }

    private static string DefaultLiteralForPostgresType(string pgType, string columnName)
    {
        if (pgType == "JSONB")
            return columnName.EndsWith("s_json", StringComparison.OrdinalIgnoreCase) ? "'[]'::jsonb" : "'{}'::jsonb";
        if (pgType == "BOOLEAN") return "FALSE";
        if (pgType is "INTEGER" or "BIGINT" or "DOUBLE PRECISION" || pgType.StartsWith("NUMERIC", StringComparison.Ordinal))
            return "0";
        if (pgType == "TIMESTAMPTZ") return "NOW()";
        if (pgType == "DATE") return "CURRENT_DATE";
        return "''";
    }

    private static string BuildDiffDescription(string schema, List<string> newTables, List<string> alteredTables)
    {
        var parts = new List<string>();
        if (newTables.Count > 0) parts.Add($"Thêm bảng mới: {string.Join(", ", newTables)}");
        if (alteredTables.Count > 0) parts.Add($"Bổ sung cột vào bảng: {string.Join(", ", alteredTables)}");
        return $"[HUNG_DB4 -> PGlite ({schema})] {string.Join("; ", parts)}";
    }

    internal static IReadOnlyList<MasterTableCatalogEntryDto> GetCanonicalTableCatalog() =>
    [
        // core (4 tables)
        new("core", "company_profiles", "core", 4, "company_tax_code", "Hồ sơ doanh nghiệp, chế độ kế toán TT200/TT133 và liên kết kho Drive", true),
        new("core", "module_states", "core", 4, "module_id,company_tax_code", "Trạng thái kích hoạt và phiên bản schema từng phân hệ tại máy khách", true),
        new("core", "sync_watermarks", "core", 4, "module_id,stream_key,company_tax_code", "Dấu mốc đồng bộ đa phân hệ (sequence, revision SHA-256, số dòng)", true),
        new("core", "task_workspaces", "core", 4, "id", "Không gian dữ liệu mở rộng linh hoạt cho các tác vụ kế toán mới", true),

        // etax (11 tables)
        new("etax", "invoice_relation_groups", "etax", 3, "id", "Nhóm liên kết chuỗi hóa đơn gốc - thay thế - điều chỉnh", true),
        new("etax", "invoices", "etax", 1, "id", "Đầy đủ 60+ trường Hóa đơn điện tử Mua vào & Bán ra (GDT/XML/MTT)", true),
        new("etax", "invoice_items", "etax", 1, "line_id", "Chi tiết dòng hàng hóa dịch vụ, chiết khấu, thuế suất, trường mở rộng", true),
        new("etax", "tax_declarations", "etax", 2, "id", "Tờ khai thuế Dịch vụ công & Thuế điện tử đầy đủ thông tin hồ sơ", true),
        new("etax", "tax_notifications", "etax", 3, "id", "Thông báo phản hồi của Cơ quan Thuế gắn với từng tờ khai", true),
        new("etax", "tax_attachments", "etax", 3, "id", "Phụ lục và tệp đính kèm của hồ sơ khai thuế", true),
        new("etax", "payment_vouchers", "etax", 2, "id", "Giấy nộp tiền vào Ngân sách Nhà nước đầy đủ ngân hàng & tài khoản", true),
        new("etax", "suppliers", "etax", 2, "company_tax_code,mst", "Danh mục Nhà cung cấp và trạng thái hoạt động MST người nộp thuế", true),
        new("etax", "sync_histories", "etax", 3, "id", "Nhật ký các phiên đồng bộ Hóa đơn & Thuế từ Tổng cục Thuế", true),
        new("etax", "sync_schedules", "etax", 3, "id", "Cấu hình lịch đồng bộ tự động đa luồng theo MST", true),
        new("etax", "sync_coverage_ledger", "etax", 3, "id", "Sổ cái độ phủ dữ liệu theo từng khoảng ngày và từng luồng", true),
        new("etax", "sync_watermarks", "etax", 2, "stream_key", "Dấu mốc đồng bộ tức thời của phân hệ eTax", false),

        // bank (4 tables)
        new("bank", "bank_accounts", "bank", 4, "id", "Danh mục tài khoản ngân hàng doanh nghiệp và TK kế toán 112", true),
        new("bank", "bank_statements", "bank", 4, "id", "Tệp sao kê ngân hàng theo kỳ (số dư đầu kỳ, cuối kỳ, tổng phát sinh)", true),
        new("bank", "bank_transactions", "bank", 4, "id", "Sổ chi tiết giao dịch sao kê ngân hàng Nợ/Có phục vụ định khoản", true),
        new("bank", "reconciliations", "bank", 4, "id", "Bảng đối chiếu giao dịch ngân hàng với Hóa đơn & Giấy nộp tiền", true),

        // amis (4 tables)
        new("amis", "partner_mappings", "amis", 4, "id", "Ánh xạ mã đối tượng KH/NCC giữa Hóa đơn/Sao kê và MISA AMIS", true),
        new("amis", "accounting_rules", "amis", 4, "id", "Từ điển quy tắc tự động định khoản Nợ/Có theo từ khóa & MST", true),
        new("amis", "voucher_batches", "amis", 4, "id", "Lô kết xuất chứng từ nhập khẩu MISA AMIS theo kỳ kế toán", true),
        new("amis", "voucher_lines", "amis", 4, "id", "Bút toán định khoản chi tiết chuẩn nhập khẩu MISA AMIS", true),

        // audit (2 tables)
        new("audit", "risk_rules", "audit", 4, "rule_code", "Danh mục quy tắc kiểm soát rủi ro Thuế GTGT, TNDN & Hóa đơn", true),
        new("audit", "risk_findings", "audit", 4, "id", "Kết quả phát hiện cảnh báo rủi ro và trạng thái xử lý của kế toán", true),

        // cflow (2 tables)
        new("cflow", "contracts", "cflow", 4, "id", "Danh mục hợp đồng kinh tế mua/bán/vay gắn với công nợ", true),
        new("cflow", "cash_forecasts", "cflow", 4, "id", "Kế hoạch và dự báo dòng tiền thu chi theo kỳ", true),

        // portal (2 tables)
        new("portal", "document_requests", "portal", 4, "id", "Yêu cầu khách hàng bổ sung hóa đơn, sao kê, hợp đồng còn thiếu", true),
        new("portal", "client_notes", "portal", 4, "id", "Trao đổi và giải trình nghiệp vụ gắn trực tiếp với từng chứng từ", true)
    ];

    internal static IReadOnlyList<MasterSyncStreamCatalogEntryDto> GetCanonicalStreamCatalog() =>
    [
        new("invoices", "etax", "etax", "invoices", "EINVOICE:VIEW", 3, "Hóa đơn điện tử Mua vào/Bán ra + Dòng hàng + Nhóm liên kết HĐ"),
        new("declarations", "etax", "etax", "tax_declarations", "ETAX:VIEW", 3, "Tờ khai thuế DVC/TĐT + Thông báo CQT + Phụ lục đính kèm"),
        new("payment_vouchers", "etax", "etax", "payment_vouchers", "GNT:VIEW", 3, "Giấy nộp tiền NSNN đầy đủ tài khoản & ngân hàng"),
        new("suppliers", "etax", "etax", "suppliers", "EINVOICE:VIEW", 3, "Danh mục Nhà cung cấp & trạng thái rủi ro MST"),
        new("sync_histories", "etax", "etax", "sync_histories", "EINVOICE:VIEW|ETAX:VIEW|GNT:VIEW", 3, "Lịch sử các đợt đồng bộ dữ liệu GDT/eTax")
    ];

    private static string? ResolveInitScriptPath(string fileName)
    {
        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "BuildingBlocks", "Architecture", "Sql", fileName),
            Path.Combine(Directory.GetCurrentDirectory(), "BuildingBlocks", "Architecture", "Sql", fileName),
            Path.Combine(Directory.GetCurrentDirectory(), "Server", "BuildingBlocks", "Architecture", "Sql", fileName)
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string ComputeSha256(string content) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content ?? string.Empty))).ToLowerInvariant();

    private sealed class SqlMigrationRow
    {
        public int Version { get; set; }
        public string ModuleId { get; set; } = "";
        public string MigrationName { get; set; } = "";
        public string PostgresSql { get; set; } = "";
        public string? Description { get; set; }
        public string Origin { get; set; } = "CODE_SEED";
    }

    private sealed class LiveSqlColumnInfo
    {
        public string SchemaName { get; set; } = "";
        public string TableName { get; set; } = "";
        public string ColumnName { get; set; } = "";
        public int ColumnId { get; set; }
        public string SqlTypeName { get; set; } = "";
        public short MaxLength { get; set; }
        public byte NumericPrecision { get; set; }
        public byte NumericScale { get; set; }
        public bool IsNullable { get; set; }
        public bool IsPrimaryKey { get; set; }
        public byte PkOrdinal { get; set; }
    }
}

/// <summary>
/// Bộ lưu trữ dự phòng trên RAM (dùng cho Unit Test độc lập hoặc khi chưa cấu hình SQL Server).
/// </summary>
public sealed class InMemoryMasterSchemaStore : IMasterSchemaStore
{
    private readonly ConcurrentDictionary<int, ClientSqlMigration> _migrations = new();
    private IReadOnlyList<IModuleDescriptor> _modules = Array.Empty<IModuleDescriptor>();
    private DateTime _lastSyncedAtUtc = DateTime.UtcNow;

    public string MasterDatabaseName => "IN_MEMORY_MASTER";
    public bool IsConnected => false;

    public Task InitializeAndSyncAsync(
        IReadOnlyList<IModuleDescriptor> codeModules,
        IReadOnlyList<ClientSqlMigration> codeMigrations,
        CancellationToken ct = default)
    {
        _modules = codeModules;
        foreach (var mig in codeMigrations)
        {
            _migrations[mig.Version] = mig;
        }
        _lastSyncedAtUtc = DateTime.UtcNow;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<ClientSqlMigration>> LoadActiveMigrationsAsync(CancellationToken ct = default)
    {
        IReadOnlyList<ClientSqlMigration> list = _migrations.Values.OrderBy(m => m.Version).ToList();
        return Task.FromResult(list);
    }

    public Task<ClientSqlMigration> RegisterCustomMigrationAsync(
        string moduleId,
        string name,
        string postgresSql,
        string? description,
        string actor,
        string origin = "ADMIN_SQL",
        CancellationToken ct = default)
    {
        int nextVer = _migrations.IsEmpty ? 1 : _migrations.Keys.Max() + 1;
        string finalName = Regex.IsMatch(name.Trim(), @"^\d{3}_") ? name.Trim() : $"{nextVer:D3}_{name.Trim()}";
        var created = new ClientSqlMigration(nextVer, moduleId.Trim().ToLowerInvariant(), finalName, postgresSql.Trim(), description, origin);
        _migrations[nextVer] = created;
        _lastSyncedAtUtc = DateTime.UtcNow;
        return Task.FromResult(created);
    }

    public Task<IReadOnlyList<ClientSqlMigration>> DetectAndPublishMasterDiffAsync(
        string actor = "MASTER_DIFF_SCANNER",
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ClientSqlMigration>>(Array.Empty<ClientSqlMigration>());

    public Task<MasterSchemaStatusDto> GetStatusAsync(
        int currentSchemaVersion,
        int currentRuleVersion,
        CancellationToken ct = default)
    {
        var tables = SqlMasterSchemaRepository.GetCanonicalTableCatalog();
        var streams = SqlMasterSchemaRepository.GetCanonicalStreamCatalog();
        return Task.FromResult(new MasterSchemaStatusDto(
            MasterDatabaseName: MasterDatabaseName,
            IsPersistenceConnected: false,
            CurrentDbSchemaVersion: currentSchemaVersion,
            CurrentRuleVersion: currentRuleVersion,
            TotalModules: _modules.Count,
            TotalMigrations: _migrations.Count,
            TotalTables: tables.Count,
            LastSyncedAtUtc: _lastSyncedAtUtc,
            Tables: tables,
            Streams: streams));
    }

    public Task RecordClientTelemetryAsync(
        string companyTaxCode,
        string actorKey,
        int clientSchemaVersion,
        long lastSequence,
        CancellationToken ct = default) => Task.CompletedTask;
}
