using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using AmisAssistant.Server.Models;
using AmisAssistant.Server.Repositories.Invoicing;
using AmisAssistant.Server.Repositories.MasterData;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AmisAssistant.Server.Services.Invoicing
{
    public sealed class GdtSyncJobService : BackgroundService
    {
        private sealed record QueuedJob(GdtSyncJobDto Job, GdtSyncRequest Request);
        private readonly Channel<QueuedJob> _queue = Channel.CreateUnbounded<QueuedJob>();
        private readonly ConcurrentDictionary<int, Guid> _activeCompanies = new();
        private readonly GdtSyncJobRepository _jobs;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<GdtSyncJobService> _logger;

        public GdtSyncJobService(GdtSyncJobRepository jobs, IServiceScopeFactory scopeFactory,
            ILogger<GdtSyncJobService> logger)
        {
            _jobs = jobs;
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public async Task<GdtSyncJobDto> EnqueueAsync(int companyId, GdtSyncRequest request)
        {
            if (companyId <= 0 || string.IsNullOrWhiteSpace(request.Token) ||
                request.DateFrom.Date > request.DateTo.Date ||
                (request.DateTo.Date - request.DateFrom.Date).Days > 730 ||
                request.InvoiceType is not ("ALL" or "IN" or "OUT") ||
                request.WindowDays is not (5 or 7 or 10))
                throw new ArgumentException("Thông tin đồng bộ không hợp lệ (kỳ tối đa 2 năm, bước 5/7/10 ngày).");

            using (var scope = _scopeFactory.CreateScope())
            {
                var company = await scope.ServiceProvider.GetRequiredService<ICompanyRepository>()
                    .GetByIdAsync(companyId);
                if (company == null || string.IsNullOrWhiteSpace(company.TaxCode))
                    throw new ArgumentException("Không tìm thấy công ty có mã số thuế hợp lệ.");
            }

            Guid jobId = Guid.NewGuid();
            if (!_activeCompanies.TryAdd(companyId, jobId))
                throw new InvalidOperationException("Công ty này đang có một tác vụ đồng bộ. Hãy theo dõi tiến độ hiện tại.");

            try
            {
                var coverage = await _jobs.GetCoverageAsync(companyId, request);
                var steps = GdtSyncPlanner.Plan(jobId, request, coverage);
                var job = new GdtSyncJobDto
                {
                    Id = jobId, CompanyId = companyId,
                    Status = steps.All(s => s.Status == "SKIPPED") ? "COMPLETED" : "PENDING",
                    DateFrom = request.DateFrom.Date, DateTo = request.DateTo.Date,
                    WindowDays = request.WindowDays, TotalSteps = steps.Count,
                    SkippedSteps = steps.Count(s => s.Status == "SKIPPED"),
                    Steps = steps, CreatedAt = DateTime.UtcNow
                };
                await _jobs.CreateJobAsync(job);
                if (job.Status == "COMPLETED") _activeCompanies.TryRemove(companyId, out _);
                else await _queue.Writer.WriteAsync(new QueuedJob(job, request));
                return job;
            }
            catch
            {
                _activeCompanies.TryRemove(companyId, out _);
                throw;
            }
        }

        public Task<GdtSyncJobDto?> GetJobAsync(int companyId, Guid jobId) => _jobs.GetJobAsync(companyId, jobId);
        public Task<GdtSyncJobDto?> GetLatestJobAsync(int companyId) => _jobs.GetLatestJobAsync(companyId);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try { await _jobs.MarkInterruptedJobsAsync(); }
            catch (Exception ex) { _logger.LogError(ex, "Could not reconcile interrupted GDT sync jobs"); }

            await foreach (var queued in _queue.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await RunJobAsync(queued);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "GDT sync job {JobId} failed", queued.Job.Id);
                    try { await _jobs.FailJobAsync(queued.Job.Id, ex.Message); }
                    catch (Exception saveEx) { _logger.LogError(saveEx, "Could not persist GDT sync failure"); }
                }
                finally { _activeCompanies.TryRemove(queued.Job.CompanyId, out _); }
            }
        }

        private async Task RunJobAsync(QueuedJob queued)
        {
            await _jobs.MarkJobRunningAsync(queued.Job.Id);
            var groups = queued.Job.Steps.Where(s => s.Status == "PENDING")
                .GroupBy(s => s.InvoiceType).ToArray();
            bool[] results = await Task.WhenAll(groups.Select(group => RunTypeAsync(queued, group)));
            if (results.All(ok => ok)) await _jobs.CompleteJobAsync(queued.Job.Id);
            else await _jobs.FailJobAsync(queued.Job.Id, "Một số khoảng ngày chưa hoàn tất. Chạy lại sẽ bỏ qua các khoảng đã lưu.");
        }

        private async Task<bool> RunTypeAsync(QueuedJob queued, IEnumerable<GdtSyncStepDto> steps)
        {
            using var scope = _scopeFactory.CreateScope();
            var invoices = scope.ServiceProvider.GetRequiredService<IEInvoiceService>();
            foreach (var step in steps)
            {
                try
                {
                    await _jobs.MarkStepRunningAsync(step.Id);
                    var request = new GdtSyncRequest
                    {
                        Token = queued.Request.Token, InvoiceType = step.InvoiceType,
                        DateFrom = step.DateFrom, DateTo = step.DateTo,
                        IncludeLineDetails = queued.Request.IncludeLineDetails,
                        DownloadXml = queued.Request.DownloadXml,
                        RequireComplete = true
                    };
                    var result = await invoices.SyncFromGdtAsync(queued.Job.CompanyId, request);
                    if (!result.Success)
                    {
                        await _jobs.FailStepAsync(step.Id, result.Message);
                        return false;
                    }
                    await _jobs.CompleteStepAsync(queued.Job.CompanyId, queued.Job.Id,
                        step, queued.Request, result);
                }
                catch (Exception ex)
                {
                    await _jobs.FailStepAsync(step.Id, ex.Message);
                    return false;
                }
            }
            return true;
        }
    }
}
