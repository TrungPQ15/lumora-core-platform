using Lumora.Core.Application.Features.Agents.Interfaces;
using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Lumora.Core.Api.Features.Ontology.Controllers;
using Lumora.Core.Application.Features.Agents.Runtime;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class OntologyFunctionCatalogHttpTests
{
    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("chat-only", HttpStatusCode.Forbidden)]
    public async Task The_catalog_requires_the_agent_view_permission(string? identity, HttpStatusCode status)
    {
        using var server = await Server();
        using var client = server.GetTestClient();
        if (identity is not null) client.DefaultRequestHeaders.Add("Test-Identity", identity);

        var response = await client.GetAsync("/api/ontology/functions");

        Assert.Equal(status, response.StatusCode);
    }

    [Fact]
    public async Task The_catalog_lists_function_names_labels_and_kinds()
    {
        using var server = await Server();
        using var client = server.GetTestClient();
        client.DefaultRequestHeaders.Add("Test-Identity", "viewer");

        var response = await client.GetAsync("/api/ontology/functions");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var items = body.RootElement.EnumerateArray().ToArray();
        Assert.Equal(["files.analyze", "knowledge.search"], items.Select(item => item.GetProperty("apiName").GetString()));
        Assert.Equal(["ProviderHosted", "AppExecuted"], items.Select(item => item.GetProperty("kind").GetString()));
        Assert.Equal("Code interpreter", items[0].GetProperty("displayName").GetString());
        Assert.False(string.IsNullOrWhiteSpace(items[1].GetProperty("description").GetString()));
    }

    private static Task<IHost> Server() =>
        new HostBuilder().ConfigureWebHost(web => web.UseTestServer().ConfigureServices(services =>
        {
            services.AddLogging();
            services.AddControllers().AddApplicationPart(typeof(OntologyFunctionsController).Assembly)
                .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
            services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TestAuth>("Test", _ => { });
            services.AddAuthorization(options => options.AddPolicy(Permissions.Agent.View,
                policy => policy.RequireClaim("permission", Permissions.Agent.View)));
            var options = Options.Create(new AgentRuntimeOptions());
            services.AddSingleton<ICurrentTenantService>(new NoTenant());
            services.AddSingleton<IOntologyFunctionRegistry>(new OntologyFunctionRegistry(
                [new CatalogOnlyFunction(), new FilesAnalyzeFunction()], options, NullLogger<OntologyFunctionRegistry>.Instance));
        }).Configure(app =>
        {
            app.UseRouting();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseEndpoints(endpoints => endpoints.MapControllers());
        })).StartAsync();

    private sealed class NoTenant : ICurrentTenantService
    {
        public Guid? TenantId => null;
    }

    // Stands in for knowledge.search: the catalog reads only its metadata.
    private sealed class CatalogOnlyFunction : IOntologyFunction
    {
        public string ApiName => OntologyFunctionApiNames.KnowledgeSearch;
        public string DisplayName => "Knowledge search";
        public string Description => "Search this agent's knowledge files.";
        public string ParameterSchema => """{"type":"object","properties":{},"additionalProperties":false}""";
        public Task<bool> IsAvailableAsync(OntologyFunctionContext context, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public string SummarizeInput(JsonElement arguments) => throw new NotSupportedException();
        public Task<OntologyFunctionResult> ExecuteAsync(
            OntologyFunctionContext context, JsonElement arguments, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class TestAuth(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("Test-Identity", out var identity))
                return Task.FromResult(AuthenticateResult.NoResult());
            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()) };
            claims.Add(new("permission", identity == "viewer" ? Permissions.Agent.View : Permissions.Agent.Chat));
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
        }
    }
}
