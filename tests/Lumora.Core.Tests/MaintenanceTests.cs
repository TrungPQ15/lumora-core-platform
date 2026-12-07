using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using Lumora.Core.Api.Controllers;
using Lumora.Core.Api.Features.System.Controllers;
using Lumora.Core.Api.Middlewares;
using Lumora.Core.Application.Features.System.Configurations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace Lumora.Core.Tests;

/// <summary>Maintenance is enforced by the API for everyone (owner, 2026-11-26), not by clients polling a status.</summary>
public sealed class MaintenanceTests
{
    [Fact]
    public async Task Every_request_gets_503_MAINTENANCE_except_endpoints_marked_to_stay_open()
    {
        var maintenance = new SettableMonitor(new MaintenanceOptions());
        using var host = await Server(maintenance);
        using var client = host.GetTestClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/bikes")).StatusCode);

        // Turned on while the API runs: no restart needed.
        maintenance.CurrentValue = new MaintenanceOptions { Enabled = true, EstimatedEndAt = DateTimeOffset.UtcNow.AddMinutes(30) };
        var blocked = await client.PostAsync("/api/bikes", null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, blocked.StatusCode);
        var body = await blocked.Content.ReadFromJsonAsync<Dictionary<string, string>>();
        Assert.Equal("MAINTENANCE", body!["code"]);
        Assert.Equal(MaintenanceMiddleware.DefaultMessage, body["message"]);
        Assert.InRange(int.Parse(blocked.Headers.RetryAfter!.Delta!.Value.TotalSeconds.ToString("0")), 1700, 1800);
        Assert.True(blocked.Headers.CacheControl!.NoStore);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/open")).StatusCode);
        // An address with no endpoint is closed too.
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/api/unknown")).StatusCode);

        maintenance.CurrentValue = new MaintenanceOptions { Enabled = true, Message = "  Back at 22:00.  " };
        var custom = await client.GetAsync("/api/bikes");
        Assert.Equal("Back at 22:00.", (await custom.Content.ReadFromJsonAsync<Dictionary<string, string>>())!["message"]);
        Assert.Null(custom.Headers.RetryAfter);

        maintenance.CurrentValue = new MaintenanceOptions();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/bikes")).StatusCode);
    }

    [Fact]
    public void The_status_endpoint_and_payment_webhooks_stay_open()
    {
        foreach (var controller in new[] { typeof(SystemController), typeof(BankTransferWebhookController), typeof(StripeWebhooksController) })
            Assert.NotNull(controller.GetCustomAttribute<AllowDuringMaintenanceAttribute>());
    }

    private static Task<IHost> Server(IOptionsMonitor<MaintenanceOptions> maintenance) =>
        new HostBuilder().ConfigureWebHost(web => web.UseTestServer()
            .ConfigureServices(services =>
            {
                services.AddRouting();
                services.AddSingleton(maintenance);
            })
            .Configure(app =>
            {
                app.UseRouting();
                app.UseMiddleware<MaintenanceMiddleware>();
                app.UseEndpoints(endpoints =>
                {
                    endpoints.MapGet("/api/bikes", () => Results.Ok());
                    endpoints.MapPost("/api/bikes", () => Results.Ok());
                    endpoints.MapGet("/api/open", () => Results.Ok()).WithMetadata(new AllowDuringMaintenanceAttribute());
                });
            })).StartAsync();

    private sealed class SettableMonitor(MaintenanceOptions value) : IOptionsMonitor<MaintenanceOptions>
    {
        public MaintenanceOptions CurrentValue { get; set; } = value;
        public MaintenanceOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<MaintenanceOptions, string?> listener) => null;
    }
}
