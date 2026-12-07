using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services
{
    public interface IEInvoiceRepository
    {
        Task<bool> TestConnectionAsync();
        Task<List<CompanyAccountEntity>> GetCompaniesAsync();
        Task<CompanyAccountEntity> UpsertCompanyAsync(CompanyAccountEntity comp);
        Task SaveCompanyTokenAsync(string taxCode, string token);

        Task<(int Inserted, int Updated)> UpsertInvoicesAsync(string companyTaxCode, IEnumerable<FdiInvoiceEntity> incoming);
        Task<(List<FdiInvoiceEntity> Items, int TotalCount)> QueryInvoicesAsync(InvoiceFilter f, bool includeLines = false);
        Task<InvoiceSummaryTotals> QueryInvoiceTotalsAsync(InvoiceFilter f);
        Task<List<FdiInvoiceEntity>> QueryRelatedInvoicesAsync(string companyTaxCode, string invoiceType,
            IReadOnlyCollection<string> anchorIds);
        Task<FdiInvoiceEntity?> GetInvoiceByIdAsync(string id);
        Task<List<FlatInvoiceLineDto>> QueryFlatLinesAsync(InvoiceFilter f);
        Task<(List<FlatInvoiceLineDto> Items, int TotalCount)> QueryFlatLinesPagedAsync(InvoiceFilter f);
        Task<bool> UpdateInvoiceFlagsAsync(string invoiceId, bool? isTuChoiKeKhai, bool? isKhongDuDkKhauTru, bool? isNotForDeclaration);

        Task<int> ExtractSuppliersFromInvoicesAsync(string companyTaxCode, DateTime? from = null, DateTime? to = null);
        Task<List<string>> GetPurchaseSellerTaxCodesAsync(string companyTaxCode, DateTime? from = null, DateTime? to = null);
        Task<Dictionary<string, NhaCungCapEntity>> GetSuppliersByTaxCodesAsync(IReadOnlyCollection<string> taxCodes);
        Task<List<NhaCungCapEntity>> GetSuppliersAsync(string companyTaxCode, string? search = null, DateTime? from = null, DateTime? to = null);
        Task UpsertSupplierOnlyAsync(NhaCungCapEntity sup);
        Task<int> ApplySupplierStatusToInvoicesAsync(string companyTaxCode, DateTime? from = null, DateTime? to = null);
        Task UpsertSupplierResultAsync(string companyTaxCode, NhaCungCapEntity sup);

        Task AddSyncHistoryAsync(SyncHistoryEntity log);
        Task<List<SyncHistoryEntity>> GetSyncHistoriesAsync(string companyTaxCode);
    }
}
