using Lumora.Core.Infrastructure.Persistence;
using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Lumora.Core.Api.Features.Notifications.Controllers;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Notifications.Interfaces;
using Lumora.Core.Application.Features.Notifications.Services;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Interfaces;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class NotificationReadAllTests
{
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly Guid TenantId = Guid.NewGuid();

    [Theory]
    [InlineData(null, true, HttpStatusCode.Unauthorized)]
    [InlineData("denied", true, HttpStatusCode.Forbidden)]
    [InlineData("allowed", false, HttpStatusCode.Forbidden)]
    [InlineData("allowed", true, HttpStatusCode.NoContent)]
    public async Task Bulk_read_requires_permission_and_active_membership(
        string? identity, bool member, HttpStatusCode expected)
    {
        var calls = 0;
        using var host = await new HostBuilder().ConfigureWebHost(web => web.UseTestServer()
            .ConfigureServices(services =>
            {
                services.AddLogging();
                services.AddControllers().AddApplicationPart(typeof(NotificationsController).Assembly);
                services.AddSingleton(Stub<INotificationService>((method, args) =>
                {
                    Assert.Equal(nameof(INotificationService.MarkAllReadAsync), method.Name);
                    Assert.Equal(UserId, args![0]);
                    Assert.Equal(TenantId, args[1]);
                    calls++;
                    return Task.FromResult(Result.Success());
                }));
                services.AddSingleton(Stub<ICurrentUser>((method, _) => method.Name switch
                {
                    "get_UserId" => UserId,
                    "get_TenantId" => TenantId,
                    _ => throw new NotSupportedException(method.Name)
                }));
                services.AddSingleton(Stub<ITenantMembershipService>((_, args) =>
                {
                    Assert.Equal(TenantId, args![0]);
                    Assert.Equal(UserId, args[1]);
                    return Task.FromResult(member);
                }));
                services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TestAuth>("Test", _ => { });
                services.AddAuthorization(options => options.AddPolicy(Permissions.Notifications.View,
                    policy => policy.RequireClaim("permission", Permissions.Notifications.View)));
            }).Configure(app =>
            {
                app.UseRouting();
                app.UseAuthentication();
                app.UseAuthorization();
                app.UseEndpoints(endpoints => endpoints.MapControllers());
            })).StartAsync();
        using var client = host.GetTestClient();
        if (identity is not null) client.DefaultRequestHeaders.Add("Test-Identity", identity);
        using var response = await client.PostAsync("/api/notifications/read-all", null);
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(expected == HttpStatusCode.NoContent ? 1 : 0, calls);
    }

    [Fact]
    public async Task Service_forwards_scope_and_cancellation_to_one_bulk_write()
    {
        using var cancellation = new CancellationTokenSource();
        var calls = 0;
        var repository = Stub<INotificationRepository>((method, args) =>
        {
            Assert.Equal(nameof(INotificationRepository.MarkAllReadAsync), method.Name);
            Assert.Equal(UserId, args![0]);
            Assert.Equal(TenantId, args[1]);
            Assert.Equal(DateTimeKind.Utc, Assert.IsType<DateTime>(args[2]).Kind);
            Assert.Equal(cancellation.Token, args[3]);
            calls++;
            return Task.CompletedTask;
        });
        var service = new NotificationService(repository,
            Stub<INotificationPreferenceRepository>((_, _) => throw new InvalidOperationException()),
            Stub<IUnitOfWork>((_, _) => throw new InvalidOperationException()));

        Assert.True((await service.MarkAllReadAsync(UserId, TenantId, cancellation.Token)).IsSuccess);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Bulk_write_failures_are_not_reported_as_success()
    {
        var service = new NotificationService(
            Stub<INotificationRepository>((_, _) => Task.FromException(new InvalidOperationException("Write failed."))),
            Stub<INotificationPreferenceRepository>((_, _) => throw new InvalidOperationException()),
            Stub<IUnitOfWork>((_, _) => throw new InvalidOperationException()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.MarkAllReadAsync(UserId, TenantId, default));
    }

    private static T Stub<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, Handler>();
        ((Handler)(object)proxy).InvokeHandler = handler;
        return proxy;
    }

    public class Handler : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> InvokeHandler { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => InvokeHandler(method!, args);
    }

    private sealed class TestAuth(IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var value = Request.Headers["Test-Identity"].ToString();
            if (value.Length == 0) return Task.FromResult(AuthenticateResult.NoResult());
            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, UserId.ToString()) };
            if (value == "allowed") claims.Add(new("permission", Permissions.Notifications.View));
            return Task.FromResult(AuthenticateResult.Success(new(
                new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
        }
    }
}
