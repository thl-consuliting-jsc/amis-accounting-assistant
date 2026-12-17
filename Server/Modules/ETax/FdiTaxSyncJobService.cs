using System.Collections.Concurrent;
using System.Threading.Channels;
using FdiEInvoice.Core.Models;

namespace AmisAssistant.Server.Modules.FdiEInvoice;

public sealed record FdiTaxSyncJobStatus(
    Guid Id,
    string CompanyTaxCode,
    string DocumentType,
    string Status,
    DateTime CreatedAt,
    DateTime? StartedAt = null,
    DateTime? FinishedAt = null,
    int TotalItems = 0,
    int ProcessedItems = 0,
    int Fetched = 0,
    int Inserted = 0,
    int Updated = 0,
    string ProgressMessage = "",
    string[]? Warnings = null,
    string? Error = null);

public sealed class FdiTaxSyncJobService : BackgroundService
{
    private readonly Channel<(Guid Id, string TaxCode, FdiTaxSyncRequest Request)> _queue =
        Channel.CreateUnbounded<(Guid, string, FdiTaxSyncRequest)>();
    private readonly ConcurrentDictionary<Guid, FdiTaxSyncJobStatus> _jobs = new();
    private readonly ConcurrentDictionary<string, Guid> _latest = new(StringComparer.OrdinalIgnoreCase);
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<FdiTaxSyncJobService> _logger;

    public FdiTaxSyncJobService(IServiceScopeFactory scopeFactory, ILogger<FdiTaxSyncJobService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public FdiTaxSyncJobStatus Enqueue(string taxCode, FdiTaxSyncRequest request)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        string docType = TaxSyncDocumentTypeConstants.Normalize(request.DocumentType);
        if (request.From.Date > request.To.Date || request.To.Date > DateTime.Today)
            throw new ArgumentException("Khoảng ngày đồng bộ không hợp lệ.");

        var id = Guid.NewGuid();
        var status = new FdiTaxSyncJobStatus(id, taxCode, docType, "PENDING", DateTime.UtcNow);
        _jobs[id] = status;
        _latest[taxCode] = id;
        if (!_queue.Writer.TryWrite((id, taxCode, request)))
            throw new InvalidOperationException("Không tạo được tác vụ đồng bộ thuế điện tử.");
        return status;
    }

    public FdiTaxSyncJobStatus? Get(string taxCode, Guid id)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        return _jobs.TryGetValue(id, out var job) &&
               job.CompanyTaxCode.Equals(taxCode, StringComparison.OrdinalIgnoreCase)
            ? job
            : null;
    }

    public FdiTaxSyncJobStatus? Latest(string taxCode)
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
                var suite = scope.ServiceProvider.GetRequiredService<FdiTaxSuiteService>();

                var result = await suite.SyncAsync(taxCode, request, info =>
                {
                    if (_jobs.TryGetValue(id, out var cur))
                    {
                        _jobs[id] = cur with
                        {
                            TotalItems = Math.Max(cur.TotalItems, info.TotalItems),
                            ProcessedItems = Math.Max(cur.ProcessedItems, info.ProcessedItems),
                            ProgressMessage = info.Message
                        };
                    }
                }, stoppingToken);

                string status = result.Success
                    ? (result.Warnings.Count > 0 ? "PARTIAL" : "COMPLETED")
                    : "FAILED";

                _jobs[id] = _jobs[id] with
                {
                    Status = status,
                    FinishedAt = DateTime.UtcNow,
                    Fetched = result.Fetched,
                    Inserted = result.Inserted,
                    Updated = result.Updated,
                    Warnings = result.Warnings.ToArray(),
                    Error = result.ErrorMessage
                };
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "FDI tax sync job {JobId} failed for {TaxCode}", id, taxCode);
                _jobs[id] = _jobs[id] with
                {
                    Status = "FAILED",
                    FinishedAt = DateTime.UtcNow,
                    Error = ex.Message
                };
            }
        }
    }
}
