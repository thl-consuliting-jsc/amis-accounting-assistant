using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AmisAssistant.Server.Models;

namespace AmisAssistant.Server.Repositories.Invoicing
{
    public interface IEInvoiceRepository
    {
        Task EnsureSchemaAsync();

        Task<(int Inserted, int Updated, int MissingCodeCount)> UpsertInvoicesAsync(
            int companyId,
            IEnumerable<EInvoiceRecordDto> invoices);

        Task<List<EInvoiceRecordDto>> QueryInvoicesAsync(
            int companyId,
            string? invoiceType = null,
            DateTime? fromDate = null,
            DateTime? toDate = null,
            string? search = null,
            string? mappingStatus = null,
            int? month = null,
            int? year = null,
            bool? includeNotForDeclaration = true);

        Task<EInvoiceRecordDto?> GetInvoiceWithItemsAsync(int invoiceId);

        Task<bool> UpdateItemMappingAsync(
            int invoiceId,
            int itemId,
            SaveItemMappingRequest request);

        Task<bool> UpdateFlagsAsync(int invoiceId, UpdateInvoiceFlagsRequest request);

        Task<List<ItemMappingRuleDto>> GetMappingRulesAsync(int companyId);

        Task<bool> DeleteMappingRuleAsync(int ruleId);

        Task<List<MisaMissingItemWarning>> GetMissingMappingWarningsAsync(
            int companyId,
            string? invoiceType = null,
            int? month = null,
            int? year = null);

        Task<PartnerTaxCacheDto?> GetPartnerTaxCacheAsync(string taxCode);

        Task UpsertPartnerTaxCacheAsync(PartnerTaxCacheDto cache);

        Task UpdateInvoiceSellerStatusAsync(int companyId, string sellerTaxCode, string statusText, bool isRisky);

        Task<int> AddSyncLogAsync(EInvoiceSyncLogDto log);

        Task<List<EInvoiceSyncLogDto>> GetSyncLogsAsync(int companyId, int limit = 30);

        Task<List<EInvoiceFlatLineDto>> QueryFlatLinesAsync(
            int companyId,
            string? invoiceType = null,
            DateTime? fromDate = null,
            DateTime? toDate = null,
            string? search = null,
            string? mappingStatus = null);

        Task<List<SupplierStatusDto>> GetSuppliersSummaryAsync(int companyId, string? search = null);

        Task<bool> DeleteInvoiceAsync(int invoiceId);
    }
}
