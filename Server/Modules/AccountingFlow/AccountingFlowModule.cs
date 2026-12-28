using AmisAssistant.Server.Modules.AccountingFlow.Application;
using AmisAssistant.Server.Modules.AccountingFlow.Infrastructure;

namespace AmisAssistant.Server.Modules.AccountingFlow;

public static class AccountingFlowModule
{
    public static IServiceCollection AddAccountingFlowModule(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton<IStep5Repository>(_ =>
        {
            var pg = config.GetConnectionString("AccountingFlowPostgres");
            if (string.IsNullOrWhiteSpace(pg))
                pg = config.GetConnectionString("FdiEInvoicePostgres");
            if (!string.IsNullOrWhiteSpace(pg))
                return new PostgresStep5Repository(pg);
            return new LocalJsonStep5Repository(config["AccountingFlow:LocalJsonPath"]);
        });
        services.AddSingleton<IMonthSkipRepository>(_ =>
        {
            var pg = config.GetConnectionString("AccountingFlowPostgres");
            if (string.IsNullOrWhiteSpace(pg))
                pg = config.GetConnectionString("FdiEInvoicePostgres");
            return string.IsNullOrWhiteSpace(pg)
                ? new LocalJsonMonthSkipRepository(config["AccountingFlow:MonthSkipsPath"])
                : new PostgresMonthSkipRepository(pg);
        });
        services.AddScoped<MonthOverviewService>();
        services.AddScoped<PayrollReader>();
        services.AddScoped<Step5ClassificationService>();
        services.AddScoped<Step6ExportService>();
        return services;
    }
}
