using Microsoft.AspNetCore.SignalR;

namespace AmisAssistant.Server.BuildingBlocks.Architecture;

public sealed class SystemArchitectureRegistry
{
    private readonly IReadOnlyList<IModuleDescriptor> _modules;
    private readonly IReadOnlyList<ClientSqlMigration> _migrations;
    private readonly string _appVersion;
    private int _ruleVersion;

    public SystemArchitectureRegistry(
        IEnumerable<IModuleDescriptor> modules,
        IEnumerable<IClientMigrationProvider> migrationProviders,
        IConfiguration configuration)
    {
        _modules = modules.OrderBy(m => m.ModuleId, StringComparer.OrdinalIgnoreCase).ToList();
        _migrations = migrationProviders
            .SelectMany(p => p.GetMigrations())
            .OrderBy(m => m.Version)
            .ToList();

        _appVersion = configuration["Architecture:AppVersion"]?.Trim() is { Length: > 0 } configured
            ? configured
            : typeof(SystemArchitectureRegistry).Assembly.GetName().Version?.ToString(3) ?? "2.0.0";

        _ruleVersion = int.TryParse(configuration["Architecture:RuleVersion"], out var rv) && rv > 0 ? rv : 1;
    }

    public int CurrentDbSchemaVersion => _migrations.Count == 0 ? 1 : _migrations[^1].Version;

    public int CurrentRuleVersion => Volatile.Read(ref _ruleVersion);

    public SystemManifestDto GetManifest() => new(
        AppVersion: _appVersion,
        DbSchemaVersion: CurrentDbSchemaVersion,
        RuleVersion: CurrentRuleVersion,
        ServerTimeUtc: DateTime.UtcNow,
        Modules: _modules.Select(m => new ModuleSummaryDto(
            m.ModuleId,
            m.DisplayName,
            m.Version,
            m.RequiredClientSchemaVersion,
            m.Capabilities)).ToList());

    public IReadOnlyList<ClientSqlMigration> GetMigrationsAfter(int fromVersion) =>
        _migrations.Where(m => m.Version > fromVersion).OrderBy(m => m.Version).ToList();

    public int BumpRuleVersion() => Interlocked.Increment(ref _ruleVersion);
}

public sealed class SystemArchitectureHub : Hub
{
    private readonly SystemArchitectureRegistry _registry;

    public SystemArchitectureHub(SystemArchitectureRegistry registry)
    {
        _registry = registry;
    }

    public override async Task OnConnectedAsync()
    {
        await Clients.Caller.SendAsync("ArchitectureManifest", _registry.GetManifest());
        await base.OnConnectedAsync();
    }
}

public static class SystemArchitectureExtensions
{
    public const string HeaderAppVersion = "X-App-Version";
    public const string HeaderSchemaVersion = "X-Schema-Version";
    public const string HeaderRuleVersion = "X-Rule-Version";

    public static IServiceCollection AddSystemArchitectureBuildingBlocks(this IServiceCollection services)
    {
        services.AddSignalR();
        services.AddSingleton<SystemArchitectureRegistry>();
        return services;
    }

    public static IApplicationBuilder UseSystemVersionHeaders(this IApplicationBuilder app)
    {
        return app.Use(async (context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                var registry = context.RequestServices.GetService<SystemArchitectureRegistry>();
                if (registry != null)
                {
                    context.Response.Headers[HeaderAppVersion] = registry.GetManifest().AppVersion;
                    context.Response.Headers[HeaderSchemaVersion] = registry.CurrentDbSchemaVersion.ToString();
                    context.Response.Headers[HeaderRuleVersion] = registry.CurrentRuleVersion.ToString();
                    context.Response.Headers["Access-Control-Expose-Headers"] =
                        $"{HeaderAppVersion}, {HeaderSchemaVersion}, {HeaderRuleVersion}";
                }
                return Task.CompletedTask;
            });
            await next();
        });
    }
}
