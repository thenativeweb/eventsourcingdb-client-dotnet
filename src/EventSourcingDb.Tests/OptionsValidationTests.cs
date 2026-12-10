using System.Collections.Generic;
using System.Threading.Tasks;
using EventSourcingDb.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace EventSourcingDb.Tests;

// The options are checked when the application starts, rather than on the first request, so that
// an application without an address or an API token does not start, instead of failing every
// request. The tests start a host, as an application does, since that is what runs the check.
public sealed class OptionsValidationTests
{
    [Fact]
    public async Task RefusesToStartWithoutTheOptions()
    {
        using var host = CreateHost(new Dictionary<string, string?>());

        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync(TestContext.Current.CancellationToken));

        Assert.Contains("The ApiToken field is required.", exception.Message);
        Assert.Contains("The BaseUrl field is required.", exception.Message);
    }

    [Fact]
    public async Task RefusesToStartWithAnEmptyApiToken()
    {
        using var host = CreateHost(new Dictionary<string, string?>
        {
            ["EventSourcingDb:BaseUrl"] = "http://localhost:3000",
            ["EventSourcingDb:ApiToken"] = "",
        });

        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync(TestContext.Current.CancellationToken));

        Assert.Contains("The ApiToken field is required.", exception.Message);
    }

    [Theory]
    [InlineData("not a url")]
    [InlineData("localhost:3000")]
    public async Task RefusesToStartWithABaseUrlThatIsNotAUrl(string baseUrl)
    {
        using var host = CreateHost(new Dictionary<string, string?>
        {
            ["EventSourcingDb:BaseUrl"] = baseUrl,
            ["EventSourcingDb:ApiToken"] = "secret",
        });

        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync(TestContext.Current.CancellationToken));

        Assert.Contains("The BaseUrl field is not a valid fully-qualified http, https, or ftp URL.", exception.Message);
    }

    [Fact]
    public async Task StartsWithValidOptions()
    {
        using var host = CreateHost(new Dictionary<string, string?>
        {
            ["EventSourcingDb:BaseUrl"] = "http://localhost:3000",
            ["EventSourcingDb:ApiToken"] = "secret",
        });

        await host.StartAsync(TestContext.Current.CancellationToken);
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    private static IHost CreateHost(Dictionary<string, string?> values)
    {
        var builder = Host.CreateApplicationBuilder();

        // Only the values of the test are read, rather than the environment or files of the
        // machine, which might hold options of the client of their own.
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(values);
        builder.Logging.ClearProviders();
        builder.Services.AddEventSourcingDb(builder.Configuration);

        return builder.Build();
    }
}
