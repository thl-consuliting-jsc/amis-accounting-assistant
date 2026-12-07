using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services
{
    public partial class LocalJsonFdiRepository : ISyncScheduleRepository
    {
        private partial class LocalDbSnapshot
        {
            public List<SyncScheduleEntity> SyncSchedules { get; set; } = new();
            public List<SyncCoverageEntry> SyncCoverages { get; set; } = new();
        }

        public async Task<List<SyncScheduleEntity>> GetSchedulesAsync(string? companyTaxCode = null)
        {
            await _lock.WaitAsync();
            try
            {
                IEnumerable<SyncScheduleEntity> q = _db.SyncSchedules;
                if (!string.IsNullOrWhiteSpace(companyTaxCode))
                {
                    string tax = companyTaxCode.Trim();
                    q = q.Where(x => x.CompanyTaxCode.Equals(tax, StringComparison.OrdinalIgnoreCase));
                }
                return q.OrderBy(x => x.CompanyTaxCode)
                    .ThenBy(x => x.CreatedAt)
                    .Select(CloneSchedule)
                    .ToList();
            }
            finally { _lock.Release(); }
        }

        public async Task<SyncScheduleEntity?> GetScheduleByIdAsync(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            await _lock.WaitAsync();
            try
            {
                var found = _db.SyncSchedules.FirstOrDefault(x => x.Id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase));
                return found == null ? null : CloneSchedule(found);
            }
            finally { _lock.Release(); }
        }

        public async Task<SyncScheduleEntity> UpsertScheduleAsync(SyncScheduleEntity schedule)
        {
            await _lock.WaitAsync();
            try
            {
                string tax = schedule.CompanyTaxCode.Trim();
                schedule.CompanyTaxCode = tax;
                if (string.IsNullOrWhiteSpace(schedule.Id))
                    schedule.Id = Guid.NewGuid().ToString("N");

                var existing = _db.SyncSchedules.FirstOrDefault(x =>
                    x.Id.Equals(schedule.Id, StringComparison.OrdinalIgnoreCase));

                if (existing == null)
                {
                    var clone = CloneSchedule(schedule);
                    if (clone.CreatedAt == default) clone.CreatedAt = DateTime.UtcNow;
                    clone.UpdatedAt = DateTime.UtcNow;
                    _db.SyncSchedules.Add(clone);
                    SaveToDisk();
                    return CloneSchedule(clone);
                }

                int idx = _db.SyncSchedules.IndexOf(existing);
                var updated = CloneSchedule(schedule);
                updated.CreatedAt = existing.CreatedAt;
                updated.UpdatedAt = DateTime.UtcNow;
                _db.SyncSchedules[idx] = updated;
                SaveToDisk();
                return CloneSchedule(updated);
            }
            finally { _lock.Release(); }
        }

        public async Task<bool> DeleteScheduleAsync(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return false;
            await _lock.WaitAsync();
            try
            {
                int removed = _db.SyncSchedules.RemoveAll(x => x.Id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase));
                if (removed > 0) SaveToDisk();
                return removed > 0;
            }
            finally { _lock.Release(); }
        }

        public async Task<List<SyncCoverageEntry>> GetCoverageAsync(string companyTaxCode, string? stream = null)
        {
            if (string.IsNullOrWhiteSpace(companyTaxCode)) return new();
            string tax = companyTaxCode.Trim();
            string? normStream = string.IsNullOrWhiteSpace(stream) ? null : FdiSyncStreamConstants.Normalize(stream);

            await _lock.WaitAsync();
            try
            {
                IEnumerable<SyncCoverageEntry> q = _db.SyncCoverages
                    .Where(x => x.CompanyTaxCode.Equals(tax, StringComparison.OrdinalIgnoreCase));

                if (normStream != null)
                    q = q.Where(x => x.Stream.Equals(normStream, StringComparison.OrdinalIgnoreCase));

                return q.OrderBy(x => x.Stream)
                    .ThenBy(x => x.DateFrom)
                    .Select(CloneCoverage)
                    .ToList();
            }
            finally { _lock.Release(); }
        }

        public Task UpsertCoverageAsync(SyncCoverageEntry entry) =>
            UpsertCoverageBatchAsync(new[] { entry });

        public async Task UpsertCoverageBatchAsync(IEnumerable<SyncCoverageEntry> entries)
        {
            await _lock.WaitAsync();
            try
            {
                foreach (var raw in entries)
                {
                    var entry = CloneCoverage(raw);
                    entry.CompanyTaxCode = entry.CompanyTaxCode.Trim();
                    entry.Stream = FdiSyncStreamConstants.Normalize(entry.Stream);
                    entry.DateFrom = entry.DateFrom.Date;
                    entry.DateTo = entry.DateTo.Date;
                    entry.SyncDepth = FdiSyncDepthConstants.Normalize(entry.SyncDepth);
                    entry.UpdatedAt = DateTime.UtcNow;

                    if (entry.Status.Equals("COMPLETED", StringComparison.OrdinalIgnoreCase))
                    {
                        // Khi 1 dải ngày đã COMPLETED, tự động xoá hoặc cắt bỏ các dải FAILED/PARTIAL nằm gọn bên trong nó
                        _db.SyncCoverages.RemoveAll(x =>
                            x.CompanyTaxCode.Equals(entry.CompanyTaxCode, StringComparison.OrdinalIgnoreCase) &&
                            x.Stream.Equals(entry.Stream, StringComparison.OrdinalIgnoreCase) &&
                            x.DateFrom.Date >= entry.DateFrom &&
                            x.DateTo.Date <= entry.DateTo);
                    }
                    else
                    {
                        _db.SyncCoverages.RemoveAll(x =>
                            x.CompanyTaxCode.Equals(entry.CompanyTaxCode, StringComparison.OrdinalIgnoreCase) &&
                            x.Stream.Equals(entry.Stream, StringComparison.OrdinalIgnoreCase) &&
                            x.DateFrom.Date == entry.DateFrom &&
                            x.DateTo.Date == entry.DateTo &&
                            !x.Status.Equals("COMPLETED", StringComparison.OrdinalIgnoreCase));
                    }

                    if (string.IsNullOrWhiteSpace(entry.Id))
                        entry.Id = Guid.NewGuid().ToString("N");
                    _db.SyncCoverages.Add(entry);
                }

                SaveToDisk();
            }
            finally { _lock.Release(); }
        }

        private static SyncScheduleEntity CloneSchedule(SyncScheduleEntity src) =>
            JsonSerializer.Deserialize<SyncScheduleEntity>(JsonSerializer.Serialize(src)) ?? new SyncScheduleEntity();

        private static SyncCoverageEntry CloneCoverage(SyncCoverageEntry src) =>
            new()
            {
                Id = src.Id,
                CompanyTaxCode = src.CompanyTaxCode,
                Stream = src.Stream,
                DateFrom = src.DateFrom.Date,
                DateTo = src.DateTo.Date,
                SyncDepth = src.SyncDepth,
                Status = src.Status,
                FetchedCount = src.FetchedCount,
                ErrorMessage = src.ErrorMessage,
                UpdatedAt = src.UpdatedAt
            };
    }
}
