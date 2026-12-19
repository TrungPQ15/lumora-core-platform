using System;
using System.Collections.Generic;
using Lumora.Core.Api.Startup;
using Microsoft.ApplicationInsights;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class ApplicationInsightsStartupTests
{
    // A well-formed connection string; nothing is sent because the tests never log or track telemetry.
    private const string ConnectionString =
        "InstrumentationKey=00000000-0000-0000-0000-000000000000;IngestionEndpoint=https://localhost/";

    [Fact]
    public void Logger_factory_and_telemetry_client_resolve_when_a_connection_string_is_set()
    {
        using var provider = BuildProvider(services => services.AddLumoraApplicationInsights());

        Assert.NotNull(provider.GetRequiredService<ILoggerFactory>());
        Assert.NotNull(provider.GetRequiredService<TelemetryClient>());
    }

    [Fact]
    public void Sdk_still_has_the_logger_cycle_so_the_workaround_is_still_needed()
    {
        // When this fails, the Application Insights package has the fix: remove the workaround and this test.
        // 3.1.2 failed on ILoggerFactory; 3.2.0 fails on TelemetryClient (and TracerProvider) instead.
        using var provider = BuildProvider(services => services.AddApplicationInsightsTelemetry());

        var error = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<TelemetryClient>());
        Assert.Contains("circular dependency", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static ServiceProvider BuildProvider(Action<IServiceCollection> addTelemetry)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["APPLICATIONINSIGHTS_CONNECTION_STRING"] = ConnectionString
            })
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging();
        addTelemetry(services);

        return services.BuildServiceProvider();
    }
}
