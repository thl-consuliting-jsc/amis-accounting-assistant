using AmisAssistant.Server.BuildingBlocks.Architecture;
using AmisAssistant.Server.Modules.FdiEInvoice.Contracts;
using AmisAssistant.Server.Modules.FdiEInvoice.Manifest;
using FdiEInvoice.Core.Services;
using FdiEInvoice.Core.Services.OriginalInvoice;

namespace AmisAssistant.Server.Modules.FdiEInvoice;

public static class ETaxModule
{
    public static IServiceCollection AddETaxModule(this IServiceCollection services, IConfiguration config)
        => services.AddFdiEInvoiceModule(config);
}

public static class FdiEInvoiceModule
{
    public static IServiceCollection AddFdiEInvoiceModule(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton<ETaxModuleDescriptor>();
        services.AddSingleton<IModuleDescriptor>(sp => sp.GetRequiredService<ETaxModuleDescriptor>());
        services.AddSingleton<IClientMigrationProvider>(sp => sp.GetRequiredService<ETaxModuleDescriptor>());
        services.AddSingleton<IETaxClientSyncRelay, ZeroRetentionETaxSyncRelay>();
        services.AddDataProtection();
        services.AddSingleton<CredentialCipher>();
        services.AddSingleton<IEInvoiceRepository>(sp =>
        {
            var cipher = sp.GetRequiredService<CredentialCipher>();
            var mode = config["FdiEInvoice:StorageMode"]?.Trim().ToUpperInvariant() ?? "LOCAL";
            if (mode == "LOCAL")
            {
                var path = config["FdiEInvoice:LocalJsonPath"];
                return new LocalJsonFdiRepository(path, cipher);
            }

            if (mode != "POSTGRES")
                throw new InvalidOperationException("FdiEInvoice:StorageMode phải là POSTGRES hoặc LOCAL.");

            var connection = config.GetConnectionString("FdiEInvoicePostgres");
            if (string.IsNullOrWhiteSpace(connection))
                throw new InvalidOperationException("Chưa cấu hình ConnectionStrings:FdiEInvoicePostgres cho module FDI.");
            return new PostgresFdiRepository(connection, cipher);
        });
        services.AddSingleton<ITaxDocumentRepository>(sp => (ITaxDocumentRepository)sp.GetRequiredService<IEInvoiceRepository>());
        services.AddSingleton<ISyncScheduleRepository>(sp => (ISyncScheduleRepository)sp.GetRequiredService<IEInvoiceRepository>());
        services.AddSingleton<TaxPortalSessionStore>();
        services.AddSingleton<GdtCaptchaOcrService>();
        services.AddSingleton<FdiCompanySyncGate>();
        services.AddSingleton<FdiSyncLeaseService>();
        services.AddSingleton<DichVuCongPortalClient>();
        services.AddSingleton<ThueDienTuPortalClient>();
        services.AddSingleton<FdiSyncSchedulerService>();
        services.AddSingleton<IFdiAuthResumeNotifier>(sp => sp.GetRequiredService<FdiSyncSchedulerService>());
        services.AddScoped<MonthlyInvoiceDrive>();
        services.AddHttpClient("OriginalInvoiceProvider")
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                AutomaticDecompression = System.Net.DecompressionMethods.All,
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 5
            });
        services.AddSingleton<OriginalInvoiceDownloadService>();
        services.AddHttpClient("OriginalInvoiceChallenge")
            .RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                UseCookies = false, AllowAutoRedirect = false,
                AutomaticDecompression = System.Net.DecompressionMethods.All
            });
        services.AddSingleton<OriginalInvoiceChallengeService>();
        services.AddScoped<ETaxClientSyncService>();
        services.AddScoped<FdiSuiteService>();
        services.AddScoped<FdiTaxSuiteService>();
        services.AddSingleton<FdiSyncJobService>();
        services.AddSingleton<FdiTaxSyncJobService>();
        services.AddSingleton<FdiSyncRetryQueueService>();
        services.AddHostedService<CredentialEncryptionService>();
        services.AddHostedService(sp => sp.GetRequiredService<FdiSyncJobService>());
        services.AddHostedService(sp => sp.GetRequiredService<FdiTaxSyncJobService>());
        services.AddHostedService(sp => sp.GetRequiredService<FdiSyncSchedulerService>());
        services.AddHostedService(sp => sp.GetRequiredService<FdiSyncRetryQueueService>());
        return services;
    }
}
