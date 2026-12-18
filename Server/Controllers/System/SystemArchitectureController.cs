using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;

namespace AmisAssistant.Server.BuildingBlocks.Architecture;

[ApiController]
[Route("api/system/architecture")]
public sealed class SystemArchitectureController : ControllerBase
{
    private readonly SystemArchitectureRegistry _registry;
    private readonly IHubContext<SystemArchitectureHub> _hub;

    public SystemArchitectureController(
        SystemArchitectureRegistry registry,
        IHubContext<SystemArchitectureHub> hub)
    {
        _registry = registry;
        _hub = hub;
    }

    [HttpGet("manifest")]
    public ActionResult<SystemManifestDto> GetManifest() => Ok(_registry.GetManifest());

    [HttpGet("client-migrations")]
    public ActionResult<IReadOnlyList<ClientSqlMigration>> GetClientMigrations([FromQuery] int fromVersion = 0) =>
        Ok(_registry.GetMigrationsAfter(Math.Max(0, fromVersion)));

    [HttpGet("master-status")]
    public async Task<ActionResult<MasterSchemaStatusDto>> GetMasterStatus(CancellationToken ct) =>
        Ok(await _registry.GetMasterStatusAsync(ct));

    /// <summary>
    /// Quét ngay cấu trúc DB Master (HUNG_DB4) để tự động sinh Migration PostgreSQL cho bảng/cột mới
    /// và đẩy thông báo trực tuyến tới mọi trình duyệt máy khách. (Chỉ OWNER)
    /// </summary>
    [HttpPost("sync-master")]
    public async Task<ActionResult<object>> SyncMasterDatabase(CancellationToken ct)
    {
        string actor = HttpContext.Items["actor"]?.ToString() ?? "OWNER";
        var (changed, prevVer, curVer, diffs) = await _registry.SyncWithMasterDatabaseAsync(actor, ct);
        var manifest = _registry.GetManifest();
        if (changed)
        {
            await _hub.Clients.All.SendAsync("ArchitectureUpdated", manifest, ct);
        }

        return Ok(new
        {
            changed,
            previousVersion = prevVer,
            currentVersion = curVer,
            generatedMigrations = diffs,
            manifest
        });
    }

    /// <summary>
    /// Đăng ký kịch bản nâng cấp PostgreSQL mới trực tiếp vào DB Master (HUNG_DB4) và phát hành tới toàn bộ Client. (Chỉ OWNER)
    /// </summary>
    [HttpPost("migrations")]
    public async Task<ActionResult<object>> RegisterMigration(
        [FromBody] RegisterClientMigrationRequest request,
        CancellationToken ct)
    {
        string actor = HttpContext.Items["actor"]?.ToString() ?? "OWNER";
        var migration = await _registry.RegisterCustomMigrationAsync(request, actor, ct);
        var manifest = _registry.GetManifest();
        await _hub.Clients.All.SendAsync("ArchitectureUpdated", manifest, ct);
        return Ok(new
        {
            migration,
            manifest
        });
    }

    [HttpPost("notify-rule-updated")]
    public async Task<ActionResult<SystemManifestDto>> NotifyRuleUpdated(CancellationToken ct)
    {
        _registry.BumpRuleVersion();
        var manifest = _registry.GetManifest();
        await _hub.Clients.All.SendAsync("ArchitectureUpdated", manifest, ct);
        return Ok(manifest);
    }
}
