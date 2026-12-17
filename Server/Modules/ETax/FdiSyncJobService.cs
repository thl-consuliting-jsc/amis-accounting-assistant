using System.Collections.Concurrent;
using System.Threading.Channels;

namespace AmisAssistant.Server.Modules.FdiEInvoice;

public sealed record FdiSyncJobStatus(
    Guid Id, string CompanyTaxCode, string Status, DateTime CreatedAt,
    DateTime? StartedAt = null, DateTime? FinishedAt = null,
    int Fetched = 0, int Inserted = 0, int Updated = 0,
    string[]? Warnings = null, string? Error = null);

public sealed record FdiBatchSyncRequest(
    List<string> TaxCodes,
    FdiSyncRequest Template,
    int Parallelism = 3);

public sealed record FdiBatchSyncItemStatus(
    string TaxCode,
    string CompanyName,
    string Status,
    int Fetched = 0,
    int Inserted = 0,
    int Updated = 0,
    string? Message = null,
    string[]? Warnings = null);

public sealed record FdiBatchSyncStatus(
    Guid Id,
    string Status,
    int Parallelism,
    DateTime CreatedAt,
    DateTime? FinishedAt,
    List<FdiBatchSyncItemStatus> Items);

public sealed class FdiSyncJobService : BackgroundService
{
    private readonly Channel<(Guid Id, string TaxCode, FdiSyncRequest Request)> _queue =
        Channel.CreateUnbounded<(Guid, string, FdiSyncRequest)>();
    private readonly ConcurrentDictionary<Guid, FdiSyncJobStatus> _jobs = new();
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _jobTokens = new();
    private readonly ConcurrentDictionary<string, Guid> _latest = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<Guid, FdiBatchSyncStatus> _batches = new();
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _batchTokens = new();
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
        request.ResolveSelection();
        if (string.IsNullOrWhiteSpace(request.Token)) throw new ArgumentException("Thiếu token GDT.");
        if (request.From.Date > request.To.Date || request.To.Date > DateTime.Today)
            throw new ArgumentException("Khoảng đồng bộ không hợp lệ.");

