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
        /// <summary>Mã hóa các mật khẩu, mã phiên còn lưu dạng chữ thường. Trả về số giá trị đã đổi.</summary>
        Task<int> EncryptStoredCredentialsAsync();

        Task<(int Inserted, int Updated)> UpsertInvoicesAsync(string companyTaxCode, IEnumerable<FdiInvoiceEntity> incoming);
        Task<(List<FdiInvoiceEntity> Items, int TotalCount)> QueryInvoicesAsync(InvoiceFilter f, bool includeLines = false);
        Task<List<FdiInvoiceEntity>> QueryRelatedInvoicesAsync(string companyTaxCode, string invoiceType,
            IReadOnlyCollection<string> anchorIds);
        Task<FdiInvoiceEntity?> GetInvoiceByIdAsync(string id);
        Task<List<FlatInvoiceLineDto>> QueryFlatLinesAsync(InvoiceFilter f);
        Task<bool> UpdateInvoiceFlagsAsync(string invoiceId, bool? isTuChoiKeKhai, bool? isKhongDuDkKhauTru, bool? isNotForDeclaration);
        Task<bool> UpdateOriginalPdfMetadataAsync(
            string invoiceId,
            string status,
            string? provider,
            string? driveFileId,
            string? fileName,
            long? fileSize,
            string? error);

        Task<int> ExtractSuppliersFromInvoicesAsync(string companyTaxCode, DateTime? from = null, DateTime? to = null);
        Task<List<NhaCungCapEntity>> GetSuppliersAsync(string companyTaxCode, string? search = null);
        Task UpsertSupplierResultAsync(string companyTaxCode, NhaCungCapEntity sup);

        Task AddSyncHistoryAsync(SyncHistoryEntity log);
        Task<List<SyncHistoryEntity>> GetSyncHistoriesAsync(string companyTaxCode);

        Task<List<OriginalInvoiceSettingEntity>> GetOriginalInvoiceSettingsAsync(string companyTaxCode);
        Task<OriginalInvoiceSettingEntity?> GetOriginalInvoiceSettingAsync(string companyTaxCode, string sellerTaxCode);
        Task UpsertOriginalInvoiceSettingAsync(OriginalInvoiceSettingEntity setting);
    }
}
