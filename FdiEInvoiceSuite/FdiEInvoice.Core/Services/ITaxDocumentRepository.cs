using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services
{
    public interface ITaxDocumentRepository
    {
        Task<(int Inserted, int Updated)> UpsertToKhaiAsync(string userName, IEnumerable<ToKhaiMainEntity> items);
        Task<List<ToKhaiMainEntity>> QueryToKhaiAsync(ToKhaiFilter filter);
        Task<ToKhaiMainEntity?> GetToKhaiByIdAsync(string id);

        Task<(int Inserted, int Updated)> UpsertGiayNopTienAsync(string userName, IEnumerable<GiayNopTienEntity> items);
        Task<List<GiayNopTienEntity>> QueryGiayNopTienAsync(GiayNopTienFilter filter);
        Task<GiayNopTienEntity?> GetGiayNopTienByIdAsync(string id);

        Task<(int DeletedToKhai, int DeletedGiayNopTien, List<string> DeletedFiles)> DeleteTaxDataAsync(
            string userName, string dataType, DateTime fromDate, DateTime toDate, bool deleteFiles = true);

        Task UpdateSyncHistoryAsync(string historyId, string status, int totalDocument, int syncedDocument, string? description = null);
    }
}
