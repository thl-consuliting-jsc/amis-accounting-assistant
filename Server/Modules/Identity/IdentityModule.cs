using AmisAssistant.Server.BuildingBlocks.Architecture;
using AmisAssistant.Server.Modules.Identity.Application;
using AmisAssistant.Server.Modules.Identity.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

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
        services.AddDataProtection()
            .SetApplicationName("THL.AmisAssistant");
        services.AddSingleton<IPostConfigureOptions<KeyManagementOptions>>(sp =>
            new PostConfigureOptions<KeyManagementOptions>(Options.DefaultName, options =>
            {
                var cfg = sp.GetService<IConfiguration>();
                var keysPath = cfg?["DataProtection:KeysPath"];
                var cs = cfg?.GetConnectionString("IdentityDb");
                if (!string.IsNullOrWhiteSpace(keysPath))
                {
                    Directory.CreateDirectory(keysPath);
                    options.XmlRepository = new FileSystemXmlRepository(
                        new DirectoryInfo(keysPath),
                        sp.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance);
                    options.XmlEncryptor = null;
                }
                else if (!string.IsNullOrWhiteSpace(cs))
                {
                    options.XmlRepository = new SqlDataProtectionKeyRepository(
                        cs,
                        sp.GetService<ILogger<SqlDataProtectionKeyRepository>>());
                    options.XmlEncryptor = null;
                }
                else
                {
                    var fallbackDir = Path.Combine(AppContext.BaseDirectory, "DataProtectionKeys");
                    Directory.CreateDirectory(fallbackDir);
                    options.XmlRepository = new FileSystemXmlRepository(
                        new DirectoryInfo(fallbackDir),
                        sp.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance);
                    options.XmlEncryptor = null;
                }
            }));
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
        services.AddSingleton<IDriveMaintenanceStore>(sp => sp.GetRequiredService<SqlIdentityRepository>());
        services.AddSingleton<DriveVaultQuotaRefreshService>();
        services.AddHostedService(sp => sp.GetRequiredService<DriveVaultQuotaRefreshService>());
        services.AddSingleton<DriveSnapshotService>();
        services.AddSingleton<DriveArchiveService>();
        services.AddHostedService(sp => sp.GetRequiredService<DriveArchiveService>());
        return services;
    }
}
