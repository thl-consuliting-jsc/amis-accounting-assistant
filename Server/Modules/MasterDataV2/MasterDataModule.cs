using AmisAssistant.Server.Modules.MasterDataV2.Application;
using AmisAssistant.Server.Modules.MasterDataV2.Infrastructure;

namespace AmisAssistant.Server.Modules.MasterDataV2;

public static class MasterDataModule
{
    public static IServiceCollection AddMasterDataV2Module(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton<IMasterDataRepository>(_ =>
            new LocalJsonMasterDataRepository(config["MasterDataV2:LocalJsonPath"]));
        services.AddSingleton<MasterDataService>();
        return services;
    }
}
