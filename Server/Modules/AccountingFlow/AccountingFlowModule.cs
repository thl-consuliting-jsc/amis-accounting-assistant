using AmisAssistant.Server.Modules.AccountingFlow.Application;
using AmisAssistant.Server.Modules.AccountingFlow.Infrastructure;

namespace AmisAssistant.Server.Modules.AccountingFlow;

public static class AccountingFlowModule
{
    public static IServiceCollection AddAccountingFlowModule(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton<IStep5Repository>(_ =>
            new LocalJsonStep5Repository(config["AccountingFlow:LocalJsonPath"]));
        services.AddScoped<Step5ClassificationService>();
        services.AddScoped<Step6ExportService>();
        return services;
    }
}
