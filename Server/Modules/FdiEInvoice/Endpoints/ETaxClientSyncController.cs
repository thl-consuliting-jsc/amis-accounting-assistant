using AmisAssistant.Server.Modules.FdiEInvoice.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace AmisAssistant.Server.Modules.FdiEInvoice.Endpoints;

[ApiController]
[Route("api/etax/companies/{taxCode}/client-sync")]
public sealed class ETaxClientSyncController : ControllerBase
{
    private readonly IETaxClientSyncRelay _relay;

    public ETaxClientSyncController(IETaxClientSyncRelay relay)
    {
        _relay = relay;
    }

    [HttpGet("manifest")]
    public async Task<IActionResult> GetPendingManifest(
        string taxCode,
        [FromQuery] long afterSequence = 0,
        CancellationToken ct = default)
    {
        var items = await _relay.GetPendingManifestAsync(taxCode, Math.Max(0, afterSequence), ct);
        return Ok(new { taxCode = FdiSuiteService.TaxCode(taxCode), items });
    }

    [HttpGet("packages/{sequenceNumber:long}")]
    public async Task<IActionResult> PullStagingPackage(
        string taxCode,
        long sequenceNumber,
        CancellationToken ct = default)
    {
        var pkg = await _relay.PullStagingPackageAsync(taxCode, sequenceNumber, ct);
        return pkg is not null
            ? Ok(pkg)
            : NotFound(new { message = "Gói dữ liệu tạm đã được dọn hoặc chuyển sang Google Drive." });
    }

    public sealed record AckSyncRequest(long UpToSequenceNumber);

    [HttpPost("ack")]
    public async Task<IActionResult> Acknowledge(
        string taxCode,
        [FromBody] AckSyncRequest request,
        CancellationToken ct = default)
    {
        var purged = await _relay.AcknowledgeAndPurgeStagingAsync(taxCode, request.UpToSequenceNumber, ct);
        return Ok(new { purged, upToSequenceNumber = request.UpToSequenceNumber });
    }
}