        var id = Guid.NewGuid();
        var status = new FdiSyncJobStatus(id, taxCode, "PENDING", DateTime.UtcNow);
        _jobs[id] = status;
        _jobTokens[id] = new CancellationTokenSource();
        _latest[taxCode] = id;
        if (!_queue.Writer.TryWrite((id, taxCode, request)))
            throw new InvalidOperationException("Không tạo được tác vụ đồng bộ FDI.");
        return status;
    }

    public bool Cancel(Guid id)
    {
        if (_jobTokens.TryGetValue(id, out var cts))
        {
            cts.Cancel();
            if (_jobs.TryGetValue(id, out var current) && current.Status is "PENDING" or "RUNNING")
            {
                _jobs[id] = current with { Status = "CANCELLED", FinishedAt = DateTime.UtcNow, Error = "Đã dừng theo yêu cầu người dùng." };
            }
            return true;
        }
        return false;
    }

    public async Task<FdiBatchSyncStatus> EnqueueBatchAsync(FdiBatchSyncRequest request)
    {
        if (request.TaxCodes == null || request.TaxCodes.Count == 0)
            throw new ArgumentException("Vui lòng chọn ít nhất 1 doanh nghiệp để đồng bộ.");
        if (request.Template.From.Date > request.Template.To.Date || request.Template.To.Date > DateTime.Today)
            throw new ArgumentException("Khoảng đồng bộ không hợp lệ.");

        var normalized = request.TaxCodes
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(FdiSuiteService.TaxCode)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        using var scope = _scopeFactory.CreateScope();
        var suite = scope.ServiceProvider.GetRequiredService<FdiSuiteService>();
        var companies = (await suite.CompaniesAsync()).ToDictionary(x => x.TaxCode, StringComparer.OrdinalIgnoreCase);

        int parallelism = Math.Clamp(request.Parallelism, 1, 8);
        var batchId = Guid.NewGuid();
        var items = normalized.Select(mst =>
        {
            companies.TryGetValue(mst, out var comp);
            return new FdiBatchSyncItemStatus(
                mst,
                comp?.CompanyName ?? $"MST {mst}",
                "PENDING");
        }).ToList();

        var batch = new FdiBatchSyncStatus(batchId, "RUNNING", parallelism, DateTime.UtcNow, null, items);
        _batches[batchId] = batch;
        var cts = new CancellationTokenSource();
        _batchTokens[batchId] = cts;

        _ = Task.Run(() => RunBatchAsync(batchId, normalized, request.Template, parallelism, cts.Token));
        return batch;
    }

    public FdiBatchSyncStatus? GetBatch(Guid batchId) =>
        _batches.TryGetValue(batchId, out var b) ? b : null;

    public bool CancelBatch(Guid batchId)
    {
        if (_batchTokens.TryGetValue(batchId, out var cts))
        {
            cts.Cancel();
            if (_batches.TryGetValue(batchId, out var b))
            {
                var updated = b.Items.Select(i => i.Status is "PENDING" or "RUNNING"
                    ? i with { Status = "CANCELLED", Message = "Đã hủy theo yêu cầu." }
                    : i).ToList();
                _batches[batchId] = b with { Status = "CANCELLED", FinishedAt = DateTime.UtcNow, Items = updated };
            }
            return true;
        }
        return false;
    }

    private async Task RunBatchAsync(Guid batchId, List<string> taxCodes, FdiSyncRequest template, int parallelism, CancellationToken ct)
    {
        using var sem = new SemaphoreSlim(parallelism, parallelism);
        var tasks = taxCodes.Select(async mst =>
        {
            await sem.WaitAsync(ct);
            try
            {
                if (ct.IsCancellationRequested)
                {
                    UpdateBatchItem(batchId, mst, i => i with { Status = "CANCELLED", Message = "Đã hủy." });
                    return;
                }

                UpdateBatchItem(batchId, mst, i => i with { Status = "RUNNING", Message = "Đang đồng bộ..." });
                using var scope = _scopeFactory.CreateScope();
                var suite = scope.ServiceProvider.GetRequiredService<FdiSuiteService>();
                var companies = await suite.CompaniesAsync();
                var comp = companies.FirstOrDefault(x => x.TaxCode.Equals(mst, StringComparison.OrdinalIgnoreCase));
                string? token = !string.IsNullOrWhiteSpace(comp?.SavedToken) ? comp!.SavedToken : template.Token;

                if (string.IsNullOrWhiteSpace(token))
                {
                    UpdateBatchItem(batchId, mst, i => i with { Status = "FAILED", Message = "Thiếu Token GDT. Vui lòng đăng nhập GDT trước." });
                    return;
                }

                var req = new FdiSyncRequest
                {
                    Token = token,
                    Type = template.Type,
                    From = template.From,
                    To = template.To,
                    IncludeLines = template.IncludeLines,
                    DownloadXml = template.DownloadXml,
                    Preset = template.Preset,
                    SyncDepth = template.SyncDepth,
                    ForceRefresh = template.ForceRefresh,
                    AutoVerifySuppliers = template.AutoVerifySuppliers,
                    SoldRegular = template.SoldRegular,
                    SoldSco = template.SoldSco,
                    PurchaseRegular = template.PurchaseRegular,
                    PurchaseSco = template.PurchaseSco
                };
                var (fetched, inserted, updated, warnings) = await suite.SyncAsync(mst, req);
                bool hasWarn = warnings.Any(x => !x.StartsWith("OK ", StringComparison.OrdinalIgnoreCase));
                UpdateBatchItem(batchId, mst, i => i with
                {
                    Status = hasWarn ? "PARTIAL" : "COMPLETED",
                    Fetched = fetched,
                    Inserted = inserted,
                    Updated = updated,
                    Warnings = warnings.ToArray(),
                    Message = $"Lấy {fetched} · Mới {inserted} · Cập nhật {updated}"
                });
            }
            catch (OperationCanceledException)
            {
                UpdateBatchItem(batchId, mst, i => i with { Status = "CANCELLED", Message = "Đã hủy." });
            }
            catch (Exception ex)
            {
                UpdateBatchItem(batchId, mst, i => i with { Status = "FAILED", Message = ex.Message });
            }
            finally
            {
                sem.Release();
            }
        }).ToList();

        try { await Task.WhenAll(tasks); } catch { }

        if (_batches.TryGetValue(batchId, out var finalBatch) && finalBatch.Status == "RUNNING")
        {
            string finalStatus = finalBatch.Items.All(x => x.Status == "COMPLETED") ? "COMPLETED"
                : finalBatch.Items.All(x => x.Status == "FAILED") ? "FAILED" : "PARTIAL";
            _batches[batchId] = finalBatch with { Status = finalStatus, FinishedAt = DateTime.UtcNow };
        }
        _batchTokens.TryRemove(batchId, out _);
    }

    private void UpdateBatchItem(Guid batchId, string mst, Func<FdiBatchSyncItemStatus, FdiBatchSyncItemStatus> updater)
    {
        if (!_batches.TryGetValue(batchId, out var batch)) return;
        lock (batch)
        {
            var next = batch.Items.Select(x => x.TaxCode.Equals(mst, StringComparison.OrdinalIgnoreCase) ? updater(x) : x).ToList();
            _batches[batchId] = batch with { Items = next };
        }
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
