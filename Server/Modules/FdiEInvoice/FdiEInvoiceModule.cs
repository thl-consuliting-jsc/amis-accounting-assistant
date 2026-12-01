using FdiEInvoice.Core.Services;

namespace AmisAssistant.Server.Modules.FdiEInvoice;

public static class FdiEInvoiceModule
{
    public static IServiceCollection AddFdiEInvoiceModule(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton<IEInvoiceRepository>(_ =>
        {
            var mode = config["FdiEInvoice:StorageMode"]?.Trim().ToUpperInvariant() ?? "POSTGRES";
            if (mode == "LOCAL")
            {
                var path = config["FdiEInvoice:LocalJsonPath"];
                return new LocalJsonFdiRepository(path);
            }

            if (mode != "POSTGRES")
                throw new InvalidOperationException("FdiEInvoice:StorageMode phải là POSTGRES hoặc LOCAL.");

            var connection = config.GetConnectionString("FdiEInvoicePostgres");
            if (string.IsNullOrWhiteSpace(connection))
                throw new InvalidOperationException("Chưa cấu hình ConnectionStrings:FdiEInvoicePostgres cho module FDI.");
            return new PostgresFdiRepository(connection);
        });
        services.AddScoped<FdiSuiteService>();
        services.AddSingleton<FdiSyncJobService>();
        services.AddHostedService(sp => sp.GetRequiredService<FdiSyncJobService>());
        return services;
    }
}
