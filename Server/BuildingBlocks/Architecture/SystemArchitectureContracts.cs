namespace AmisAssistant.Server.BuildingBlocks.Architecture;

/// <summary>
/// Bản khai báo chuẩn cho mỗi phân hệ nghiệp vụ độc lập (etax, bank, amis, audit...).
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
/// Kịch bản nâng cấp PostgreSQL cho PGlite (OPFS) tại trình duyệt máy khách.
/// </summary>
public sealed record ClientSqlMigration(
    int Version,
    string ModuleId,
    string Name,
    string PostgresSql);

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
/// Hợp đồng phiên bản kiến trúc giữa Server và Trình duyệt máy khách.
/// </summary>
public sealed record SystemManifestDto(
    string AppVersion,
    int DbSchemaVersion,
    int RuleVersion,
    DateTime ServerTimeUtc,
    IReadOnlyList<ModuleSummaryDto> Modules);
