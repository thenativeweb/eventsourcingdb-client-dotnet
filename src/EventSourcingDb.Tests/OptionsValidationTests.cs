using System.Collections.Generic;
using EventSourcingDb.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace EventSourcingDb.Tests;

// The options are checked when the application starts, rather than on the first request, so that
// an application without an address or an API token does not start, instead of failing every
// request. The startup validator is what the host runs as it starts, so the tests need no host.
public sealed class OptionsValidationTests
{
    [Fact]
    public void RefusesToStartWithoutTheOptions()
    {
        using var serviceProvider = CreateServiceProvider(new Dictionary<string, string?>());

        var exception = Assert.Throws<OptionsValidationException>(() => serviceProvider.GetRequiredService<IStartupValidator>().Validate());

        Assert.Contains("The ApiToken field is required.", exception.Message);
        Assert.Contains("The BaseUrl field is required.", exception.Message);
    }

    [Fact]
    public void RefusesToStartWithAnEmptyApiToken()
    {
        using var serviceProvider = CreateServiceProvider(new Dictionary<string, string?>
        {
            ["EventSourcingDb:BaseUrl"] = "http://localhost:3000",
            ["EventSourcingDb:ApiToken"] = "",
        });

        var exception = Assert.Throws<OptionsValidationException>(() => serviceProvider.GetRequiredService<IStartupValidator>().Validate());

        Assert.Contains("The ApiToken field is required.", exception.Message);
    }

    [Theory]
    [InlineData("not a url")]
    [InlineData("localhost:3000")]
    public void RefusesToStartWithABaseUrlThatIsNotAUrl(string baseUrl)
    {
        using var serviceProvider = CreateServiceProvider(new Dictionary<string, string?>
        {
            ["EventSourcingDb:BaseUrl"] = baseUrl,
            ["EventSourcingDb:ApiToken"] = "secret",
        });

        var exception = Assert.Throws<OptionsValidationException>(() => serviceProvider.GetRequiredService<IStartupValidator>().Validate());

        Assert.Contains("The BaseUrl field is not a valid fully-qualified http, https, or ftp URL.", exception.Message);
    }

    [Fact]
    public void StartsWithValidOptions()
    {
        using var serviceProvider = CreateServiceProvider(new Dictionary<string, string?>
        {
            ["EventSourcingDb:BaseUrl"] = "http://localhost:3000",
            ["EventSourcingDb:ApiToken"] = "secret",
        });

        serviceProvider.GetRequiredService<IStartupValidator>().Validate();
    }

    private static ServiceProvider CreateServiceProvider(Dictionary<string, string?> values)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddEventSourcingDb(configuration);

        return services.BuildServiceProvider();
    }
}
