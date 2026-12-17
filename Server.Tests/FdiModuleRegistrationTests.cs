using AmisAssistant.Server.Modules.FdiEInvoice;
using FdiEInvoice.Core.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Server.Tests;

public sealed class FdiModuleRegistrationTests
{
    [Fact]
    public void UsesWpfLocalStorageByDefault()
    {
        var path = Path.Combine(Path.GetTempPath(), $"fdi-module-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FdiEInvoice:LocalJsonPath"] = path
            }).Build();
            var services = new ServiceCollection();
            services.AddFdiEInvoiceModule(config);

            using var provider = services.BuildServiceProvider();
            Assert.IsType<LocalJsonFdiRepository>(provider.GetRequiredService<IEInvoiceRepository>());
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
