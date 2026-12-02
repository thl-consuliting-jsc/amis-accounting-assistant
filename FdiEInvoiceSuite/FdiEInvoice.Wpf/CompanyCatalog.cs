using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;

namespace FdiEInvoice.Wpf
{
    internal static class CompanyCatalog
    {
        private sealed class CatalogCompany
        {
            public string TaxCode { get; set; } = "";
            public string CompanyName { get; set; } = "";
            public string GdtUsername { get; set; } = "";
        }

        public static async Task ImportAsync(IEInvoiceRepository repository)
        {
            var existing = await repository.GetCompaniesAsync();
            var zfund = existing.FirstOrDefault(c =>
                c.TaxCode.Equals("0111154196", StringComparison.OrdinalIgnoreCase));
            if (repository is LocalJsonFdiRepository && zfund != null &&
                string.Equals(zfund.CompanyName, "zd", StringComparison.OrdinalIgnoreCase))
                await repository.UpsertCompanyAsync(new CompanyAccountEntity
                {
                    TaxCode = zfund.TaxCode,
                    CompanyName = "ZFund"
                });

            string path = Path.Combine(AppContext.BaseDirectory, "Data", "company_catalog.json");
            if (!File.Exists(path)) return;

            var catalog = JsonSerializer.Deserialize<List<CatalogCompany>>(File.ReadAllText(path))
                          ?? new List<CatalogCompany>();
            var knownTaxCodes = existing.Select(c => c.TaxCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var company in catalog)
            {
                if (string.IsNullOrWhiteSpace(company.TaxCode) || !knownTaxCodes.Add(company.TaxCode)) continue;
                await repository.UpsertCompanyAsync(new CompanyAccountEntity
                {
                    TaxCode = company.TaxCode,
                    CompanyName = company.CompanyName,
                    GdtUsername = company.GdtUsername
                });
            }
        }
    }
}
