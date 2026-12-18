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
    private const int DefaultTaxSyncWorkers = 3;

    private readonly Channel<(Guid Id, string TaxCode, FdiTaxSyncRequest Request)> _queue =
        Channel.CreateUnbounded<(Guid, string, FdiTaxSyncRequest)>();
    private readonly ConcurrentDictionary<Guid, FdiTaxSyncJobStatus> _jobs = new();
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _jobTokens = new();
    private readonly ConcurrentDictionary<string, Guid> _latest = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _portalGates = new(StringComparer.OrdinalIgnoreCase);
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
        var status = new FdiTaxSyncJobStatus(
            id, taxCode, docType, "PENDING", DateTime.UtcNow,
            ProgressMessage: $"Đã đưa vào hàng đợi xử lý song song ({DefaultTaxSyncWorkers} luồng)...");
        _jobs[id] = status;
        _jobTokens[id] = new CancellationTokenSource();
        _latest[taxCode] = id;
        if (!_queue.Writer.TryWrite((id, taxCode, request)))
            throw new InvalidOperationException("Không tạo được tác vụ đồng bộ thuế điện tử.");
        return status;
    }

    public bool Cancel(Guid id)
    {
        if (_jobTokens.TryGetValue(id, out var cts))
        {
            try { cts.Cancel(); } catch { }
            if (_jobs.TryGetValue(id, out var cur) && cur.Status is "PENDING" or "RUNNING")
            {
                _jobs[id] = cur with
                {
                    Status = "CANCELLED",
                    FinishedAt = DateTime.UtcNow,
                    Error = "Đã dừng đồng bộ thuế theo yêu cầu.",
                    ProgressMessage = "Đã dừng đồng bộ."
                };
            }
            return true;
        }
        return false;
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

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Chạy song song 3 luồng để DVC (Tờ khai Dịch vụ công) và TĐT (Tờ khai TĐT / Giấy nộp tiền) hoặc nhiều công ty không phải đợi nhau
        var workers = Enumerable.Range(0, DefaultTaxSyncWorkers)
            .Select(idx => Task.Run(() => WorkerLoopAsync(idx + 1, stoppingToken), stoppingToken))
            .ToArray();
        return Task.WhenAll(workers);
    }

    private async Task WorkerLoopAsync(int workerIndex, CancellationToken stoppingToken)
    {
        await foreach (var (id, taxCode, request) in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            if (!_jobs.TryGetValue(id, out var current) || current.Status == "CANCELLED")
            {
                _jobTokens.TryRemove(id, out _);
                continue;
            }

            using var linked = _jobTokens.TryGetValue(id, out var userCts)
                ? CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, userCts.Token)
                : CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            var jobCt = linked.Token;

            string docType = TaxSyncDocumentTypeConstants.Normalize(request.DocumentType);
            // Tách khóa theo (MST + Cổng): DVC và TĐT của cùng 1 công ty chạy song song hoàn toàn; Tờ khai TĐT & GNT dùng chung phiên TĐT thì xếp tuần tự trên cùng cổng đó
            string portalGroup = docType == TaxSyncDocumentTypeConstants.ToKhaiDichVuCong ? "DVC" : "TDT";
            var gate = _portalGates.GetOrAdd($"{taxCode}|{portalGroup}", _ => new SemaphoreSlim(1, 1));

            bool gateAcquired = false;
            try
            {
                await gate.WaitAsync(jobCt);
                gateAcquired = true;
                _jobs[id] = current with
                {
                    Status = "RUNNING",
                    StartedAt = DateTime.UtcNow,
                    ProgressMessage = $"[Luồng #{workerIndex}] Đang kết nối cổng {portalGroup}..."
                };

                using var scope = _scopeFactory.CreateScope();
                var suite = scope.ServiceProvider.GetRequiredService<FdiTaxSuiteService>();

                var result = await suite.SyncAsync(taxCode, request, info =>
                {
                    if (_jobs.TryGetValue(id, out var cur) && cur.Status != "CANCELLED")
                    {
                        _jobs[id] = cur with
                        {
                            TotalItems = Math.Max(cur.TotalItems, info.TotalItems),
                            ProcessedItems = Math.Max(cur.ProcessedItems, info.ProcessedItems),
                            ProgressMessage = $"[Luồng #{workerIndex}] {info.Message}"
                        };
                    }
                }, jobCt);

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
                    Error = result.ErrorMessage,
                    ProgressMessage = $"Hoàn tất: {result.Fetched} hồ sơ ({result.Inserted} mới, {result.Updated} cập nhật)."
                };
            }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
            {
                _jobs[id] = _jobs[id] with
                {
                    Status = "CANCELLED",
                    FinishedAt = DateTime.UtcNow,
                    Error = "Đã dừng đồng bộ theo yêu cầu.",
                    ProgressMessage = "Đã dừng đồng bộ."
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
                    Error = ex.Message,
                    ProgressMessage = $"Lỗi: {ex.Message}"
                };
            }
            finally
            {
                if (gateAcquired)
                    gate.Release();
                if (_jobTokens.TryRemove(id, out var cts))
                    cts.Dispose();
            }
        }
    }
}
