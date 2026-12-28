using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace AmisAssistant.Server.Modules.FdiEInvoice;

public sealed record FdiSyncJobStatus(
    Guid Id, string CompanyTaxCode, string Status, DateTime CreatedAt,
    DateTime? StartedAt = null, DateTime? FinishedAt = null,
    int Fetched = 0, int Inserted = 0, int Updated = 0,
    string[]? Warnings = null, string? Error = null,
    string? ProgressMessage = null);

public sealed record FdiBatchSyncRequest(
    List<string> TaxCodes,
    FdiSyncRequest Template,
    int Parallelism = 4);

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
    private const int DefaultManualSyncWorkers = 4;
    private static readonly Regex PartialFetchedRegex = new(@"Tạm tính\s+(\d+)\s+HĐ", RegexOptions.Compiled);

    private readonly Channel<(Guid Id, string TaxCode, FdiSyncRequest Request)> _queue =
        Channel.CreateUnbounded<(Guid, string, FdiSyncRequest)>();
    private readonly ConcurrentDictionary<Guid, FdiSyncJobStatus> _jobs = new();
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _jobTokens = new();
    private readonly ConcurrentDictionary<string, Guid> _latest = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<Guid, FdiBatchSyncStatus> _batches = new();
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _batchTokens = new();
    private readonly FdiCompanySyncGate _companyGate;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<FdiSyncJobService> _logger;
    private readonly int _workerCount;

    public FdiSyncJobService(
        IServiceScopeFactory scopeFactory,
        ILogger<FdiSyncJobService> logger,
        FdiCompanySyncGate? companyGate = null,
        IConfiguration? configuration = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _companyGate = companyGate ?? new FdiCompanySyncGate();
        int configured = int.TryParse(configuration?["FdiEInvoice:MaxParallelManualWorkers"], out var parsed)
            ? parsed : DefaultManualSyncWorkers;
        _workerCount = Math.Clamp(configured, 2, 8);
    }

    public FdiSyncJobStatus Enqueue(string taxCode, FdiSyncRequest request)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        request.ResolveSelection();
        if (request.From.Date > request.To.Date || request.To.Date > DateTime.Today)
            throw new ArgumentException("Khoảng đồng bộ không hợp lệ.");

        // Nếu MST này đang có một job thủ công PENDING/RUNNING cũ thì hủy job cũ để ưu tiên lệnh mới của người dùng
        if (_latest.TryGetValue(taxCode, out var prevId) &&
            _jobs.TryGetValue(prevId, out var prevJob) &&
            prevJob.Status is "PENDING" or "RUNNING")
        {
            Cancel(prevId);
        }

        var id = Guid.NewGuid();
        var status = new FdiSyncJobStatus(
            id, taxCode, "PENDING", DateTime.UtcNow,
            ProgressMessage: $"Đã đưa vào hàng đợi xử lý song song ({_workerCount} luồng)...");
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
            try { cts.Cancel(); } catch { }
            if (_jobs.TryGetValue(id, out var current) && current.Status is "PENDING" or "RUNNING")
            {
                _jobs[id] = current with
                {
                    Status = "CANCELLED",
                    FinishedAt = DateTime.UtcNow,
                    Error = "Đã dừng theo yêu cầu người dùng.",
                    ProgressMessage = "Đã dừng đồng bộ theo yêu cầu."
                };
            }
            return true;
        }
        return false;
    }

    public bool CancelLatestForCompany(string taxCode)
    {
        taxCode = FdiSuiteService.TaxCode(taxCode);
        return _latest.TryGetValue(taxCode, out var id) && Cancel(id);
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
                "PENDING",
                Message: "Đang chờ luồng song song...");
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
            try { cts.Cancel(); } catch { }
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

                UpdateBatchItem(batchId, mst, i => i with { Status = "RUNNING", Message = "Đang cấp luồng xử lý..." });
                using var companyLease = await _companyGate.AcquireAsync(mst, $"BATCH_{batchId:N}", ct);

                using var scope = _scopeFactory.CreateScope();
                var suite = scope.ServiceProvider.GetRequiredService<FdiSuiteService>();
                var companies = await suite.CompaniesAsync();
                var comp = companies.FirstOrDefault(x => x.TaxCode.Equals(mst, StringComparison.OrdinalIgnoreCase));
                // A token supplied for the selected company cannot be reused across a multi-MST batch.
                string? token = !string.IsNullOrWhiteSpace(comp?.SavedToken) ? comp!.SavedToken
                    : taxCodes.Count == 1 ? template.Token : null;

                if (string.IsNullOrWhiteSpace(token) && !string.IsNullOrWhiteSpace(comp?.GdtPassword))
                {
                    var (fresh, loginErr) = await suite.TryAutoAcquireGdtTokenAsync(
                        mst, comp,
                        msg => UpdateBatchItem(batchId, mst, i => i with { Message = msg }),
                        ct);
                    if (!string.IsNullOrWhiteSpace(fresh))
                    {
                        token = fresh;
                    }
                    else
                    {
                        UpdateBatchItem(batchId, mst, i => i with { Status = "FAILED", Message = loginErr });
                        return;
                    }
                }

                if (string.IsNullOrWhiteSpace(token))
                {
                    UpdateBatchItem(batchId, mst, i => i with { Status = "FAILED", Message = "Thiếu Token và mật khẩu GDT. Vui lòng cài đặt tài khoản trước." });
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

                var liveProgress = new Progress<string>(msg =>
                {
                    int partial = ParsePartialFetched(msg);
                    UpdateBatchItem(batchId, mst, i => i with
                    {
                        Fetched = partial > i.Fetched ? partial : i.Fetched,
                        Message = msg
                    });
                });

                var (_, inserted, updated, warnings, fetchResult) = await suite.SyncDetailedAsync(mst, req, liveProgress, ct);

                // Nếu Token đã lưu bị 401 và có mật khẩu -> tự đăng nhập mới và chạy lại ngay
                string? reloginError = null;
                if (fetchResult.AnyAuthFailure && !string.IsNullOrWhiteSpace(comp?.GdtPassword))
                {
                    (string? fresh, reloginError) = await suite.TryAutoAcquireGdtTokenAsync(
                        mst, comp,
                        msg => UpdateBatchItem(batchId, mst, i => i with { Message = $"Token cũ hết hạn — {msg}" }),
                        ct);
                    if (!string.IsNullOrWhiteSpace(fresh))
                    {
                        req.Token = fresh;
                        (_, inserted, updated, warnings, fetchResult) = await suite.SyncDetailedAsync(mst, req, liveProgress, ct);
                    }
                }

                int fetched = fetchResult.Invoices.Count;
                string? loginProblem = LoginProblem(fetchResult.AnyAuthFailure, reloginError);
                if (loginProblem != null && fetched == 0)
                    throw new ArgumentException(loginProblem);
                bool hasWarn = warnings.Any(x => !x.StartsWith("OK ", StringComparison.OrdinalIgnoreCase));
                UpdateBatchItem(batchId, mst, i => i with
                {
                    Status = hasWarn ? "PARTIAL" : "COMPLETED",
                    Fetched = fetched,
                    Inserted = inserted,
                    Updated = updated,
                    Warnings = warnings.ToArray(),
                    Message = loginProblem ?? $"Lấy {fetched} · Mới {inserted} · Cập nhật {updated}"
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

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var workers = Enumerable.Range(0, _workerCount)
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

            CancellationToken jobCt = stoppingToken;
            CancellationTokenSource? linked = null;
            if (_jobTokens.TryGetValue(id, out var userCts))
            {
                linked = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, userCts.Token);
                jobCt = linked.Token;
            }

            try
            {
                if (_companyGate.IsBusy(taxCode))
                {
                    UpdateJob(id, j => j with
                    {
                        Status = "RUNNING",
                        StartedAt = DateTime.UtcNow,
                        ProgressMessage = $"[Luồng #{workerIndex}] Đang chờ phiên đồng bộ đang chạy của MST {taxCode} nhả khóa..."
                    });
                }

                using var companyLease = await _companyGate.AcquireAsync(taxCode, $"MANUAL_W{workerIndex}", jobCt);
                jobCt.ThrowIfCancellationRequested();

                UpdateJob(id, j => j with
                {
                    Status = "RUNNING",
                    StartedAt = j.StartedAt ?? DateTime.UtcNow,
                    ProgressMessage = $"[Luồng #{workerIndex}] Đang kết nối cổng Hóa đơn điện tử ({request.From:dd/MM/yyyy} → {request.To:dd/MM/yyyy})..."
                });

                using var scope = _scopeFactory.CreateScope();
                var suite = scope.ServiceProvider.GetRequiredService<FdiSuiteService>();
                var comp = (await suite.CompaniesAsync())
                    .FirstOrDefault(x => x.TaxCode.Equals(taxCode, StringComparison.OrdinalIgnoreCase));

                if (string.IsNullOrWhiteSpace(request.Token))
                {
                    if (!string.IsNullOrWhiteSpace(comp?.SavedToken))
                    {
                        request.Token = comp!.SavedToken!;
                    }
                    else if (!string.IsNullOrWhiteSpace(comp?.GdtPassword))
                    {
                        var (fresh, loginErr) = await suite.TryAutoAcquireGdtTokenAsync(
                            taxCode, comp,
                            msg => UpdateJob(id, j => j with { ProgressMessage = $"[Luồng #{workerIndex}] {msg}" }),
                            jobCt);
                        if (string.IsNullOrWhiteSpace(fresh))
                            throw new ArgumentException(loginErr);
                        request.Token = fresh;
                    }
                    else
                    {
                        throw new ArgumentException("Thiếu token GDT. Vui lòng đăng nhập hoặc lưu mật khẩu GDT trước.");
                    }
                }

                var progress = new Progress<string>(msg =>
                {
                    int partial = ParsePartialFetched(msg);
                    UpdateJob(id, j => j with
                    {
                        Fetched = partial > j.Fetched ? partial : j.Fetched,
                        ProgressMessage = $"[Luồng #{workerIndex}] {msg}"
                    });
                });

                var (_, inserted, updated, warnings, fetchResult) = await suite.SyncDetailedAsync(taxCode, request, progress, jobCt);

                string? reloginError = null;
                if (fetchResult.AnyAuthFailure && !string.IsNullOrWhiteSpace(comp?.GdtPassword))
                {
                    (string? fresh, reloginError) = await suite.TryAutoAcquireGdtTokenAsync(
                        taxCode, comp,
                        msg => UpdateJob(id, j => j with { ProgressMessage = $"[Luồng #{workerIndex}] Token hết hạn — {msg}" }),
                        jobCt);
                    if (!string.IsNullOrWhiteSpace(fresh))
                    {
                        request.Token = fresh;
                        (_, inserted, updated, warnings, fetchResult) = await suite.SyncDetailedAsync(taxCode, request, progress, jobCt);
                    }
                }

                int fetched = fetchResult.Invoices.Count;
                string? loginProblem = LoginProblem(fetchResult.AnyAuthFailure, reloginError);
                if (loginProblem != null && fetched == 0)
                    throw new ArgumentException(loginProblem);
                bool hasWarn = warnings.Any(x => !x.StartsWith("OK ", StringComparison.OrdinalIgnoreCase));
                UpdateJob(id, j => j with
                {
                    Status = hasWarn ? "PARTIAL" : "COMPLETED",
                    FinishedAt = DateTime.UtcNow,
                    Fetched = fetched,
                    Inserted = inserted,
                    Updated = updated,
                    Warnings = warnings.ToArray(),
                    Error = loginProblem,
                    ProgressMessage = loginProblem ?? $"Hoàn tất: {fetched} hóa đơn ({inserted} mới, {updated} cập nhật)."
                });
            }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
            {
                UpdateJob(id, j => j with
                {
                    Status = "CANCELLED",
                    FinishedAt = DateTime.UtcNow,
                    Error = "Đã dừng theo yêu cầu người dùng.",
                    ProgressMessage = "Đã dừng đồng bộ theo yêu cầu."
                });
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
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
                UpdateJob(id, j => j with
                {
                    Status = "FAILED",
                    FinishedAt = DateTime.UtcNow,
                    Error = ex.Message,
                    ProgressMessage = $"Lỗi: {ex.Message}"
                });
            }
            finally
            {
                linked?.Dispose();
                if (_jobTokens.TryRemove(id, out var cts))
                    cts.Dispose();
            }
        }
    }

    private void UpdateJob(Guid id, Func<FdiSyncJobStatus, FdiSyncJobStatus> mutator)
    {
        while (true)
        {
            if (!_jobs.TryGetValue(id, out var cur)) return;
            if (cur.Status == "CANCELLED") return;
            var next = mutator(cur);
            if (_jobs.TryUpdate(id, next, cur)) return;
        }
    }

    /// <summary>Cổng thuế không nhận phiên đăng nhập và cũng không tự đăng nhập lại được: phải báo người dùng, không coi là chạy xong.</summary>
    public static string? LoginProblem(bool authFailed, string? reloginError) =>
        !authFailed ? null
        : !string.IsNullOrWhiteSpace(reloginError) ? reloginError
        : reloginError == null
            ? "Phiên đăng nhập cổng hóa đơn đã hết hạn và chưa lưu mật khẩu GDT. Vui lòng đăng nhập lại."
            : "Cổng hóa đơn vẫn từ chối sau khi đăng nhập lại. Vui lòng kiểm tra tài khoản GDT.";

    private static int ParsePartialFetched(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return 0;
        var m = PartialFetchedRegex.Match(message);
        return m.Success && int.TryParse(m.Groups[1].Value, out int count) ? count : 0;
    }
}
