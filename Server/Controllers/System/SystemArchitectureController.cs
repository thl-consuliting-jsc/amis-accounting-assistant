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

    [HttpPost("notify-rule-updated")]
    public async Task<ActionResult<SystemManifestDto>> NotifyRuleUpdated()
    {
        _registry.BumpRuleVersion();
        var manifest = _registry.GetManifest();
        await _hub.Clients.All.SendAsync("ArchitectureUpdated", manifest);
        return Ok(manifest);
    }
}
