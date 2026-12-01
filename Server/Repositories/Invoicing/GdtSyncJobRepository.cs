using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AmisAssistant.Server.Models;
using AmisAssistant.Server.Services.Invoicing;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace AmisAssistant.Server.Repositories.Invoicing
{
    public sealed class GdtSyncJobRepository
    {
        private readonly string _connectionString;
        private static readonly SemaphoreSlim SchemaLock = new(1, 1);
        private static bool _schemaReady;

        public GdtSyncJobRepository(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection")
                ?? throw new InvalidOperationException("Chưa cấu hình kết nối cơ sở dữ liệu.");
        }

        private async Task<SqlConnection> OpenAsync()
        {
            var connection = new SqlConnection(_connectionString);
            try
            {
                await connection.OpenAsync();
                return connection;
            }
            catch
            {
                await connection.DisposeAsync();
                if (!_connectionString.Contains("103.107.183.86")) throw;
                var local = new SqlConnection(_connectionString.Replace("103.107.183.86,1234", "127.0.0.1,1234"));
                await local.OpenAsync();
                return local;
            }
        }

        public async Task EnsureSchemaAsync()
        {
            if (_schemaReady) return;
            await SchemaLock.WaitAsync();
            try
            {
                if (_schemaReady) return;
                await using var connection = await OpenAsync();
                await connection.ExecuteAsync(@"
IF OBJECT_ID('EInvoiceGdtJobs', 'U') IS NULL
BEGIN
    CREATE TABLE EInvoiceGdtJobs (
        Id UNIQUEIDENTIFIER NOT NULL PRIMARY KEY,
        CompanyId INT NOT NULL,
        Status NVARCHAR(20) NOT NULL,
        DateFrom DATE NOT NULL,
        DateTo DATE NOT NULL,
        WindowDays INT NOT NULL,
        TotalSteps INT NOT NULL,
        CompletedSteps INT NOT NULL DEFAULT 0,
        SkippedSteps INT NOT NULL DEFAULT 0,
        TotalFetched INT NOT NULL DEFAULT 0,
        InsertedCount INT NOT NULL DEFAULT 0,
        UpdatedCount INT NOT NULL DEFAULT 0,
        Error NVARCHAR(1000) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
    );
    CREATE INDEX IX_EInvoiceGdtJobs_Company ON EInvoiceGdtJobs (CompanyId, CreatedAt DESC);
END;
IF OBJECT_ID('EInvoiceGdtJobSteps', 'U') IS NULL
BEGIN
    CREATE TABLE EInvoiceGdtJobSteps (
        Id UNIQUEIDENTIFIER NOT NULL PRIMARY KEY,
        JobId UNIQUEIDENTIFIER NOT NULL REFERENCES EInvoiceGdtJobs(Id),
        InvoiceType NVARCHAR(5) NOT NULL,
        DateFrom DATE NOT NULL,
        DateTo DATE NOT NULL,
        Status NVARCHAR(20) NOT NULL,
        TotalFetched INT NOT NULL DEFAULT 0,
        InsertedCount INT NOT NULL DEFAULT 0,
        UpdatedCount INT NOT NULL DEFAULT 0,
        Error NVARCHAR(1000) NULL
    );
    CREATE INDEX IX_EInvoiceGdtJobSteps_Job ON EInvoiceGdtJobSteps (JobId, InvoiceType, DateFrom);
END;
IF OBJECT_ID('EInvoiceGdtCoverage', 'U') IS NULL
BEGIN
    CREATE TABLE EInvoiceGdtCoverage (
        CompanyId INT NOT NULL,
        InvoiceType NVARCHAR(5) NOT NULL,
        DateFrom DATE NOT NULL,
        DateTo DATE NOT NULL,
        IncludeLineDetails BIT NOT NULL,
        DownloadXml BIT NOT NULL,
        CompletedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT UQ_EInvoiceGdtCoverage UNIQUE
            (CompanyId, InvoiceType, DateFrom, DateTo, IncludeLineDetails, DownloadXml)
    );
    CREATE INDEX IX_EInvoiceGdtCoverage_Lookup ON EInvoiceGdtCoverage
        (CompanyId, InvoiceType, IncludeLineDetails, DownloadXml, DateFrom, DateTo);
END;");
                _schemaReady = true;
            }
            finally { SchemaLock.Release(); }
        }

        public async Task<List<GdtSyncCoverageRange>> GetCoverageAsync(int companyId, GdtSyncRequest request)
        {
            await EnsureSchemaAsync();
            await using var connection = await OpenAsync();
            return (await connection.QueryAsync<GdtSyncCoverageRange>(@"
SELECT InvoiceType, DateFrom, DateTo FROM EInvoiceGdtCoverage
WHERE CompanyId = @CompanyId
  AND (IncludeLineDetails = 1 OR @IncludeLineDetails = 0)
  AND (DownloadXml = 1 OR @DownloadXml = 0)
  AND DateTo >= @DateFrom AND DateFrom <= @DateTo;",
                new { CompanyId = companyId, request.IncludeLineDetails, request.DownloadXml,
                    request.DateFrom, request.DateTo })).ToList();
        }

        public async Task CreateJobAsync(GdtSyncJobDto job)
        {
            await EnsureSchemaAsync();
            await using var connection = await OpenAsync();
            using var transaction = connection.BeginTransaction();
            await connection.ExecuteAsync(@"
INSERT INTO EInvoiceGdtJobs (Id, CompanyId, Status, DateFrom, DateTo, WindowDays,
    TotalSteps, CompletedSteps, SkippedSteps)
VALUES (@Id, @CompanyId, @Status, @DateFrom, @DateTo, @WindowDays,
    @TotalSteps, @CompletedSteps, @SkippedSteps);", job, transaction);
            foreach (var step in job.Steps)
                await connection.ExecuteAsync(@"
INSERT INTO EInvoiceGdtJobSteps (Id, JobId, InvoiceType, DateFrom, DateTo, Status)
VALUES (@Id, @JobId, @InvoiceType, @DateFrom, @DateTo, @Status);", step, transaction);
            transaction.Commit();
        }

        public async Task<GdtSyncJobDto?> GetJobAsync(int companyId, Guid jobId)
        {
            await EnsureSchemaAsync();
            await using var connection = await OpenAsync();
            var job = await connection.QuerySingleOrDefaultAsync<GdtSyncJobDto>(
                "SELECT * FROM EInvoiceGdtJobs WHERE Id = @JobId AND CompanyId = @CompanyId;",
                new { JobId = jobId, CompanyId = companyId });
            if (job != null)
                job.Steps = (await connection.QueryAsync<GdtSyncStepDto>(
                    "SELECT * FROM EInvoiceGdtJobSteps WHERE JobId = @JobId ORDER BY InvoiceType DESC, DateFrom;",
                    new { JobId = jobId })).ToList();
            return job;
        }

        public async Task<GdtSyncJobDto?> GetLatestJobAsync(int companyId)
        {
            await EnsureSchemaAsync();
            await using var connection = await OpenAsync();
            Guid? id = await connection.QuerySingleOrDefaultAsync<Guid?>(
                "SELECT TOP 1 Id FROM EInvoiceGdtJobs WHERE CompanyId = @CompanyId ORDER BY CreatedAt DESC;",
                new { CompanyId = companyId });
            return id.HasValue ? await GetJobAsync(companyId, id.Value) : null;
        }

        public async Task MarkJobRunningAsync(Guid jobId)
        {
            await EnsureSchemaAsync();
            await using var connection = await OpenAsync();
            await connection.ExecuteAsync("UPDATE EInvoiceGdtJobs SET Status = 'RUNNING', UpdatedAt = SYSUTCDATETIME() WHERE Id = @JobId;", new { JobId = jobId });
        }

        public async Task MarkStepRunningAsync(Guid stepId)
        {
            await EnsureSchemaAsync();
            await using var connection = await OpenAsync();
            await connection.ExecuteAsync("UPDATE EInvoiceGdtJobSteps SET Status = 'RUNNING' WHERE Id = @StepId;", new { StepId = stepId });
        }

        public async Task CompleteStepAsync(int companyId, Guid jobId, GdtSyncStepDto step,
            GdtSyncRequest request, EInvoiceImportResult result)
        {
            await EnsureSchemaAsync();
            await using var connection = await OpenAsync();
            using var transaction = connection.BeginTransaction();
            await connection.ExecuteAsync(@"
UPDATE EInvoiceGdtJobSteps SET Status = 'COMPLETED', TotalFetched = @TotalFetched,
    InsertedCount = @InsertedCount, UpdatedCount = @UpdatedCount, Error = NULL WHERE Id = @StepId;",
                new { StepId = step.Id, result.TotalFetched, result.InsertedCount, result.UpdatedCount }, transaction);
            await connection.ExecuteAsync(@"
IF NOT EXISTS (SELECT 1 FROM EInvoiceGdtCoverage WITH (UPDLOCK, HOLDLOCK)
    WHERE CompanyId = @CompanyId AND InvoiceType = @InvoiceType AND DateFrom = @DateFrom
      AND DateTo = @DateTo AND IncludeLineDetails = @IncludeLineDetails AND DownloadXml = @DownloadXml)
INSERT INTO EInvoiceGdtCoverage (CompanyId, InvoiceType, DateFrom, DateTo, IncludeLineDetails, DownloadXml)
VALUES (@CompanyId, @InvoiceType, @DateFrom, @DateTo, @IncludeLineDetails, @DownloadXml);",
                new { CompanyId = companyId, step.InvoiceType, step.DateFrom, step.DateTo,
                    request.IncludeLineDetails, request.DownloadXml }, transaction);
            await connection.ExecuteAsync(@"
UPDATE EInvoiceGdtJobs SET CompletedSteps = CompletedSteps + 1,
    TotalFetched = TotalFetched + @TotalFetched, InsertedCount = InsertedCount + @InsertedCount,
    UpdatedCount = UpdatedCount + @UpdatedCount, UpdatedAt = SYSUTCDATETIME()
WHERE Id = @JobId;",
                new { JobId = jobId, result.TotalFetched, result.InsertedCount, result.UpdatedCount }, transaction);
            transaction.Commit();
        }

        public async Task FailStepAsync(Guid stepId, string error)
        {
            await EnsureSchemaAsync();
            await using var connection = await OpenAsync();
            string message = error.Length > 1000 ? error[..1000] : error;
            await connection.ExecuteAsync(@"
UPDATE EInvoiceGdtJobSteps SET Status = 'FAILED', Error = @Message WHERE Id = @StepId;",
                new { StepId = stepId, Message = message });
        }

        public async Task CompleteJobAsync(Guid jobId)
        {
            await EnsureSchemaAsync();
            await using var connection = await OpenAsync();
            await connection.ExecuteAsync(@"
UPDATE EInvoiceGdtJobs SET Status = 'COMPLETED', UpdatedAt = SYSUTCDATETIME()
WHERE Id = @JobId AND Status <> 'FAILED';", new { JobId = jobId });
        }

        public async Task FailJobAsync(Guid jobId, string error)
        {
            await EnsureSchemaAsync();
            await using var connection = await OpenAsync();
            await connection.ExecuteAsync(@"
UPDATE EInvoiceGdtJobs SET Status = 'FAILED', Error = @Message,
    UpdatedAt = SYSUTCDATETIME() WHERE Id = @JobId;",
                new { JobId = jobId, Message = error.Length > 1000 ? error[..1000] : error });
        }

        public async Task MarkInterruptedJobsAsync()
        {
            await EnsureSchemaAsync();
            await using var connection = await OpenAsync();
            await connection.ExecuteAsync(@"
UPDATE EInvoiceGdtJobs SET Status = 'FAILED', Error = N'Server đã khởi động lại; hãy chạy tiếp với token mới.',
    UpdatedAt = SYSUTCDATETIME() WHERE Status IN ('PENDING', 'RUNNING');
UPDATE EInvoiceGdtJobSteps SET Status = 'FAILED', Error = N'Server đã khởi động lại.'
WHERE Status = 'RUNNING' AND JobId IN (SELECT Id FROM EInvoiceGdtJobs WHERE Status = 'FAILED');");
        }
    }
}
