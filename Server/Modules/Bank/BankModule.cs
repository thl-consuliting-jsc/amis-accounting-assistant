using AmisAssistant.Server.Modules.Bank.Application;
using AmisAssistant.Server.Modules.Bank.Infrastructure;
using AmisAssistant.Server.Modules.Identity.Infrastructure;

namespace AmisAssistant.Server.Modules.Bank;

public static class BankModule
{
    public static IServiceCollection AddBankModule(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton<IBankStatementRepository>(_ =>
        {
            var pg = config.GetConnectionString("BankPostgres");
            if (string.IsNullOrWhiteSpace(pg))
                pg = config.GetConnectionString("FdiEInvoicePostgres");

            if (!string.IsNullOrWhiteSpace(pg))
                return new PostgresBankStatementRepository(pg);

            return new LocalJsonBankStatementRepository(config["Bank:LocalJsonPath"]);
        });
        services.AddSingleton<IDriveSnapshotStreams, BankSnapshotStreams>();
        services.AddSingleton<BankStatementDriveService>();
        return services;
    }
}
