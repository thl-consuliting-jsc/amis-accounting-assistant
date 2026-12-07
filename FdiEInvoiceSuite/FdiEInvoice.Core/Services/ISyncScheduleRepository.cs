using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services
{
    public interface ISyncScheduleRepository
    {
        Task<List<SyncScheduleEntity>> GetSchedulesAsync(string? companyTaxCode = null);
        Task<SyncScheduleEntity?> GetScheduleByIdAsync(string id);
        Task<SyncScheduleEntity> UpsertScheduleAsync(SyncScheduleEntity schedule);
        Task<bool> DeleteScheduleAsync(string id);

        Task<List<SyncCoverageEntry>> GetCoverageAsync(string companyTaxCode, string? stream = null);
        Task UpsertCoverageAsync(SyncCoverageEntry entry);
        Task UpsertCoverageBatchAsync(IEnumerable<SyncCoverageEntry> entries);
    }
}
