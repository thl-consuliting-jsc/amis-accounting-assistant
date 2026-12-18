using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AmisAssistant.Server.BuildingBlocks.Architecture;

public sealed class SystemArchitectureRegistry
{
    private readonly IReadOnlyList<IModuleDescriptor> _modules;
    private readonly IReadOnlyList<ClientSqlMigration> _codeMigrations;
    private readonly IMasterSchemaStore _masterStore;
    private readonly string _appVersion;
    private volatile IReadOnlyList<ClientSqlMigration> _activeMigrations;
    private int _ruleVersion;

    public SystemArchitectureRegistry(
        IEnumerable<IModuleDescriptor> modules,
        IEnumerable<IClientMigrationProvider> migrationProviders,
        IConfiguration configuration,
        IMasterSchemaStore? masterStore = null)
    {
        _modules = modules
            .GroupBy(m => m.ModuleId, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.Last())
            .OrderBy(m => m.ModuleId, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _codeMigrations = migrationProviders
            .SelectMany(p => p.GetMigrations())
            .GroupBy(m => m.Version)
            .Select(g => g.Last())
            .OrderBy(m => m.Version)
            .ToList();

        _activeMigrations = _codeMigrations;
        _masterStore = masterStore ?? new InMemoryMasterSchemaStore();

        _appVersion = configuration["Architecture:AppVersion"]?.Trim() is { Length: > 0 } configured
            ? configured
            : typeof(SystemArchitectureRegistry).Assembly.GetName().Version?.ToString(3) ?? "2.0.0";

        _ruleVersion = int.TryParse(configuration["Architecture:RuleVersion"], out var rv) && rv > 0 ? rv : 1;
    }

    public int CurrentDbSchemaVersion
    {
        get
        {
            var current = _activeMigrations;
            return current.Count == 0 ? 1 : current[^1].Version;
        }
    }

    public int CurrentRuleVersion => Volatile.Read(ref _ruleVersion);

    public string MasterDatabaseName => _masterStore.MasterDatabaseName;

    public IReadOnlyList<IModuleDescriptor> RegisteredModules => _modules;
    public IReadOnlyList<ClientSqlMigration> CodeMigrations => _codeMigrations;

    public SystemManifestDto GetManifest()
    {
        int schemaVer = CurrentDbSchemaVersion;
        return new SystemManifestDto(
            AppVersion: _appVersion,
            DbSchemaVersion: schemaVer,
            RuleVersion: CurrentRuleVersion,
            ServerTimeUtc: DateTime.UtcNow,
            Modules: _modules.Select(m =>
            {
                int moduleMaxVer = _activeMigrations
                    .Where(x => x.ModuleId.Equals(m.ModuleId, StringComparison.OrdinalIgnoreCase))
                    .Select(x => x.Version)
                    .DefaultIfEmpty(m.RequiredClientSchemaVersion)
                    .Max();
                return new ModuleSummaryDto(
                    m.ModuleId,
                    m.DisplayName,
                    m.Version,
                    Math.Max(m.RequiredClientSchemaVersion, moduleMaxVer),
                    m.Capabilities);
            }).ToList(),
            MasterDatabase: _masterStore.MasterDatabaseName);
    }

    public IReadOnlyList<ClientSqlMigration> GetMigrationsAfter(int fromVersion) =>
        _activeMigrations.Where(m => m.Version > fromVersion).OrderBy(m => m.Version).ToList();

    public async Task InitializeMasterAsync(CancellationToken ct = default)
    {
        await _masterStore.InitializeAndSyncAsync(_modules, _codeMigrations, ct);
        await ReloadFromStoreInternalAsync(ct);
    }

    public async Task<(bool Changed, int PreviousVersion, int CurrentVersion, IReadOnlyList<ClientSqlMigration> GeneratedDiffs)>
        SyncWithMasterDatabaseAsync(string actor = "MASTER_DIFF_SCANNER", CancellationToken ct = default)
    {
        int prevVersion = CurrentDbSchemaVersion;
        if (!_masterStore.IsConnected)
        {
            await _masterStore.InitializeAndSyncAsync(_modules, _codeMigrations, ct);
        }
        var diffs = await _masterStore.DetectAndPublishMasterDiffAsync(actor, ct);
        await ReloadFromStoreInternalAsync(ct);
        int curVersion = CurrentDbSchemaVersion;
        return (curVersion != prevVersion || diffs.Count > 0, prevVersion, curVersion, diffs);
    }

    public async Task<ClientSqlMigration> RegisterCustomMigrationAsync(
        RegisterClientMigrationRequest request,
        string actor,
        CancellationToken ct = default)
    {
        var created = await _masterStore.RegisterCustomMigrationAsync(
            request.ModuleId,
            request.Name,
            request.PostgresSql,
            request.Description,
            actor,
            origin: "ADMIN_API",
            ct: ct);
        await ReloadFromStoreInternalAsync(ct);
        return created;
    }

    public Task<MasterSchemaStatusDto> GetMasterStatusAsync(CancellationToken ct = default) =>
        _masterStore.GetStatusAsync(CurrentDbSchemaVersion, CurrentRuleVersion, ct);

    public Task RecordClientTelemetryAsync(
        string companyTaxCode,
        string actorKey,
        int clientSchemaVersion,
        long lastSequence,
        CancellationToken ct = default) =>
        _masterStore.RecordClientTelemetryAsync(companyTaxCode, actorKey, clientSchemaVersion, lastSequence, ct);

    public int BumpRuleVersion() => Interlocked.Increment(ref _ruleVersion);

    private async Task ReloadFromStoreInternalAsync(CancellationToken ct)
    {
        var dbMigrations = await _masterStore.LoadActiveMigrationsAsync(ct);
        if (dbMigrations.Count == 0)
            return;

        var merged = new Dictionary<int, ClientSqlMigration>();
        foreach (var m in _codeMigrations)
            merged[m.Version] = m;
        foreach (var m in dbMigrations)
            merged[m.Version] = m;

        _activeMigrations = merged.Values.OrderBy(m => m.Version).ToList();
    }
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

/// <summary>
/// Dịch vụ nền tự động khởi tạo HUNG_DB4 (main server) khi khởi động và định kỳ theo dõi
/// thay đổi bảng/cột trên HUNG_DB4 để phát tín hiệu nâng cấp trực tuyến xuống mọi trình duyệt PGlite.
/// </summary>
public sealed class MasterSchemaSyncBackgroundService : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(25);
    private readonly SystemArchitectureRegistry _registry;
    private readonly IHubContext<SystemArchitectureHub> _hub;
    private readonly ILogger<MasterSchemaSyncBackgroundService> _logger;

    public MasterSchemaSyncBackgroundService(
        SystemArchitectureRegistry registry,
        IHubContext<SystemArchitectureHub> hub,
        ILogger<MasterSchemaSyncBackgroundService> logger)
    {
        _registry = registry;
        _hub = hub;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await _registry.InitializeMasterAsync(stoppingToken);
            _logger.LogInformation(
                "Đã đồng bộ Master Schema DB ({MasterDb}) ở phiên bản cấu trúc v{Ver}.",
                _registry.MasterDatabaseName,
                _registry.CurrentDbSchemaVersion);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Khởi tạo Master Schema DB gặp lỗi tạm thời; tiếp tục chạy với bản dự phòng.");
        }

        using var timer = new PeriodicTimer(PollInterval);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken))
                    break;

                var (changed, prevVer, curVer, _) = await _registry.SyncWithMasterDatabaseAsync("BACKGROUND_WATCHER", stoppingToken);
                if (changed && curVer > prevVer)
                {
                    var manifest = _registry.GetManifest();
                    await _hub.Clients.All.SendAsync("ArchitectureUpdated", manifest, stoppingToken);
                    _logger.LogInformation(
                        "Phát tín hiệu nâng cấp PGlite trực tuyến từ HUNG_DB4: v{Prev} -> v{Cur}.",
                        prevVer, curVer);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Bỏ qua chu kỳ quét HUNG_DB4 do lỗi kết nối tạm thời.");
            }
        }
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

        // Đăng ký đầy đủ các phân hệ mở rộng chuẩn ADR-001 (core, bank, amis, audit, cflow, portal; etax đăng ký tại ETaxModule)
        services.AddSingleton<CorePlatformModuleDescriptor>();
        services.AddSingleton<IModuleDescriptor>(sp => sp.GetRequiredService<CorePlatformModuleDescriptor>());
        services.AddSingleton<IClientMigrationProvider>(sp => sp.GetRequiredService<CorePlatformModuleDescriptor>());

        services.AddSingleton<IModuleDescriptor, BankModuleDescriptor>();
        services.AddSingleton<IModuleDescriptor, AmisModuleDescriptor>();
        services.AddSingleton<IModuleDescriptor, AuditModuleDescriptor>();
        services.AddSingleton<IModuleDescriptor, CashflowModuleDescriptor>();
        services.AddSingleton<IModuleDescriptor, PortalModuleDescriptor>();

        services.AddSingleton<IMasterSchemaStore, SqlMasterSchemaRepository>();
        services.AddSingleton<SystemArchitectureRegistry>();
        services.AddHostedService<MasterSchemaSyncBackgroundService>();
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
