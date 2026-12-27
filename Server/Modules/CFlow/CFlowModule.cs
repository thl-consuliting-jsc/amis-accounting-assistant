using AmisAssistant.Server.Modules.CFlow.Application;
using AmisAssistant.Server.Modules.CFlow.Infrastructure;
using AmisAssistant.Server.Modules.Identity.Infrastructure;

namespace AmisAssistant.Server.Modules.CFlow;

public static class CFlowModule
{
    public static IServiceCollection AddCFlowModule(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton<ICFlowRepository>(_ =>
        {
            var pg = config.GetConnectionString("CFlowPostgres");
            if (string.IsNullOrWhiteSpace(pg))
                pg = config.GetConnectionString("BankPostgres");
            if (string.IsNullOrWhiteSpace(pg))
                pg = config.GetConnectionString("FdiEInvoicePostgres");

            if (!string.IsNullOrWhiteSpace(pg))
                return new PostgresCFlowRepository(pg);

            return new LocalJsonCFlowRepository(config["CFlow:LocalJsonPath"]);
        });

        services.AddSingleton<LocalRuleContractExtractor>();
        services.AddSingleton<LocalModelContractExtractor>();
        services.AddSingleton<GeminiVisionContractExtractor>();
        services.AddSingleton<CFlowContractService>();
        services.AddSingleton<IDriveSnapshotStreams, ContractSnapshotStreams>();
        return services;
    }
}
