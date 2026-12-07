using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using System.Text.Encodings.Web;
using FluentValidation;
using FluentValidation.AspNetCore;
using Lumora.Core.Api.Features.Audit.Controllers;
using Lumora.Core.Application.Features.Audit.Contracts;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Features.Audit.Services;
using Lumora.Core.Application.Features.Audit.Validators;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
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

public sealed class AuditLogHttpTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();

    [Theory]
    [InlineData(null, true, HttpStatusCode.Unauthorized)]
    [InlineData("denied", true, HttpStatusCode.Forbidden)]
    [InlineData("allowed", false, HttpStatusCode.Forbidden)]
    [InlineData("allowed", true, HttpStatusCode.OK)]
    public async Task Audit_reads_require_authentication_permission_and_membership(
        string? identity, bool member, HttpStatusCode expected)
    {
        using var server = await Server(member);
        using var client = server.GetTestClient();
        if (identity is not null) client.DefaultRequestHeaders.Add("Test-Identity", identity);
        var response = await client.GetAsync("/api/audit-logs?page=2&pageSize=5&source=payment");
        Assert.Equal(expected, response.StatusCode);
        if (expected != HttpStatusCode.OK) return;
        var page = await response.Content.ReadFromJsonAsync<AuditLogPageResponse>();
        Assert.Equal(2, page!.Page);
        Assert.Equal(5, page.PageSize);
        Assert.True(response.Headers.CacheControl!.NoStore);
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("pageSize=500")]
    [InlineData("source=unknown")]
    [InlineData("dateFrom=2026-10-22&dateTo=2026-10-01")]
    [InlineData("dateFrom=not-a-date")]
    public async Task Invalid_query_is_a_bad_request(string query)
    {
        using var server = await Server(true);
        using var client = server.GetTestClient();
        client.DefaultRequestHeaders.Add("Test-Identity", "allowed");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/audit-logs?{query}")).StatusCode);
    }

    private static Task<IHost> Server(bool member) =>
        new HostBuilder().ConfigureWebHost(web => web.UseTestServer().ConfigureServices(services =>
        {
            services.AddLogging();
            services.AddControllers().AddApplicationPart(typeof(AuditLogsController).Assembly);
            services.AddFluentValidationAutoValidation();
            services.AddSingleton<IValidator<AuditLogQuery>, AuditLogQueryValidator>();
            services.AddScoped<IAuditLogQueryService, AuditLogQueryService>();
            services.AddSingleton(Stub<IAuditLogReader>((_, args) =>
            {
                Assert.True(member);
                Assert.Equal(TenantId, args![0]);
                var query = Assert.IsType<AuditLogQuery>(args[1]);
                return Task.FromResult(new AuditLogPageResponse([], query.Page, query.PageSize, 0, new(0, 0, 0, 0)));
            }));
            services.AddSingleton(Stub<ITenantMembershipService>((_, _) => Task.FromResult(member)));
            services.AddSingleton(Stub<ICurrentUser>((method, _) => method.Name switch
            {
                "get_UserId" => UserId,
                "get_TenantId" => TenantId,
                _ => throw new NotSupportedException(method.Name)
            }));
            services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TestAuth>("Test", _ => { });
            services.AddAuthorization(options => options.AddPolicy(Permissions.Audit.View,
                policy => policy.RequireClaim("permission", Permissions.Audit.View)));
        }).Configure(app =>
        {
            app.UseRouting();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseEndpoints(endpoints => endpoints.MapControllers());
        })).StartAsync();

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
            if (value == "allowed") claims.Add(new("permission", Permissions.Audit.View));
            return Task.FromResult(AuthenticateResult.Success(new(
                new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
        }
    }
}
