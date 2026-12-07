using System.Collections.Generic;
using System.Threading.Tasks;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Core.Services
{
    public interface IDataOverviewRepository
    {
        Task<List<CompanyDataOverviewDto>> GetCompaniesDataOverviewAsync(int year);
    }
}
