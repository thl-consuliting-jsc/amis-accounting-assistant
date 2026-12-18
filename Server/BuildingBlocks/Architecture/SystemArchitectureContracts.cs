namespace AmisAssistant.Server.BuildingBlocks.Architecture;

/// <summary>
/// Bản khai báo chuẩn cho mỗi phân hệ nghiệp vụ độc lập (core, etax, bank, amis, audit, cflow, portal).
/// Khi thêm phân hệ kế toán mới, đăng ký 1 IModuleDescriptor vào DI.
/// </summary>
public interface IModuleDescriptor
{
    string ModuleId { get; }
    string DisplayName { get; }
    string Version { get; }
    int RequiredClientSchemaVersion { get; }
    IReadOnlyList<string> Capabilities { get; }
}

/// <summary>
/// Kịch bản nâng cấp PostgreSQL cho PGlite (OPFS/IndexedDB ổ C:) tại trình duyệt máy khách.
/// </summary>
public sealed record ClientSqlMigration(
    int Version,
    string ModuleId,
    string Name,
    string PostgresSql,
    string? Description = null,
    string Origin = "CODE_SEED");

/// <summary>
/// Mỗi phân hệ tự cung cấp kịch bản nâng cấp bảng PGlite của riêng phân hệ đó.
/// </summary>
public interface IClientMigrationProvider
{
    string ModuleId { get; }
    IReadOnlyList<ClientSqlMigration> GetMigrations();
}

public sealed record ModuleSummaryDto(
    string ModuleId,
    string DisplayName,
    string Version,
    int RequiredClientSchemaVersion,
    IReadOnlyList<string> Capabilities);

/// <summary>
/// Hợp đồng phiên bản kiến trúc giữa Server Master DB (main) và Trình duyệt máy khách.
/// </summary>
public sealed record SystemManifestDto(
    string AppVersion,
    int DbSchemaVersion,
    int RuleVersion,
    DateTime ServerTimeUtc,
    IReadOnlyList<ModuleSummaryDto> Modules,
    string MasterDatabase = "HUNG_DB4");

public sealed record MasterTableCatalogEntryDto(
    string SchemaName,
    string TableName,
    string ModuleId,
    int IntroducedInVersion,
    string PrimaryKeyColumns,
    string Purpose,
    bool IsExtensible);

public sealed record MasterSyncStreamCatalogEntryDto(
    string StreamKey,
    string ModuleId,
    string TargetSchema,
    string TargetTable,
    string RequiredPermission,
    int MinSchemaVersion,
    string Description);

public sealed record MasterSchemaStatusDto(
    string MasterDatabaseName,
    bool IsPersistenceConnected,
    int CurrentDbSchemaVersion,
    int CurrentRuleVersion,
    int TotalModules,
    int TotalMigrations,
    int TotalTables,
    DateTime LastSyncedAtUtc,
    IReadOnlyList<MasterTableCatalogEntryDto> Tables,
    IReadOnlyList<MasterSyncStreamCatalogEntryDto> Streams);

public sealed record RegisterClientMigrationRequest(
    string ModuleId,
    string Name,
    string PostgresSql,
    string? Description = null);

public interface IMasterSchemaStore
{
    string MasterDatabaseName { get; }
    bool IsConnected { get; }

    Task InitializeAndSyncAsync(
        IReadOnlyList<IModuleDescriptor> codeModules,
        IReadOnlyList<ClientSqlMigration> codeMigrations,
        CancellationToken ct = default);

    Task<IReadOnlyList<ClientSqlMigration>> LoadActiveMigrationsAsync(CancellationToken ct = default);

    Task<ClientSqlMigration> RegisterCustomMigrationAsync(
        string moduleId,
        string name,
        string postgresSql,
        string? description,
        string actor,
        string origin = "ADMIN_SQL",
        CancellationToken ct = default);

    Task<IReadOnlyList<ClientSqlMigration>> DetectAndPublishMasterDiffAsync(
        string actor = "MASTER_DIFF_SCANNER",
        CancellationToken ct = default);

    Task<MasterSchemaStatusDto> GetStatusAsync(
        int currentSchemaVersion,
        int currentRuleVersion,
        CancellationToken ct = default);

    Task RecordClientTelemetryAsync(
        string companyTaxCode,
        string actorKey,
        int clientSchemaVersion,
        long lastSequence,
        CancellationToken ct = default);
}
