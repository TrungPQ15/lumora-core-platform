using System.Net;
using System.Text.Json;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Plugins;
using Lumora.Core.Application.Features.Agents.Sessions;
using Lumora.Core.Application.Features.Ontology.Integrations;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Agents.Services;

public interface IAgentConnectorService
{
    Task<IReadOnlyList<AgentConnectorResponse>> ListAsync(Guid tenantId, CancellationToken cancellationToken);
    Task<Result<AgentConnectorResponse>> CreateAsync(Guid tenantId, SaveAgentConnectorRequest request, CancellationToken cancellationToken);
    Task<Result<AgentConnectorResponse>> UpdateAsync(Guid tenantId, Guid id, SaveAgentConnectorRequest request, CancellationToken cancellationToken);
    Task<Result<bool>> DeleteAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);
    /// <summary>The person's "Always allow" choices (Phase 19).</summary>
    Task<IReadOnlyList<AgentToolGrantResponse>> ListGrantsAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken);
    Task<Result<bool>> RemoveGrantAsync(Guid tenantId, Guid userId, Guid grantId, CancellationToken cancellationToken);
}

/// <summary>An agent's plugins for one run: servers to send, skills to add, and plugins the person still has to sign in to.</summary>
public sealed record AgentPluginSet(
    IReadOnlyList<AgentChatMcpServer> Servers,
    IReadOnlyList<AgentSkillDefinition> Skills,
    IReadOnlyList<AgentPluginConnectionResponse> NotConnected)
{
    public static readonly AgentPluginSet Empty = new([], [], []);
}

/// <summary>Resolves an agent's chosen connectors for one run, with their tokens (Phase 18).</summary>
public interface IAgentConnectorResolver
{
    /// <summary>
    /// The enabled connectors among the IDs. With a person (direct chat) calls may wait for them and their "Always allow"
    /// choices come along; without one (groups, evaluations, automations) nothing can wait (P19-D3).
    /// </summary>
    Task<IReadOnlyList<AgentChatMcpServer>> ResolveAsync(Guid tenantId, IReadOnlyList<Guid> connectorIds, CancellationToken cancellationToken,
        Guid? personId = null);

    /// <summary>
    /// Phase 20: as ResolveAsync, plus the plugins' skills and the "Each person" plugins the person has not signed in to
    /// (those are not sent). Without a person, "Each person" plugins are left out (P20-D3).
    /// </summary>
    Task<AgentPluginSet> ResolvePluginsAsync(Guid tenantId, IReadOnlyList<Guid> connectorIds, CancellationToken cancellationToken,
        Guid? personId = null);

    /// <summary>Stages the person's "Always allow" for a tool of the connector with this label; saved with the reply.</summary>
    Task RememberAsync(Guid tenantId, Guid userId, Guid connectorId, string toolName, CancellationToken cancellationToken);
}

