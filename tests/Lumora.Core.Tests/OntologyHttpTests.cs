using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Lumora.Core.Api.Features.Ontology.Controllers;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Ontology.Actions;
using Lumora.Core.Application.Features.Ontology.Engine;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Application.Features.Ontology.Packs;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Enums;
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

public sealed class OntologyHttpTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly Guid PackId = Guid.NewGuid();
    private static readonly Guid VersionId = Guid.NewGuid();

    [Theory]
    [InlineData(null, "/api/ontology/packs", HttpStatusCode.Unauthorized)]
    [InlineData("chat-only", "/api/ontology/packs", HttpStatusCode.Forbidden)]
    [InlineData("chat-only", "/api/ontology/selectable-packs", HttpStatusCode.Forbidden)]
    [InlineData("viewer", "/api/ontology/packs", HttpStatusCode.OK)]
    public async Task The_ontology_area_requires_the_ontology_view_permission(string? identity, string path, HttpStatusCode status)
    {
        using var server = await Server(member: true);
        using var client = Client(server, identity);

        Assert.Equal(status, (await client.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task Creating_an_ontology_also_requires_the_create_permission_and_membership()
    {
        using var server = await Server(member: true);
        var body = new { apiName = "Estimates_Demo", displayName = "Estimates" };
        Assert.Equal(HttpStatusCode.Forbidden,
            (await Client(server, "viewer").PostAsJsonAsync("/api/ontology/packs", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Created,
            (await Client(server, "creator").PostAsJsonAsync("/api/ontology/packs", body)).StatusCode);

        using var outsider = await Server(member: false);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client(outsider, "viewer").GetAsync("/api/ontology/packs")).StatusCode);
    }

    [Fact]
    public async Task Responses_use_camel_case_and_string_enums()
    {
        using var server = await Server(member: true);
        using var client = Client(server, "viewer");

        using var packs = JsonDocument.Parse(await client.GetStringAsync("/api/ontology/packs"));
        var pack = packs.RootElement[0];
        Assert.Equal("Estimates_Demo", pack.GetProperty("apiName").GetString());
        Assert.Equal("Viewer", pack.GetProperty("access").GetProperty("role").GetString());
        Assert.False(pack.TryGetProperty("workspaceId", out _));

        using var validation = JsonDocument.Parse(await (await client.PostAsync(
            $"/api/ontology/packs/{PackId}/versions/{VersionId}/validate", null)).Content.ReadAsStringAsync());
        var issue = validation.RootElement.GetProperty("issues")[0];
        Assert.False(validation.RootElement.GetProperty("canPublish").GetBoolean());
        Assert.Equal("Error", issue.GetProperty("severity").GetString());
        Assert.Equal("objectTypes.office.primaryKeyProperty", issue.GetProperty("path").GetString());
    }

    [Fact]
    public async Task Definition_routes_bind_the_kind_and_api_name_and_pass_the_body_through()
    {
        var calls = new List<object?[]>();
        using var server = await Server(member: true, commands: calls);
        using var client = Client(server, "viewer");

        var response = await client.PutAsJsonAsync(
            $"/api/ontology/packs/{PackId}/versions/{VersionId}/definitions/ObjectType/office", new { apiName = "office" });
        var deleted = await client.DeleteAsync($"/api/ontology/packs/{PackId}/versions/{VersionId}/definitions/LinkType/officeProjects");
        var unknownKind = await client.DeleteAsync($"/api/ontology/packs/{PackId}/versions/{VersionId}/definitions/Widget/x");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unknownKind.StatusCode);
        Assert.Equal((OntologyDefinitionKind.ObjectType, "office"), ((OntologyDefinitionKind)calls[0][4]!, (string)calls[0][5]!));
        Assert.Equal("office", ((JsonElement)calls[0][6]!).GetProperty("apiName").GetString());
        Assert.Equal((OntologyDefinitionKind.LinkType, "officeProjects"), ((OntologyDefinitionKind)calls[1][4]!, (string)calls[1][5]!));
    }

    [Fact]
    public async Task Export_downloads_a_named_json_file()
    {
        using var server = await Server(member: true);
        var response = await Client(server, "viewer").GetAsync($"/api/ontology/packs/{PackId}/versions/{VersionId}/export");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("Estimates_Demo.v3.ontology.json", response.Content.Headers.ContentDisposition?.FileNameStar
            ?? response.Content.Headers.ContentDisposition?.FileName);
    }

    [Fact]
    public async Task Source_uploads_and_object_queries_bind_their_payloads()
    {
        var calls = new List<object?[]>();
        using var server = await Server(member: true, commands: calls);
        using var client = Client(server, "viewer");
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent("code,name\nTK1,Tokyo\n"u8.ToArray()), "file", "offices.csv");

        var upload = await client.PostAsync($"/api/ontology/packs/{PackId}/sources", form);
        var query = await client.PostAsJsonAsync($"/api/ontology/packs/{PackId}/objects/query", new
        {
            objectType = "office",
            filters = new[] { new { property = "region", @operator = "Equals", value = "Kanto" } },
            aggregate = new { function = "Count", groupBy = "region" }
        });
        var empty = await client.PostAsync($"/api/ontology/packs/{PackId}/sources", new MultipartFormDataContent());

        Assert.Equal(HttpStatusCode.OK, upload.StatusCode);
        Assert.Equal(("offices.csv", 20), ((string)calls[0][3]!, ((byte[])calls[0][4]!).Length));
        Assert.Equal(HttpStatusCode.OK, query.StatusCode);
        var request = (ObjectQueryRequest)calls[1][3]!;
        Assert.Equal(OntologyFilterOperator.Equals, request.Filters![0].Operator);
        Assert.Equal("Kanto", request.Filters[0].Value!.Value.GetString());
        Assert.Equal(OntologyAggregateFunction.Count, request.Aggregate!.Function);
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        using var body = JsonDocument.Parse(await query.Content.ReadAsStringAsync());
        Assert.Equal("File", body.RootElement.GetProperty("source").GetString());
    }

    [Fact]
    public async Task Action_routes_bind_parameters_and_map_decisions_to_status_codes()
    {
        var calls = new List<(string Method, object?[] Args)>();
        using var server = await Server(member: true, actionCalls: calls);
        using var client = Client(server, "viewer");
        var proposalId = Guid.NewGuid();

        var apply = await client.PostAsJsonAsync($"/api/ontology/packs/{PackId}/actions/submitEstimate/apply",
            new { parameters = new { project = "P-301" } });
        var listed = await client.GetAsync($"/api/ontology/packs/{PackId}/action-proposals?status=Pending");
        // Proposal cards are answered from chat: Agent.Chat, not Ontology.View (2026-11-14).
        using var chat = Client(server, "chat-only");
        var confirm = await chat.PostAsync($"/api/ontology/action-proposals/{proposalId}/confirm", null);
        var reject = await chat.PostAsync($"/api/ontology/action-proposals/{proposalId}/reject", null);
        var withoutChat = await client.PostAsync($"/api/ontology/action-proposals/{proposalId}/reject", null);
        var log = await client.GetAsync($"/api/ontology/packs/{PackId}/action-log?before={proposalId}");

        Assert.Equal(HttpStatusCode.OK, apply.StatusCode);
        var (_, applyArgs) = calls.Single(call => call.Method == nameof(IOntologyActionService.ApplyAsync));
        Assert.Equal("submitEstimate", applyArgs[3]);
        Assert.Equal("P-301", ((ApplyActionRequest)applyArgs[4]!).Parameters.GetProperty("project").GetString());
        using (var body = JsonDocument.Parse(await apply.Content.ReadAsStringAsync()))
        {
            Assert.Equal("Pending", body.RootElement.GetProperty("outcome").GetString());
            Assert.Equal("ApproverConfirms", body.RootElement.GetProperty("proposal").GetProperty("confirmation").GetString());
        }
        Assert.Equal(OntologyActionProposalStatus.Pending, calls.Single(call => call.Method == nameof(IOntologyActionService.ListProposalsAsync)).Args[3]);
        Assert.Equal(HttpStatusCode.Forbidden, confirm.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, reject.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, withoutChat.StatusCode);
        Assert.Single(calls, call => call.Method == nameof(IOntologyActionService.RejectAsync));
        Assert.Equal(proposalId, calls.Single(call => call.Method == nameof(IOntologyActionService.ListLogAsync)).Args[3]);
        Assert.Equal(HttpStatusCode.OK, log.StatusCode);
    }

    private static HttpClient Client(IHost server, string? identity)
    {
        var client = server.GetTestClient();
        if (identity is not null) client.DefaultRequestHeaders.Add("Test-Identity", identity);
        return client;
    }

    private static Task<IHost> Server(bool member, List<object?[]>? commands = null, List<(string Method, object?[] Args)>? actionCalls = null) =>
        new HostBuilder().ConfigureWebHost(web => web.UseTestServer().ConfigureServices(services =>
        {
            services.AddLogging();
            services.AddControllers().AddApplicationPart(typeof(OntologyPacksController).Assembly)
                .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
            services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TestAuth>("Test", _ => { });
            services.AddAuthorization(options =>
            {
                options.AddPolicy(Permissions.Ontology.View, policy => policy.RequireAssertion(context =>
                    context.User.HasClaim("permission", Permissions.Ontology.View) ||
                    context.User.HasClaim("permission", Permissions.Ontology.Manage)));
                options.AddPolicy(Permissions.Ontology.Create, policy => policy.RequireClaim("permission", Permissions.Ontology.Create));
                options.AddPolicy(Permissions.Agent.Chat, policy => policy.RequireClaim("permission", Permissions.Agent.Chat));
            });
            services.AddSingleton(Stub<ICurrentUser>((method, _) => method.Name == "get_UserId" ? UserId : throw new NotSupportedException(method.Name)));
            services.AddSingleton(Stub<ICurrentTenantService>((_, _) => TenantId));
            services.AddSingleton(Stub<ITenantMembershipService>((_, _) => Task.FromResult(member)));
            services.AddScoped<TenantRequestScope>();
            var packResponse = new OntologyPackResponse(PackId, "Estimates_Demo", "Estimate management", null, OntologyVisibility.Normal, [],
                DateTime.UtcNow, DateTime.UtcNow, null, [new(VersionId, 3, OntologyPackVersionStatus.Published, DateTime.UtcNow, DateTime.UtcNow)],
                new(OntologyRole.Viewer, false, false));
            var version = new OntologyPackVersionResponse(VersionId, PackId, 3, OntologyPackVersionStatus.Draft, null, null, null,
                DateTime.UtcNow, DateTime.UtcNow, null, new([], [], [], [], [], []));
            services.AddSingleton(Stub<IOntologyPackQueryService>((method, _) => method.Name switch
            {
                nameof(IOntologyPackQueryService.ValidateAsync) => Task.FromResult(Result<OntologyValidationResponse>.Success(new(false,
                    [new OntologyIssue(OntologyIssueSeverity.Error, OntologyIssueCodes.UnknownReference, "objectTypes.office.primaryKeyProperty", "Missing.")]))),
                nameof(IOntologyPackQueryService.ExportAsync) => Task.FromResult(Result<string>.Success("{}")),
                nameof(IOntologyPackQueryService.GetAsync) => Task.FromResult(Result<OntologyPackResponse>.Success(packResponse)),
                nameof(IOntologyPackQueryService.ListAsync) => Task.FromResult(Result<IReadOnlyList<OntologyPackResponse>>.Success([packResponse])),
                nameof(IOntologyPackQueryService.ListSelectableAsync) => Task.FromResult(Result<IReadOnlyList<SelectableOntologyPackResponse>>.Success([])),
                _ => throw new NotSupportedException(method.Name)
            }));
            services.AddSingleton(Stub<IOntologySourceService>((method, args) =>
            {
                commands?.Add(args!);
                return method.Name == nameof(IOntologySourceService.UploadAsync)
                    ? Task.FromResult(Result<OntologySourceFileResponse>.Success(new(Guid.NewGuid(), (string)args![3]!, "text/csv",
                        ((byte[])args[4]!).Length, OntologySourceFileStatus.Indexed, 1, 0, [], DateTime.UtcNow, DateTime.UtcNow)))
                    : throw new NotSupportedException(method.Name);
            }));
            services.AddSingleton(Stub<IOntologyObjectService>((method, args) =>
            {
                commands?.Add(args!);
                return method.Name == nameof(IOntologyObjectService.QueryAsync)
                    ? Task.FromResult(Result<ObjectQueryResponse>.Success(new("office", OntologyBackingSourceKind.File, [], [new("Kanto", 2, null)], false, null)))
                    : throw new NotSupportedException(method.Name);
            }));
            services.AddSingleton(Stub<IOntologyActionService>((method, args) =>
            {
                actionCalls?.Add((method.Name, args!));
                var proposal = new ActionProposalResponse(Guid.NewGuid(), PackId, "markWon", "Mark estimate as won", "Mark estimate as won: P-104",
                    OntologyActionConfirmation.ApproverConfirms, OntologyActionProposalStatus.Pending, JsonDocument.Parse("{}").RootElement,
                    UserId, null, null, null, null, null, null, null, null, null, DateTime.UtcNow.AddHours(24), DateTime.UtcNow, false, true);
                return method.Name switch
                {
                    nameof(IOntologyActionService.ApplyAsync) => Task.FromResult(Result<ActionResultResponse>.Success(
                        new(OntologyActionOutcome.Pending, proposal.Summary, null, proposal, []))),
                    nameof(IOntologyActionService.ListProposalsAsync) => Task.FromResult(
                        Result<IReadOnlyList<ActionProposalResponse>>.Success([proposal])),
                    nameof(IOntologyActionService.ConfirmAsync) => Task.FromResult(Result<ActionResultResponse>.Failure(OntologyActionErrors.OwnerRequired)),
                    nameof(IOntologyActionService.RejectAsync) => Task.FromResult(Result<ActionProposalResponse>.Failure(OntologyActionErrors.NotPending)),
                    nameof(IOntologyActionService.ListLogAsync) => Task.FromResult(Result<ActionLogResponse>.Success(new([], null))),
                    _ => throw new NotSupportedException(method.Name)
                };
            }));
            services.AddSingleton(Stub<IOntologyPackCommandService>((method, args) =>
            {
                commands?.Add(args!);
                return method.Name switch
                {
                    nameof(IOntologyPackCommandService.UpsertDefinitionAsync) or nameof(IOntologyPackCommandService.DeleteDefinitionAsync) =>
                        Task.FromResult(Result<OntologyPackVersionResponse>.Success(version)),
                    nameof(IOntologyPackCommandService.CreateAsync) => Task.FromResult(Result<OntologyPackResponse>.Success(packResponse)),
                    _ => throw new NotSupportedException(method.Name)
                };
            }));
            services.AddSingleton(Stub<IOntologyPackPurgeService>((_, _) =>
                Task.FromResult(Result<OntologyPackPurgeResponse>.Success(new(13, 1, 2, 1)))));
            services.AddSingleton(Stub<IOntologyLumoraDefaultService>((method, _) => throw new NotSupportedException(method.Name)));
        }).Configure(app =>
        {
            app.UseRouting();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseEndpoints(endpoints => endpoints.MapControllers());
        })).StartAsync();

    private static T Stub<T>(Func<MethodInfo, object?[]?, object?> invoke) where T : class
    {
        var proxy = DispatchProxy.Create<T, OntologyServiceTests.StubProxy>();
        ((OntologyServiceTests.StubProxy)(object)proxy).Handler = invoke;
        return proxy;
    }

    private sealed class TestAuth(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("Test-Identity", out var identity))
                return Task.FromResult(AuthenticateResult.NoResult());
            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, UserId.ToString()) };
            claims.Add(new("permission", identity == "chat-only" ? Permissions.Agent.Chat : Permissions.Ontology.View));
            if (identity == "creator") claims.Add(new("permission", Permissions.Ontology.Create));
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
        }
    }
}
