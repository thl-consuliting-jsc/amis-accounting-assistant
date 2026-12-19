using AmisAssistant.Server.BuildingBlocks.Architecture;
using AmisAssistant.Server.Modules.Identity.Application;
using AmisAssistant.Server.Modules.Identity.Infrastructure;

namespace AmisAssistant.Server.Modules.Identity;

public sealed class CoreIdentityModuleDescriptor : IModuleDescriptor
{
    public string ModuleId => "core";
    public string DisplayName => "Hệ thống Lõi, Kho Drive & Phân quyền";
    public string Version => "2.0.0";
    public int RequiredClientSchemaVersion => 1;
    public IReadOnlyList<string> Capabilities { get; } = new[]
    {
        "COMPANY_DRIVE_VAULT_10GB",
        "MEMBER_APPROVAL_WORKFLOW",
        "AUDIT_LOG",
        "LIVE_VERSION_HANDSHAKE"
    };
}

public static class IdentityModule
{
    public static IServiceCollection AddIdentityModule(this IServiceCollection services)
    {
        services.AddDataProtection();
        services.AddSingleton<CoreIdentityModuleDescriptor>();
        services.AddSingleton<IModuleDescriptor>(sp => sp.GetRequiredService<CoreIdentityModuleDescriptor>());
        services.AddSingleton<IGoogleDriveQuotaClient, GoogleDriveQuotaClient>();
        services.AddSingleton<IGoogleDriveStorageClient, GoogleDriveStorageClient>();
        services.AddSingleton(sp => new CompanyVaultService(
            sp.GetRequiredService<IGoogleDriveQuotaClient>(),
            sp.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(),
            sp.GetRequiredService<IGoogleDriveStorageClient>(),
            Path.Combine(AppContext.BaseDirectory, "Data", "company_vaults_state.json")));
        services.AddSingleton<SqlIdentityRepository>();
        services.AddSingleton<GoogleAuthService>();
        services.AddSingleton<DriveVaultQuotaRefreshService>();
        services.AddHostedService(sp => sp.GetRequiredService<DriveVaultQuotaRefreshService>());
        services.AddSingleton<DriveSnapshotService>();
        return services;
    }
}
