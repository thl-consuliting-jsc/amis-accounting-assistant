using System.Collections.Concurrent;
using System.Threading.Channels;

namespace AmisAssistant.Server.Modules.FdiEInvoice;

public sealed record FdiSyncJobStatus(
    Guid Id, string CompanyTaxCode, string Status, DateTime CreatedAt,
    DateTime? StartedAt = null, DateTime? FinishedAt = null,
    int Fetched = 0, int Inserted = 0, int Updated = 0,
    string[]? Warnings = null, string? Error = null);

public sealed class FdiSyncJobService : BackgroundService
{
    private readonly Channel<(Guid Id, string TaxCode, FdiSyncRequest Request)> _queue =
        Channel.CreateUnbounded<(Guid, string, FdiSyncRequest)>();
    private readonly ConcurrentDictionary<Guid, FdiSyncJobStatus> _jobs = new();
    private readonly ConcurrentDictionary<string, Guid> _latest = new(StringComparer.OrdinalIgnoreCase);
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<FdiSyncJobService> _logger;

    public FdiSyncJobService(IServiceScopeFactory scopeFactory, ILogger<FdiSyncJobService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public FdiSyncJobStatus Enqueue(string taxCode, FdiSyncRequest request)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        FdiSuiteService.Type(request.Type, true);
        if (string.IsNullOrWhiteSpace(request.Token)) throw new ArgumentException("Thiếu token GDT.");
        if (request.From.Date > request.To.Date || request.To.Date > DateTime.Today)
            throw new ArgumentException("Khoảng đồng bộ không hợp lệ.");

        var id = Guid.NewGuid();
        var status = new FdiSyncJobStatus(id, taxCode, "PENDING", DateTime.UtcNow);
        _jobs[id] = status;
        _latest[taxCode] = id;
        if (!_queue.Writer.TryWrite((id, taxCode, request)))
            throw new InvalidOperationException("Không tạo được tác vụ đồng bộ FDI.");
        return status;
    }

    public FdiSyncJobStatus? Get(string taxCode, Guid id)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        return _jobs.TryGetValue(id, out var job) &&
            job.CompanyTaxCode.Equals(taxCode, StringComparison.OrdinalIgnoreCase) ? job : null;
    }

    public FdiSyncJobStatus? Latest(string taxCode)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        return _latest.TryGetValue(taxCode, out var id) ? Get(taxCode, id) : null;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var (id, taxCode, request) in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            if (!_jobs.TryGetValue(id, out var current)) continue;
            _jobs[id] = current with { Status = "RUNNING", StartedAt = DateTime.UtcNow };
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var suite = scope.ServiceProvider.GetRequiredService<FdiSuiteService>();
                var (fetched, inserted, updated, warnings) = await suite.SyncAsync(taxCode, request);
                _jobs[id] = _jobs[id] with
                {
                    Status = warnings.Any(x => !x.StartsWith("OK ", StringComparison.OrdinalIgnoreCase))
                        ? "PARTIAL" : "COMPLETED",
                    FinishedAt = DateTime.UtcNow, Fetched = fetched,
                    Inserted = inserted, Updated = updated, Warnings = warnings.ToArray()
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "FDI sync job {JobId} failed for {TaxCode}", id, taxCode);
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var suite = scope.ServiceProvider.GetRequiredService<FdiSuiteService>();
                    await suite.RecordSyncFailureAsync(taxCode, request, ex.Message);
                }
                catch (Exception historyError)
                {
                    _logger.LogWarning(historyError, "Could not record failed FDI sync job {JobId}", id);
                }
                _jobs[id] = _jobs[id] with
                {
                    Status = "FAILED", FinishedAt = DateTime.UtcNow, Error = ex.Message
                };
            }
        }
    }
}
