using AmisAssistant.Server.Modules.MasterDataV2.Application;
using AmisAssistant.Server.Modules.MasterDataV2.Infrastructure;

namespace AmisAssistant.Server.Modules.MasterDataV2;

public static class MasterDataModule
{
    public static IServiceCollection AddMasterDataV2Module(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton<IMasterDataRepository>(_ =>
        {
            var pg = config.GetConnectionString("MasterDataPostgres");
            if (string.IsNullOrWhiteSpace(pg))
                pg = config.GetConnectionString("FdiEInvoicePostgres");
            if (!string.IsNullOrWhiteSpace(pg))
                return new PostgresMasterDataRepository(pg);
            return new LocalJsonMasterDataRepository(config["MasterDataV2:LocalJsonPath"]);
        });
        services.AddSingleton<MasterDataService>();
        return services;
    }
}
