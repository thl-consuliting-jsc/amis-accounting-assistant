using AmisAssistant.Server.Modules.Accounting;
using AmisAssistant.Server.Services.MasterData;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Server.Tests;

public sealed class AccountingModuleRegistrationTests
{
    [Fact]
    public void AccountingModuleCanResolveItsOwnUseCasesWithoutFdiModule()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = "Server=localhost;Database=RegistrationTest;Integrated Security=true"
            })
            .Build());
        services.AddLogging();
        services.AddHttpClient();
        services.AddAccountingModule();

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });
        using var scope = provider.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IMasterDataService>());
    }
}
