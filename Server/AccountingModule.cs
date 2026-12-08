using AmisAssistant.Server.Repositories.Banking;
using AmisAssistant.Server.Repositories.FixedAssets;
using AmisAssistant.Server.Repositories.Invoicing;
using AmisAssistant.Server.Repositories.MasterData;
using AmisAssistant.Server.Services.Banking;
using AmisAssistant.Server.Services.CashFlow;
using AmisAssistant.Server.Services.Contracts;
using AmisAssistant.Server.Services.CustomerPortal;
using AmisAssistant.Server.Services.EngineDomain;
using AmisAssistant.Server.Services.FixedAssets;
using AmisAssistant.Server.Services.Invoicing;
using AmisAssistant.Server.Services.MasterData;
using AmisAssistant.Server.Services.SystemDomain;
using AmisAssistant.Server.Services.Taxation;

namespace AmisAssistant.Server.Modules.Accounting;

public static class AccountingModule
{
    public static IServiceCollection AddAccountingModule(this IServiceCollection services)
    {
        services.AddScoped<FdiInvoiceDocumentService>();

        services.AddScoped<ICompanyRepository, CompanyRepository>();
        services.AddScoped<IAccountingRuleRepository, AccountingRuleRepository>();
        services.AddScoped<IPartnerRepository, PartnerRepository>();
        services.AddScoped<IBankAccountRepository, BankAccountRepository>();
        services.AddScoped<IBankTransactionRepository, BankTransactionRepository>();
        services.AddScoped<IInvoiceRepository, InvoiceRepository>();
        services.AddScoped<IEInvoiceRepository, EInvoiceRepository>();
        services.AddScoped<ICcdcRepository, CcdcRepository>();
        services.AddScoped<IPartnerAliasRepository, PartnerAliasRepository>();

        services.AddScoped<ISystemFileService, SystemFileService>();
        services.AddScoped<IMasterDataService, MasterDataService>();
        services.AddScoped<IBankingService, BankingService>();
        services.AddScoped<IInvoicingService, InvoicingService>();
        services.AddScoped<XmlInvoiceParser>();
        services.AddScoped<GdtPortalClientService>();
        services.AddSingleton<GdtSyncJobRepository>();
        services.AddSingleton<GdtSyncJobService>();
        services.AddHostedService(sp => sp.GetRequiredService<GdtSyncJobService>());
        services.AddScoped<IEInvoiceService, EInvoiceService>();
        services.AddScoped<IFixedAssetsService, FixedAssetsService>();
        services.AddScoped<IContractsService, ContractsService>();
        services.AddScoped<ICashFlowService, CashFlowService>();
        services.AddScoped<ICustomerPortalService, CustomerPortalService>();
        services.AddScoped<ITaxationService, TaxationService>();
        services.AddScoped<IEngineService, EngineService>();

        return services;
    }
}
