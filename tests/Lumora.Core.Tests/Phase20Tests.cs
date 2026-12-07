using System.Net;
using System.Text;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Plugins;
using Lumora.Core.Application.Features.Agents.Runtime;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Application.Features.Agents.Sessions;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Infrastructure.Features.Agents.Plugins;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Lumora.Core.Tests;

// Phase 20: plugins people sign in to (MCP authorization) and plugins with skills.
public sealed class Phase20Tests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly AgentPluginOptions Options = new()
    {
        PublicApiBaseUrl = "https://api.example.com",
        PublicWebBaseUrl = "https://app.example.com",
        // Phase 22: apps registered beforehand come from configuration; "hubspot" has no client ID, so it is not configured.
        Apps = new()
        {
            ["Google"] = new() { ClientId = "google-client", ClientSecret = "google-secret" },
            ["github"] = new() { ClientId = "gh-app", ClientSecret = "gh-secret" },
            ["hubspot"] = new() { ClientId = "" }
        }
    };
    private const string Redirect = "https://api.example.com/api/agent-connectors/oauth/callback";

    private static (AgentConnectorService Service, AgentPluginSignInService SignIn, FakeOAuth OAuth, CoreTestDbContext Db) Create()
    {
        var db = InMemoryAppDb.Create();
        var oauth = new FakeOAuth();
        var signIn = new AgentPluginSignInService(new AgentConnectorRepository(db), oauth, new AgentChatCommandServiceFactory.TestSecrets(),
            Microsoft.Extensions.Options.Options.Create(Options), NullLogger<AgentPluginSignInService>.Instance);
        return (AgentChatCommandServiceFactory.Connectors(db, oauth: oauth, signIn: signIn), signIn, oauth, db);
    }

    private static SaveAgentConnectorRequest Plugin(string label, string url, AgentConnectorAuthMode mode = AgentConnectorAuthMode.Personal,
        string? appName = null, IReadOnlyList<AgentSkillDefinition>? skills = null) =>
        new(label, label, url, "", null, false, null, AuthMode: mode, OAuthAppName: appName, Publisher: "Example", Category: "Design",
            Skills: skills);

    [Fact]
    public async Task Each_person_plugins_register_lumora_when_the_server_allows_it_or_need_an_app_registered_beforehand()
    {
        var (service, _, oauth, db) = Create();
        using var _db = db;

        var registered = await service.CreateAsync(TenantId, Plugin("canva", "https://mcp.canva.example/mcp"), default);
        Assert.True(registered.IsSuccess);
        Assert.Equal(("client-1", false, AgentConnectorAuthMode.Personal), (registered.Value!.OAuthClientId, registered.Value.HasOAuthClientSecret,
            registered.Value.AuthMode));
        Assert.Equal(Redirect, oauth.RegisteredRedirect);
        var stored = await db.Set<AgentConnectorEntity>().SingleAsync();
        Assert.Equal(("https://auth.example.com/authorize", "https://auth.example.com/token", "design:read"),
            (stored.OAuthAuthorizationEndpoint, stored.OAuthTokenEndpoint, stored.OAuthScopes));

        // Saving again keeps the registered client.
        Assert.True((await service.UpdateAsync(TenantId, stored.Id, Plugin("canva", "https://mcp.canva.example/mcp") with { Name = "Canva" }, default)).IsSuccess);
        Assert.Equal(1, oauth.Registrations);

        oauth.CanRegister = false;
        var needsApp = await service.CreateAsync(TenantId, Plugin("github", "https://api.github.example/mcp/"), default);
        Assert.Contains(Redirect, needsApp.Error!.Message);
        // Phase 22: the app registered beforehand is named, never typed; nothing secret is stored with the plugin.
        var withApp = await service.CreateAsync(TenantId, Plugin("github", "https://api.github.example/mcp/", appName: "GitHub"), default);
        Assert.Equal(("github", null, false), (withApp.Value!.OAuthAppName, withApp.Value.OAuthClientId, withApp.Value.HasOAuthClientSecret));
        var storedApp = await db.Set<AgentConnectorEntity>().SingleAsync(item => item.Label == "github");
        Assert.Equal(("github", null, null), (storedApp.OAuthAppName, storedApp.OAuthClientId, storedApp.ProtectedOAuthClientSecret));
        var notConfigured = await service.CreateAsync(TenantId, Plugin("hubspot", "https://mcp.hubspot.example", appName: "hubspot"), default);
        Assert.Contains("AgentPlugins:Apps:hubspot:ClientId", notConfigured.Error!.Message);

        oauth.Offers = false;
        Assert.Equal(Lumora.Core.Application.Features.Agents.Errors.AgentConnectorErrors.NoSignIn,
            (await service.CreateAsync(TenantId, Plugin("docs", "https://docs.example/mcp"), default)).Error);
        Assert.True((await service.CreateAsync(TenantId, Plugin("docs", "https://docs.example/mcp", AgentConnectorAuthMode.Shared), default)).IsSuccess);
    }

    [Fact]
    public async Task A_plugin_may_carry_only_skills_but_needs_a_server_or_skills()
    {
        var (service, _, _, db) = Create();
        using var _db = db;
        var skill = new AgentSkillDefinition("brand-voice", "Writing in the brand's voice.", "Use short sentences.");
        Assert.True((await service.CreateAsync(TenantId, Plugin("brand", "", AgentConnectorAuthMode.Shared, skills: [skill]), default)).IsSuccess);
        Assert.False((await service.CreateAsync(TenantId, Plugin("empty", "", AgentConnectorAuthMode.Shared), default)).IsSuccess);
        Assert.False((await service.CreateAsync(TenantId, Plugin("bad", "", AgentConnectorAuthMode.Shared,
            skills: [skill with { Name = "Bad Name" }]), default)).IsSuccess);
        Assert.False((await service.CreateAsync(TenantId, Plugin("personal", "", AgentConnectorAuthMode.Personal, skills: [skill]), default)).IsSuccess);
    }

    [Fact]
    public async Task Signing_in_uses_pkce_and_the_resource_and_stores_the_persons_tokens()
    {
        var (service, signIn, oauth, db) = Create();
        using var _db = db;
        var plugin = (await service.CreateAsync(TenantId, Plugin("canva", "https://mcp.canva.example/mcp"), default)).Value!;
        var userId = Guid.NewGuid();

        var url = (await signIn.StartAsync(TenantId, userId, plugin.Id, "/chat?agentId=1", default)).Value!;

        Assert.StartsWith("https://auth.example.com/authorize?response_type=code&client_id=client-1", url);
        Assert.Contains("code_challenge_method=S256", url);
        Assert.Contains("resource=https%3A%2F%2Fmcp.canva.example%2Fmcp", url);
        Assert.Contains("scope=design%3Aread", url);
        var state = Uri.UnescapeDataString(url.Split('&').Single(part => part.StartsWith("state=", StringComparison.Ordinal))[6..]);

        var back = await signIn.CompleteAsync("code-1", state, null, default);
        Assert.Equal($"https://app.example.com/chat?agentId=1&plugin=connected&pluginId={plugin.Id}", back);
        Assert.Equal(("code-1", "https://mcp.canva.example/mcp"), (oauth.ExchangedCode, oauth.ExchangedResource));
        var token = await db.Set<AgentConnectorUserTokenEntity>().SingleAsync();
        Assert.Equal(("p:access-1", "p:refresh-1", userId), (token.ProtectedAccessToken, token.ProtectedRefreshToken, token.UserId));

        Assert.Equal("failed", Outcome(await signIn.CompleteAsync("code-2", "forged", null, default)));
        Assert.Equal("cancelled", Outcome(await signIn.CompleteAsync(null, state, "access_denied", default)));
        Assert.True(Assert.Single(await signIn.ListMineAsync(TenantId, userId, null, default)).Connected);
        Assert.False(Assert.Single(await signIn.ListMineAsync(TenantId, Guid.NewGuid(), null, default)).Connected);
    }

    [Fact]
    public async Task Runs_use_the_persons_token_name_plugins_to_connect_and_refresh_or_drop_expired_sign_ins()
    {
        var (service, signIn, oauth, db) = Create();
        using var _db = db;
        var skill = new AgentSkillDefinition("brand-voice", "Writing in the brand's voice.", "Use short sentences.");
        var canva = (await service.CreateAsync(TenantId, Plugin("canva", "https://mcp.canva.example/mcp", skills: [skill]), default)).Value!;
        var me = Guid.NewGuid();
        db.Add(new AgentConnectorUserTokenEntity
        {
            TenantId = TenantId,
            UserId = me,
            ConnectorId = canva.Id,
            ProtectedAccessToken = "p:old",
            ProtectedRefreshToken = "p:r1",
            ExpiresAt = DateTime.UtcNow.AddSeconds(20)
        });
        await db.SaveChangesAsync();

        var mine = await service.ResolvePluginsAsync(TenantId, [canva.Id], default, me);
        Assert.Equal("access-2", Assert.Single(mine.Servers).Token);
        Assert.Equal("brand-voice", Assert.Single(mine.Skills).Name);
        Assert.Empty(mine.NotConnected);

        var someoneElse = await service.ResolvePluginsAsync(TenantId, [canva.Id], default, Guid.NewGuid());
        Assert.Empty(someoneElse.Servers);
        Assert.Equal("canva", Assert.Single(someoneElse.NotConnected).Name);
        // Groups, evaluations and automations never use a person's sign-in; the skills still apply.
        var unattended = await service.ResolvePluginsAsync(TenantId, [canva.Id], default);
        Assert.Empty(unattended.Servers);
        Assert.Empty(unattended.NotConnected);
        Assert.Single(unattended.Skills);

        // A refused refresh removes the sign-in, so the chat offers Connect again.
        var token = await db.Set<AgentConnectorUserTokenEntity>().SingleAsync();
        token.ExpiresAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        oauth.RefreshFails = true;
        Assert.Equal("canva", Assert.Single((await service.ResolvePluginsAsync(TenantId, [canva.Id], default, me)).NotConnected).Name);
        Assert.Equal(0, await db.Set<AgentConnectorUserTokenEntity>().CountAsync());
    }

    [Fact]
    public void The_agents_own_skills_win_and_instructions_name_plugins_to_connect()
    {
        var own = new AgentSkillDefinition("brand-voice", "Own.", "Own content.");
        var merged = AgentPluginSkills.Merge([own], [own with { Description = "Plugin." }, new("pdf-report", "Reports.", "Steps.")])!;
        Assert.Equal(["Own.", "Reports."], merged.Select(item => item.Description));
        var text = AgentRunInstructions.Compose("Be helpful.", [], pluginsToConnect: ["Canva", "Notion"])!;
        Assert.Contains("## Plugins to connect", text);
        Assert.Contains("Canva, Notion", text);
        Assert.Contains("https://mcp.canva.com/mcp", AgentPluginCatalog.Entries.Select(entry => entry.ServerUrl));
        Assert.Contains($"]({AgentRunInstructions.PluginSettingsPath})", text);
        Assert.DoesNotContain("above the message box", text);
    }

    // Phase 22: personal accounts are plugins. Google's Workspace servers need an app registered beforehand and start read-only.
    [Fact]
    public void The_catalog_offers_googles_workspace_servers_with_read_only_scopes_and_no_account_functions_remain()
    {
        var google = AgentPluginCatalog.Entries.Where(entry => entry.Publisher == "Google").ToDictionary(entry => entry.Key);
        Assert.Equal(["gmail", "google_calendar", "google_drive"], google.Keys.Order());
        Assert.All(google.Values, entry => Assert.True(entry.NeedsRegisteredApp && entry.AuthMode == AgentConnectorAuthMode.Personal &&
            entry.Scopes!.EndsWith(".readonly", StringComparison.Ordinal)));
        Assert.Equal("https://gmailmcp.googleapis.com/mcp/v1", google["gmail"].ServerUrl);
        Assert.DoesNotContain(OntologyFunctionApiNames.All, name => name is "mail.search" or "calendar.list" or "drive.search");
    }

    [Fact]
    public async Task Chosen_scopes_replace_the_servers_list_and_google_sign_in_asks_for_offline_access()
    {
        var (service, signIn, oauth, db) = Create();
        using var _db = db;
        oauth.Authorize = "https://accounts.google.com/o/oauth2/v2/auth";
        oauth.CanRegister = false;
        var plugin = (await service.CreateAsync(TenantId, Plugin("gmail", "https://gmailmcp.googleapis.com/mcp/v1", appName: "google") with
        {
            OAuthScopes = "  https://www.googleapis.com/auth/gmail.readonly   openid "
        }, default)).Value!;
        Assert.Equal("https://www.googleapis.com/auth/gmail.readonly openid", plugin.OAuthScopes);

        var url = (await signIn.StartAsync(TenantId, Guid.NewGuid(), plugin.Id, null, default)).Value!;
        Assert.Contains("scope=https%3A%2F%2Fwww.googleapis.com%2Fauth%2Fgmail.readonly%20openid", url);
        Assert.Contains("access_type=offline", url);
        Assert.Contains("prompt=consent", url);
        Assert.Contains("client_id=google-client", url);
        // The token exchange uses the configured app's secret.
        var state = Uri.UnescapeDataString(url.Split('&').Single(part => part.StartsWith("state=", StringComparison.Ordinal))[6..]);
        await signIn.CompleteAsync("code-g", state, null, default);
        Assert.Equal(("google-client", "google-secret"), (oauth.ExchangedClient!.ClientId, oauth.ExchangedClient.ClientSecret));

        // Without chosen scopes the server's list is asked for; other servers get no Google parameters.
        oauth.Authorize = "https://auth.example.com/authorize";
        oauth.CanRegister = true;
        var other = (await service.CreateAsync(TenantId, Plugin("notes", "https://mcp.notes.example/mcp"), default)).Value!;
        Assert.Equal("design:read", other.OAuthScopes);
        Assert.DoesNotContain("access_type", (await signIn.StartAsync(TenantId, Guid.NewGuid(), other.Id, null, default)).Value!);
        Assert.Equal("/settings?section=plugins", AgentPluginSignInService.SafeReturnPath("//evil.example.com"));
    }

    [Fact]
    public async Task Discovery_follows_the_servers_metadata_registers_and_exchanges_with_the_resource()
    {
        var http = new FakeHttp(request => request.RequestUri!.AbsoluteUri switch
        {
            "https://mcp.example.com/mcp" => (HttpStatusCode.Unauthorized, "{}",
                "Bearer resource_metadata=\"https://mcp.example.com/.well-known/oauth-protected-resource/mcp\""),
            "https://mcp.example.com/.well-known/oauth-protected-resource/mcp" => (HttpStatusCode.OK,
                """{"resource":"https://mcp.example.com/mcp","authorization_servers":["https://auth.example.com"],"scopes_supported":["read","write"]}""", null),
            "https://auth.example.com/.well-known/oauth-authorization-server" => (HttpStatusCode.OK,
                """{"authorization_endpoint":"https://auth.example.com/authorize","token_endpoint":"https://auth.example.com/token","registration_endpoint":"https://auth.example.com/register","code_challenge_methods_supported":["S256"]}""", null),
            "https://auth.example.com/register" => (HttpStatusCode.Created, """{"client_id":"lumora-1"}""", null),
            "https://auth.example.com/token" => (HttpStatusCode.OK, """{"access_token":"a","refresh_token":"r","expires_in":3600}""", null),
            _ => (HttpStatusCode.NotFound, "", null)
        });
        var client = new McpOAuthHttpClient(http);

        var server = (await client.DiscoverAsync("https://mcp.example.com/mcp", default))!;
        Assert.Equal(("https://auth.example.com/authorize", "https://auth.example.com/register", "read write"),
            (server.AuthorizationEndpoint, server.RegistrationEndpoint, server.Scopes));
        Assert.Equal("lumora-1", (await client.RegisterAsync(server.RegistrationEndpoint!, Redirect, "Lumora", default)).ClientId);
        var tokens = await client.ExchangeAsync(server.TokenEndpoint, new("lumora-1", null), "code", "verifier", Redirect, server.Resource, default);
        Assert.Equal(("a", "r"), (tokens.AccessToken, tokens.RefreshToken));
        var form = http.Bodies.Last();
        Assert.Contains("code_verifier=verifier", form);
        Assert.Contains("resource=https%3A%2F%2Fmcp.example.com%2Fmcp", form);
        Assert.DoesNotContain("client_secret", form);
        Assert.Null(await client.DiscoverAsync("https://127.0.0.1/mcp", default));
        Assert.Equal("https://x/y", McpOAuthHttpClient.Parameter("Bearer realm=\"a\", resource_metadata=\"https://x/y\"", "resource_metadata"));
    }

    // Phase 22: platform administrators keep the catalog; workspaces see enabled entries and the configured app names.
    [Fact]
    public async Task The_catalog_is_kept_by_platform_administrators_and_workspaces_see_enabled_entries()
    {
        var (_, signIn, _, db) = Create();
        using var _db = db;
        var catalog = new AgentPluginCatalogService(new AgentPluginCatalogRepository(db), signIn);
        SaveAgentPluginCatalogEntryRequest Entry(string key, AgentConnectorAuthMode mode = AgentConnectorAuthMode.Personal, string? app = "google",
            bool enabled = true) =>
            new(key, "Gmail", "Google", "Email & calendar", "https://gmailmcp.googleapis.com/mcp/v1", "Mail.", mode,
                " https://www.googleapis.com/auth/gmail.readonly\n openid ", app, null, enabled);

        var gmail = (await catalog.CreateAsync(Entry("gmail"), default)).Value!;
        Assert.Equal(("https://www.googleapis.com/auth/gmail.readonly openid", "google", true), (gmail.Scopes, gmail.AppName, gmail.AppConfigured));
        Assert.Equal(AgentPluginCatalogErrors.KeyTaken, (await catalog.CreateAsync(Entry("gmail"), default)).Error);
        Assert.Equal(AgentPluginCatalogErrors.InvalidKey, (await catalog.CreateAsync(Entry("Gmail!"), default)).Error);
        Assert.Equal(AgentPluginCatalogErrors.InvalidSignIn, (await catalog.CreateAsync(Entry("docs", AgentConnectorAuthMode.Shared), default)).Error);
        Assert.Equal(AgentPluginCatalogErrors.InvalidDetails,
            (await catalog.CreateAsync(Entry("local") with { ServerUrl = "https://localhost/mcp" }, default)).Error);
        var hidden = (await catalog.CreateAsync(Entry("hubspot", app: "hubspot", enabled: false), default)).Value!;
        Assert.False(hidden.AppConfigured);

        var workspace = await catalog.ListForWorkspaceAsync(default);
        var shown = Assert.Single(workspace.Entries);
        Assert.Equal(("gmail", true, "google"), (shown.Key, shown.NeedsRegisteredApp, shown.AppName));
        Assert.Equal(["github", "google"], workspace.Apps);
        Assert.Equal(Redirect, workspace.RedirectUri);

        var renamed = await catalog.UpdateAsync(gmail.Id, Entry("gmail") with { Name = "Google Mail", IsEnabled = false }, default);
        Assert.Equal("Google Mail", renamed.Value!.Name);
        Assert.Empty((await catalog.ListForWorkspaceAsync(default)).Entries);
        Assert.Equal(2, (await catalog.ListAsync(default)).Items.Count);
        Assert.True((await catalog.DeleteAsync(hidden.Id, default)).IsSuccess);
        Assert.Equal(AgentPluginCatalogErrors.NotFound, (await catalog.DeleteAsync(hidden.Id, default)).Error);
        // The seed keeps fixed IDs for the first rows.
        Assert.Equal(new Guid("0198d0a0-0000-7000-8000-000000000001"), AgentPluginCatalog.SeedId(0));
    }

    private static string Outcome(string url) =>
        url.Split('?')[1].Split('&').Single(part => part.StartsWith("plugin=", StringComparison.Ordinal))[7..];

    private sealed class FakeOAuth : IMcpOAuthClient
    {
        public bool Offers = true, CanRegister = true, RefreshFails;
        public string Authorize = "https://auth.example.com/authorize";
        public int Registrations;
        public string? RegisteredRedirect, ExchangedCode, ExchangedResource;
        public McpOAuthClientRegistration? ExchangedClient;

        public Task<McpOAuthServer?> DiscoverAsync(string serverUrl, CancellationToken cancellationToken) =>
            Task.FromResult<McpOAuthServer?>(Offers
                ? new(Authorize, "https://auth.example.com/token", CanRegister ? "https://auth.example.com/register" : null,
                    "design:read", serverUrl)
                : null);

        public Task<McpOAuthClientRegistration> RegisterAsync(string registrationEndpoint, string redirectUri, string clientName,
            CancellationToken cancellationToken)
        {
            Registrations++;
            RegisteredRedirect = redirectUri;
            return Task.FromResult(new McpOAuthClientRegistration($"client-{Registrations}", null));
        }

        public Task<McpOAuthTokens> ExchangeAsync(string tokenEndpoint, McpOAuthClientRegistration client, string code, string codeVerifier,
            string redirectUri, string resource, CancellationToken cancellationToken)
        {
            (ExchangedCode, ExchangedResource, ExchangedClient) = (code, resource, client);
            return Task.FromResult(new McpOAuthTokens("access-1", "refresh-1", DateTime.UtcNow.AddHours(1)));
        }

        public Task<McpOAuthTokens> RefreshAsync(string tokenEndpoint, McpOAuthClientRegistration client, string refreshToken, string resource,
            CancellationToken cancellationToken) =>
            RefreshFails
                ? throw new McpOAuthException("refused", authFailed: true)
                : Task.FromResult(new McpOAuthTokens("access-2", null, DateTime.UtcNow.AddHours(1)));
    }

    private sealed class FakeHttp(Func<HttpRequestMessage, (HttpStatusCode Status, string Body, string? Challenge)> answer) : IHttpClientFactory
    {
        public List<string> Bodies { get; } = [];

        public HttpClient CreateClient(string name) => new(new Handler(this, answer), disposeHandler: true);

        private sealed class Handler(FakeHttp owner, Func<HttpRequestMessage, (HttpStatusCode, string, string?)> answer) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (request.Content is not null) owner.Bodies.Add(await request.Content.ReadAsStringAsync(cancellationToken));
                var (status, body, challenge) = answer(request);
                var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                if (challenge is not null) response.Headers.TryAddWithoutValidation("WWW-Authenticate", challenge);
                return response;
            }
        }
    }

    // 2026-11-27: the chat's "@" picker lists the agent's plugins in its order; one that asks each person to sign in is
    // ready only after they did. The picked names reach the instructions and are kept with the message.
    [Fact]
    public async Task The_chat_picker_lists_the_agents_plugins_and_which_are_ready()
    {
        var (service, signIn, _, db) = Create();
        var me = Guid.NewGuid();
        var canva = (await service.CreateAsync(TenantId, Plugin("canva", "https://mcp.canva.example/mcp"), default)).Value!;
        var docs = (await service.CreateAsync(TenantId, Plugin("docs", "https://docs.example/mcp", AgentConnectorAuthMode.Shared), default)).Value!;
        var listed = await signIn.ListForChatAsync(TenantId, me, [docs.Id, canva.Id, Guid.NewGuid()], default);
        Assert.Equal([("docs", false, true), ("canva", true, false)], listed.Select(plugin => (plugin.Name, plugin.NeedsSignIn, plugin.Ready)));

        db.Add(new AgentConnectorUserTokenEntity
        {
            TenantId = TenantId,
            UserId = me,
            ConnectorId = canva.Id,
            ProtectedAccessToken = "p:token",
            ProtectedRefreshToken = "p:r1",
            ExpiresAt = DateTime.UtcNow.AddHours(1)
        });
        await db.SaveChangesAsync();
        Assert.True((await signIn.ListForChatAsync(TenantId, me, [canva.Id], default)).Single().Ready);
        Assert.False((await signIn.ListForChatAsync(TenantId, Guid.NewGuid(), [canva.Id], default)).Single().Ready);

        AgentPickedPlugin[] picked = [new("Canva", "Design posters and slides.")];
        var text = AgentRunInstructions.Compose("Be helpful.", [], pickedPlugins: picked)!;
        Assert.Contains("## Plugins picked for this message", text);
        Assert.Contains("- @Canva: Design posters and slides.", text);
        Assert.Contains("never ask what it refers to", text);
        // The model reads the @names at the start of the message, as in the chat box.
        Assert.Equal("@Canva what is this for?", AgentRunInstructions.WithPickedPlugins("what is this for?", picked));
        Assert.Equal("what is this for?", AgentRunInstructions.WithPickedPlugins("what is this for?", null));
        Assert.Equal("", AgentRunInstructions.WithPickedPlugins("", picked));
        Assert.Equal(["Canva", "docs"], AgentChatMessagePlugins.Read(AgentChatMessagePlugins.Write(["Canva", "docs"])));
        Assert.Null(AgentChatMessagePlugins.Write([]));
        Assert.Null(AgentChatMessagePlugins.Read(null));
    }
}
