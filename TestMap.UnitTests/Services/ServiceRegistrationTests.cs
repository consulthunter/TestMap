using Microsoft.Extensions.DependencyInjection;
using TestMap.App;
using TestMap.Models;
using TestMap.Models.Configuration;
using TestMap.Services;
using TestMap.Services.Configuration;

namespace TestMap.UnitTests.Services;

public sealed class ServiceRegistrationTests
{
    /// <summary>A service that nothing registers would otherwise show only when a run gets to it.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void AddTestMapServices_RegistersEverythingItsServicesNeed()
    {
        var config = new TestMapConfig();
        var services = new ServiceCollection().AddTestMapServices(
            new ConfigurationService(config), config, new ProjectContext(new ProjectModel(config: config)));

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
    }
}