// Workspace connectors (P18-D1, D2). Tokens are protected at rest and never returned; a connector offers either the server's
// read-only tools or the tools listed by name.
public sealed partial class AgentConnectorService(
    IAgentConnectorRepository connectors,
    IOntologySecretProtector secrets,
    ICurrentUser currentUser,
    ILogger<AgentConnectorService> logger,
    IMcpOAuthClient? oauth = null,
    IAgentPluginSignIn? signIn = null) : IAgentConnectorService, IAgentConnectorResolver
{
    public async Task<IReadOnlyList<AgentConnectorResponse>> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        (await connectors.ListAsync(tenantId, cancellationToken)).Select(Map).ToArray();

    public async Task<Result<AgentConnectorResponse>> CreateAsync(Guid tenantId, SaveAgentConnectorRequest request,
        CancellationToken cancellationToken)
    {
        if (await connectors.CountAsync(tenantId, cancellationToken) >= AgentConnectorLimits.MaxPerTenant)
            return Result<AgentConnectorResponse>.Failure(AgentConnectorErrors.TooMany);
        var connector = new AgentConnectorEntity { TenantId = tenantId, CreatedByUserId = currentUser.UserId };
        if (await ApplyAsync(connector, request, isNew: true, cancellationToken) is { } error)
            return Result<AgentConnectorResponse>.Failure(error);
        await connectors.AddAsync(connector, cancellationToken);
        await connectors.SaveChangesAsync(cancellationToken);
        return Result<AgentConnectorResponse>.Success(Map(connector));
    }

    public async Task<Result<AgentConnectorResponse>> UpdateAsync(Guid tenantId, Guid id, SaveAgentConnectorRequest request,
        CancellationToken cancellationToken)
    {
        if (await connectors.GetAsync(tenantId, id, cancellationToken) is not { } connector)
            return Result<AgentConnectorResponse>.Failure(AgentConnectorErrors.NotFound);
        if (await ApplyAsync(connector, request, isNew: false, cancellationToken) is { } error)
            return Result<AgentConnectorResponse>.Failure(error);
        connector.UpdatedAt = DateTime.UtcNow;
        await connectors.SaveChangesAsync(cancellationToken);
        return Result<AgentConnectorResponse>.Success(Map(connector));
    }

    // Agents that chose the connector keep its ID in their setup; runs skip it from now on.
    public async Task<Result<bool>> DeleteAsync(Guid tenantId, Guid id, CancellationToken cancellationToken)
    {
        if (await connectors.GetAsync(tenantId, id, cancellationToken) is not { } connector)
            return Result<bool>.Failure(AgentConnectorErrors.NotFound);
        connectors.Remove(connector);
        await connectors.SaveChangesAsync(cancellationToken);
        return Result<bool>.Success(true);
    }

    public async Task<IReadOnlyList<AgentChatMcpServer>> ResolveAsync(Guid tenantId, IReadOnlyList<Guid> connectorIds,
        CancellationToken cancellationToken, Guid? personId = null) =>
        (await ResolvePluginsAsync(tenantId, connectorIds, cancellationToken, personId)).Servers;

    public async Task<AgentPluginSet> ResolvePluginsAsync(Guid tenantId, IReadOnlyList<Guid> connectorIds,
        CancellationToken cancellationToken, Guid? personId = null)
    {
        var resolved = new List<AgentChatMcpServer>();
        var skills = new List<AgentSkillDefinition>();
        var notConnected = new List<AgentPluginConnectionResponse>();
        var enabled = await connectors.GetEnabledAsync(tenantId, connectorIds, cancellationToken);
        // Phase 21: bundled files of the plugins' skills, read with skills.read_file.
        var filePaths = await connectors.ListSkillFilePathsAsync(tenantId,
            enabled.Where(connector => connector.Skills is not null).Select(connector => connector.Id).ToArray(), cancellationToken);
        var grants = personId is Guid person && enabled.Count > 0
            ? await connectors.ListGrantsAsync(tenantId, person, cancellationToken)
            : [];
        foreach (var connector in enabled)
        {
            // Plugin skills join the agent's own (the agent's win on a name clash, in the caller).
            skills.AddRange(PluginSkills(connector).Select(skill => skill with
            {
                PluginId = connector.Id,
                Files = filePaths.Where(file => file.ConnectorId == connector.Id && file.SkillName == skill.Name).Select(file => file.Path).ToArray()
            }));
            if (connector.ServerUrl.Length == 0) continue;
            string? token = null;
            if (connector.AuthMode == AgentConnectorAuthMode.Personal)
            {
                if (personId is not Guid signedInPerson) continue;
                token = signIn is null ? null : await signIn.AccessTokenAsync(tenantId, signedInPerson, connector, cancellationToken);
                if (token is null)
                {
                    notConnected.Add(new(connector.Id, connector.Name, connector.Publisher, connector.IconUrl, false, null));
                    continue;
                }
            }
            else if (connector.ProtectedToken is { } stored && (token = secrets.Unprotect(stored)) is null)
            {
                // The key ring changed: the server would refuse the call, so the connector is left out.
                logger.LogWarning("Connector {ConnectorId} of tenant {TenantId} skipped: its token could not be read.", connector.Id, tenantId);
                continue;
            }
            var readOnlyOnly = connector.ReadOnlyOnly;
            var approval = connector.ApprovalMode;
            if (personId is null)
            {
                // Nobody can decide: "Ask every time" connectors are left out, "Assisted" ones keep only read-only tools.
                if (approval == AgentConnectorApprovalMode.Ask) continue;
                if (approval == AgentConnectorApprovalMode.Assisted) readOnlyOnly = true;
                approval = AgentConnectorApprovalMode.AllowAll;
            }
            resolved.Add(new(connector.Label, connector.Name, connector.ServerUrl, connector.Description, token,
                readOnlyOnly, connector.AllowedTools.ToArray(), approval,
                grants.Where(grant => grant.ConnectorId == connector.Id).Select(grant => grant.ToolName).ToArray(), connector.Id));
        }
        return new(resolved, skills, notConnected);
    }

    private static IReadOnlyList<AgentSkillDefinition> PluginSkills(AgentConnectorEntity connector)
    {
        if (connector.Skills is null) return [];
        try { return connector.Skills.RootElement.Deserialize<AgentSkillDefinition[]>(AgentSessionSetupJson.Options) ?? []; }
        catch (global::System.Text.Json.JsonException) { return []; }
    }

    public Task RememberAsync(Guid tenantId, Guid userId, Guid connectorId, string toolName, CancellationToken cancellationToken) =>
        toolName.Length is 0 or > AgentConnectorLimits.MaxToolNameLength
            ? Task.CompletedTask
            : connectors.AddGrantAsync(new AgentConnectorToolGrantEntity
            {
                TenantId = tenantId,
                UserId = userId,
                ConnectorId = connectorId,
                ToolName = toolName
            }, cancellationToken);

    public async Task<IReadOnlyList<AgentToolGrantResponse>> ListGrantsAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken)
    {
        var grants = await connectors.ListGrantsAsync(tenantId, userId, cancellationToken);
        if (grants.Count == 0) return [];
        var names = (await connectors.ListAsync(tenantId, cancellationToken)).ToDictionary(connector => connector.Id, connector => connector.Name);
        return grants.Where(grant => names.ContainsKey(grant.ConnectorId))
            .Select(grant => new AgentToolGrantResponse(grant.Id, grant.ConnectorId, names[grant.ConnectorId], grant.ToolName, grant.CreatedAt))
            .ToArray();
    }

    public async Task<Result<bool>> RemoveGrantAsync(Guid tenantId, Guid userId, Guid grantId, CancellationToken cancellationToken)
    {
        if (!await connectors.RemoveGrantAsync(tenantId, userId, grantId, cancellationToken))
            return Result<bool>.Failure(AgentConnectorErrors.NotFound);
        await connectors.SaveChangesAsync(cancellationToken);
        return Result<bool>.Success(true);
    }

    private async Task<AppError?> ApplyAsync(AgentConnectorEntity connector, SaveAgentConnectorRequest request, bool isNew,
        CancellationToken cancellationToken)
    {
        var name = request.Name?.Trim() ?? "";
        if (name.Length == 0 || name.Length > AgentConnectorLimits.MaxNameLength) return AgentConnectorErrors.NameRequired;
        var label = request.Label?.Trim() ?? "";
        if (!Label().IsMatch(label)) return AgentConnectorErrors.InvalidLabel;
        if (await connectors.LabelExistsAsync(connector.TenantId, label, isNew ? null : connector.Id, cancellationToken))
            return AgentConnectorErrors.LabelTaken;
        var skills = (request.Skills ?? []).Select(skill => new AgentSkillDefinition(skill.Name?.Trim() ?? "", skill.Description?.Trim() ?? "",
            skill.Content?.Trim() ?? "", string.IsNullOrWhiteSpace(skill.License) ? null : skill.License.Trim())).ToArray();
        if (PluginSkillRules.Check(skills) is { } skillError)
            return new AppError(ErrorCode.VALIDATION_ERROR, skillError, ErrorType.Validation);
        // Phase 20: a plugin may carry only skills; otherwise it needs its server.
        var url = request.ServerUrl?.Trim() ?? "";
        if (url.Length == 0 ? skills.Length == 0 : !IsPublicHttpsUrl(url)) return AgentConnectorErrors.InvalidUrl;
        var description = request.Description?.Trim() ?? "";
        if (description.Length > AgentConnectorLimits.MaxDescriptionLength) return AgentConnectorErrors.DescriptionTooLong;
        if (request.Token?.Length > AgentConnectorLimits.MaxTokenLength) return AgentConnectorErrors.TokenTooLong;
        var tools = (request.AllowedTools ?? []).Select(tool => tool?.Trim() ?? "").Where(tool => tool.Length > 0)
            .Distinct(StringComparer.Ordinal).ToList();
        // Phase 19: a connector may offer all its tools; calls that change data can now wait for the person (P19-D1).
        if (tools.Count > AgentConnectorLimits.MaxAllowedTools ||
            tools.Any(tool => tool.Length > AgentConnectorLimits.MaxToolNameLength || tool.Any(char.IsWhiteSpace)))
            return AgentConnectorErrors.ToolsRequired;
        if (!Enum.IsDefined(request.ApprovalMode)) return AgentConnectorErrors.InvalidApprovalMode;
        var publisher = request.Publisher?.Trim() ?? "";
        var category = request.Category?.Trim() ?? "";
        var icon = request.IconUrl?.Trim() ?? "";
        if (publisher.Length > 100 || category.Length > 40 || (icon.Length > 0 && !IsPublicHttpsUrl(icon)))
            return AgentConnectorErrors.InvalidDetails;
        if (!Enum.IsDefined(request.AuthMode) || (request.AuthMode == AgentConnectorAuthMode.Personal && url.Length == 0))
            return AgentConnectorErrors.InvalidSignIn;

        // Phase 20 (P20-D2): "Each person" needs the server's sign-in endpoints and a client: the one the administrator
        // registered beforehand, the one Lumora registered before for this address, or a new self-registration.
        if (request.AuthMode == AgentConnectorAuthMode.Personal)
        {
            if (oauth is null || signIn?.RedirectUri is not { } redirectUri) return AgentConnectorErrors.SignInUnavailable;
            var appName = string.IsNullOrWhiteSpace(request.OAuthAppName) ? null : request.OAuthAppName.Trim().ToLowerInvariant();
            if (appName is not null && !signIn.HasApp(appName)) return AgentConnectorErrors.AppNotConfigured(appName);
            McpOAuthServer? server;
            try { server = await oauth.DiscoverAsync(url, cancellationToken); }
            catch (McpOAuthException) { server = null; }
            if (server is null) return AgentConnectorErrors.NoSignIn;
            if (appName is not null)
            {
                // Phase 22: the app registered beforehand lives in configuration; nothing secret is stored with the plugin.
                connector.OAuthAppName = appName;
                connector.OAuthClientId = null;
                connector.ProtectedOAuthClientSecret = null;
            }
            else
            {
                var keepClient = connector.OAuthAppName is null && connector.OAuthClientId is { Length: > 0 } &&
                    connector.ServerUrl == url && connector.AuthMode == AgentConnectorAuthMode.Personal;
                if (!keepClient)
                {
                    if (server.RegistrationEndpoint is not { } registration) return AgentConnectorErrors.NeedsRegisteredApp(redirectUri);
                    try
                    {
                        var client = await oauth.RegisterAsync(registration, redirectUri, $"Lumora ({name})", cancellationToken);
                        connector.OAuthClientId = client.ClientId;
                        connector.ProtectedOAuthClientSecret = client.ClientSecret is { Length: > 0 } issued ? secrets.Protect(issued) : null;
                    }
                    catch (McpOAuthException)
                    {
                        return AgentConnectorErrors.NeedsRegisteredApp(redirectUri);
                    }
                }
                connector.OAuthAppName = null;
            }
            connector.OAuthAuthorizationEndpoint = server.AuthorizationEndpoint;
            connector.OAuthTokenEndpoint = server.TokenEndpoint;
            var chosenScopes = string.Join(' ', (request.OAuthScopes ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            if (chosenScopes.Length > 1000 || chosenScopes.Any(char.IsControl)) return AgentConnectorErrors.InvalidSignIn;
            connector.OAuthScopes = chosenScopes.Length > 0 ? chosenScopes
                : server.Scopes is { Length: > 1000 } scopes ? scopes[..1000] : server.Scopes;
        }
        else
        {
            connector.OAuthAppName = null;
            connector.OAuthClientId = null;
            connector.ProtectedOAuthClientSecret = null;
            connector.OAuthAuthorizationEndpoint = null;
            connector.OAuthTokenEndpoint = null;
            connector.OAuthScopes = null;
        }

        connector.Name = name;
        connector.Label = label;
        connector.ServerUrl = url;
        connector.Description = description;
        connector.ReadOnlyOnly = request.ReadOnlyOnly;
        connector.AllowedTools = tools;
        connector.IsEnabled = request.IsEnabled;
        connector.ApprovalMode = request.ApprovalMode;
        connector.Publisher = publisher;
        connector.Category = category;
        connector.IconUrl = icon.Length == 0 ? null : icon;
        connector.AuthMode = request.AuthMode;
        connector.Skills = skills.Length == 0 ? null
            : global::System.Text.Json.JsonSerializer.SerializeToDocument(skills, AgentSessionSetupJson.Options);
        if (request.Token is { } token)
            connector.ProtectedToken = token.Trim().Length == 0 ? null : secrets.Protect(token.Trim());
        return null;
    }

    // The provider calls the server from the internet, so local and private addresses could never work.
    public static bool IsPublicHttpsUrl(string value)
    {
        if (value.Length > AgentConnectorLimits.MaxUrlLength || !Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo) || uri.IsLoopback ||
            uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
            return false;
        // A host name is checked again when connecting (PublicNetworkHandler), after DNS.
        return !IPAddress.TryParse(uri.Host.Trim('[', ']'), out var address) ||
            Lumora.Core.Application.Features.Shared.Network.NetworkAddresses.IsPublic(address);
    }

    private static AgentConnectorResponse Map(AgentConnectorEntity connector) =>
        new(connector.Id, connector.Name, connector.Label, connector.ServerUrl, connector.Description, connector.ProtectedToken is not null,
            connector.ReadOnlyOnly, connector.AllowedTools.ToArray(), connector.IsEnabled, connector.CreatedAt, connector.UpdatedAt,
            connector.ApprovalMode, connector.Publisher, connector.Category, connector.IconUrl, connector.AuthMode, connector.OAuthClientId,
            connector.ProtectedOAuthClientSecret is not null, PluginSkills(connector),
            connector.AuthMode == AgentConnectorAuthMode.Personal ? connector.OAuthScopes : null, connector.OAuthAppName);

    [GeneratedRegex("^[a-z][a-z0-9_]{0,39}$")]
    private static partial Regex Label();
}
