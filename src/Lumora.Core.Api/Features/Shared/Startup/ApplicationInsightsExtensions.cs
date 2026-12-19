using Microsoft.ApplicationInsights;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lumora.Core.Api.Startup;

public static class LumoraApplicationInsightsExtensions
{
    /// <summary>Adds Application Insights telemetry so that the host still starts on Microsoft.Extensions.Logging 11.</summary>
    /// <remarks>
    /// Application Insights 3.1.2 and 3.2.0 build <see cref="TelemetryClient"/> with an
    /// <c>ILogger&lt;TelemetryClient&gt;</c>, while the OpenTelemetry logger provider they register needs that client.
    /// With a connection string set, resolving the logger factory (3.1.2) or the client and its tracer provider
    /// (3.2.0) fails with a circular dependency (microsoft/ApplicationInsights-dotnet#3252; the fix is listed as
    /// unreleased in the SDK changelog on 2026-12-19). The exact registration below wins over the open
    /// <c>Logger&lt;&gt;</c> one, so the client no longer needs the logger factory; only the SDK's own diagnostic
    /// messages are dropped. Remove it once a released SDK has the fix.
    /// </remarks>
    public static IServiceCollection AddLumoraApplicationInsights(this IServiceCollection services)
    {
        services.AddApplicationInsightsTelemetry();
        services.AddSingleton<ILogger<TelemetryClient>>(NullLogger<TelemetryClient>.Instance);
        return services;
    }
}
