using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using AmisAssistant.Server.Models;

namespace AmisAssistant.Server.Services.Invoicing
{
    public interface IEInvoiceService
    {
        Task<List<EInvoiceRecordDto>> QueryInvoicesAsync(
            int companyId,
            string? type = null,
            DateTime? fromDate = null,
            DateTime? toDate = null,
            string? search = null,
            string? mappingStatus = null,
            int? month = null,
            int? year = null);

        Task<EInvoiceRecordDto?> GetInvoiceDetailAsync(int invoiceId);

        Task<EInvoiceImportResult> ImportXmlFilesAsync(
            int companyId,
            IEnumerable<(string FileName, Stream Content)> files,
            string? forcedInvoiceType = null);

        Task<GdtCaptchaResult> GetGdtCaptchaAsync();

        Task<GdtLoginResult> LoginGdtAsync(GdtLoginRequest request);

        Task<EInvoiceImportResult> SyncFromGdtAsync(int companyId, GdtSyncRequest request);

        Task<bool> SaveItemMappingAsync(int invoiceId, int itemId, SaveItemMappingRequest request);

        Task<bool> UpdateInvoiceFlagsAsync(int invoiceId, UpdateInvoiceFlagsRequest request);

        Task<List<ItemMappingRuleDto>> GetMappingRulesAsync(int companyId);

        Task<bool> DeleteMappingRuleAsync(int ruleId);

        Task<List<MisaMissingItemWarning>> GetMissingMappingWarningsAsync(int companyId, string? type = null, int? month = null, int? year = null);

        Task<(int CheckedCount, int RiskyCount)> CheckSuppliersRiskAsync(int companyId);

        Task<List<EInvoiceSyncLogDto>> GetSyncLogsAsync(int companyId);

        Task<List<EInvoiceFlatLineDto>> QueryFlatLinesAsync(
            int companyId,
            string? type = null,
            DateTime? fromDate = null,
            DateTime? toDate = null,
            string? search = null,
            string? mappingStatus = null);

        Task<List<SupplierStatusDto>> GetSuppliersSummaryAsync(int companyId, string? search = null);

        Task<bool> DeleteInvoiceAsync(int invoiceId);

        Task<string?> RenderInvoiceHtmlAsync(int invoiceId);

        Task<(byte[]? FileBytes, string FileName, List<MisaMissingItemWarning> MissingWarnings)> ExportMisaExcelAsync(
            int companyId,
            string mode,
            string? invoiceType,
            int? month,
            int? year,
            bool strict = true);
    }
}
