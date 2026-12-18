using AmisAssistant.Server.Modules.FdiEInvoice.Contracts;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace AmisAssistant.Server.Modules.FdiEInvoice.Endpoints;

[ApiController]
[Route("api/etax/companies/{taxCode}/client-sync")]
public sealed class ETaxClientSyncController : ControllerBase
{
    private readonly IETaxClientSyncRelay _relay;
    private readonly ETaxClientSyncService _syncService;
    private readonly AmisAssistant.Server.BuildingBlocks.Architecture.SystemArchitectureRegistry? _architectureRegistry;

    public ETaxClientSyncController(
        IETaxClientSyncRelay relay,
        ETaxClientSyncService syncService,
        AmisAssistant.Server.BuildingBlocks.Architecture.SystemArchitectureRegistry? architectureRegistry = null)
    {
        _relay = relay;
        _syncService = syncService;
        _architectureRegistry = architectureRegistry;
    }

    private HashSet<string> ResolveCallerAllowedStreams(string taxCode)
    {
        if (HttpContext.Items.TryGetValue(typeof(Workspace), out var wsObj) && wsObj is Workspace ws)
        {
            return ws.Companies.TryGetValue(taxCode, out var rights)
                ? ETaxClientSyncService.ResolveAllowedStreams(rights)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
        return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    [HttpGet("state")]
    public async Task<IActionResult> GetState(string taxCode, CancellationToken ct = default)
    {
        try
        {
            var norm = FdiSuiteService.TaxCode(taxCode);
            var allowed = ResolveCallerAllowedStreams(norm);
            if (allowed.Count == 0) return Forbid();
            return Ok(await _syncService.GetSyncStateAsync(norm, allowed, ct));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("bootstrap")]
    public async Task<IActionResult> Bootstrap(
        string taxCode,
        [FromQuery] string? streams = null,
        CancellationToken ct = default)
    {
        try
        {
            var norm = FdiSuiteService.TaxCode(taxCode);
            var allowed = ResolveCallerAllowedStreams(norm);
            if (allowed.Count == 0) return Forbid();

            var requested = string.IsNullOrWhiteSpace(streams)
                ? null
                : streams.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            var pkg = await _syncService.BuildBootstrapPackageAsync(norm, allowed, requested, ct);
            return Ok(pkg);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("manifest")]
    public async Task<IActionResult> GetPendingManifest(
        string taxCode,
        [FromQuery] long afterSequence = 0,
        CancellationToken ct = default)
    {
        try
        {
            var norm = FdiSuiteService.TaxCode(taxCode);
            var allowed = ResolveCallerAllowedStreams(norm);
            if (allowed.Count == 0) return Forbid();

            var items = (await _relay.GetPendingManifestAsync(norm, Math.Max(0, afterSequence), ct))
                .Where(x => allowed.Contains(x.StreamKey))
                .ToList();
            return Ok(new { taxCode = norm, latestSequence = _relay.GetLatestSequence(norm), items });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("packages/{sequenceNumber:long}")]
    public async Task<IActionResult> PullStagingPackage(
        string taxCode,
        long sequenceNumber,
        CancellationToken ct = default)
    {
        try
        {
            var norm = FdiSuiteService.TaxCode(taxCode);
            var allowed = ResolveCallerAllowedStreams(norm);
            if (allowed.Count == 0) return Forbid();

            var pkg = await _relay.PullStagingPackageAsync(norm, sequenceNumber, ct);
            if (pkg is null)
                return NotFound(new { message = "Gói dữ liệu tạm đã hết hạn; trình duyệt sẽ đồng bộ bù qua bootstrap." });

            if (!allowed.Contains(pkg.StreamKey))
                return Forbid();

            return Ok(pkg);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    public sealed record AckSyncRequest(long UpToSequenceNumber, int ClientSchemaVersion = 0);

    [HttpPost("ack")]
    public async Task<IActionResult> Acknowledge(
        string taxCode,
        [FromBody] AckSyncRequest request,
        CancellationToken ct = default)
    {
        try
        {
            var norm = FdiSuiteService.TaxCode(taxCode);
            var allowed = ResolveCallerAllowedStreams(norm);
            if (allowed.Count == 0) return Forbid();

            var actor = HttpContext.Items.TryGetValue("actor", out var a) && a is string s && !string.IsNullOrWhiteSpace(s)
                ? s : "browser";
            var recorded = await _relay.AcknowledgeClientAsync(norm, actor, request.UpToSequenceNumber, ct);
            if (_architectureRegistry != null && request.ClientSchemaVersion > 0)
            {
                await _architectureRegistry.RecordClientTelemetryAsync(norm, actor, request.ClientSchemaVersion, request.UpToSequenceNumber, ct);
            }
            return Ok(new { purged = recorded, upToSequenceNumber = request.UpToSequenceNumber });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }
}
