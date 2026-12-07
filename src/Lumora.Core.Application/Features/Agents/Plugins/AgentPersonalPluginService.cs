using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Sessions;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Agents.Plugins;

/// <summary>An agent a person can chat with, the plugins built into it and whether it takes the person's own.</summary>
public sealed record AgentPluginUse(string AgentName, IReadOnlyList<Guid> PluginIds, bool AcceptsPersonal = false);

/// <summary>
/// Each person's own plugins: they add them from the ones the workspace supports, turn them on and off (up to the
/// workspace's limit) and decide this way what their direct chats may reach.
/// </summary>
public interface IAgentPersonalPluginService
{
    Task<AgentPersonalPluginsResponse> ListAsync(Guid tenantId, Guid userId, IReadOnlyList<AgentPluginUse> agents,
        CancellationToken cancellationToken);
    /// <summary>Adds the plugin, turned on when the limit allows; the value says whether it is on.</summary>
    Task<Result<bool>> AddAsync(Guid tenantId, Guid userId, Guid connectorId, CancellationToken cancellationToken);
    /// <summary>Turns a plugin on or off, one the person added or one an agent brings.</summary>
    Task<Result<bool>> SetOnAsync(Guid tenantId, Guid userId, Guid connectorId, bool on, CancellationToken cancellationToken);
    /// <summary>Takes the plugin out of the person's list and deletes their sign-in to it.</summary>
    Task<Result<bool>> RemoveAsync(Guid tenantId, Guid userId, Guid connectorId, CancellationToken cancellationToken);
    /// <summary>
    /// The plugins of one direct-chat turn: the agent's own that the person has not turned off, then, where the agent
    /// accepts personal plugins, the person's added ones that are on, up to the limit. Labels in keepLabels stay even
    /// when off.
    /// </summary>
    Task<IReadOnlyList<Guid>> ForTurnAsync(Guid tenantId, Guid userId, AgentSessionSetup? setup,
        IReadOnlyCollection<string>? keepLabels, CancellationToken cancellationToken);
    /// <summary>
    /// The chat's "@" picker: the plugins of the agent version this conversation runs (the latest published one for a
    /// new conversation), then the person's own where that version accepts them.
    /// </summary>
    Task<IReadOnlyList<AgentChatPluginResponse>> ListForChatAsync(Guid tenantId, Guid userId, Guid agentId, Guid? sessionId,
        CancellationToken cancellationToken);
}

public static class AgentPersonalPluginErrors
{
    public static readonly AppError NotSupported = new("AGENT_PERSONAL_PLUGIN_NOT_SUPPORTED",
        "This workspace does not offer that plugin.", ErrorType.NotFound);
    public static readonly AppError TurnedOff = new("AGENT_PERSONAL_PLUGIN_TURNED_OFF",
        "This workspace has turned personal plugins off.", ErrorType.Validation);
    public static AppError LimitReached(int limit) => new AppError("AGENT_PERSONAL_PLUGIN_LIMIT_REACHED",
        $"You can have at most {limit} plugins on. Turn one off first.", ErrorType.Validation).WithValues(("limit", limit));
}

public sealed class AgentPersonalPluginService(
    IAgentConnectorRepository connectors,
    ITenantAgentSettingsRepository settings,
    IAgentPluginSignIn signIn,
    IAgentRepository agents,
    IAgentChatSessionRepository sessions,
    IAgentVersionRepository? versions = null) : IAgentPersonalPluginService
{
    public async Task<AgentPersonalPluginsResponse> ListAsync(Guid tenantId, Guid userId, IReadOnlyList<AgentPluginUse> uses,
        CancellationToken cancellationToken)
    {
        var supported = await SupportedAsync(tenantId, cancellationToken);
        var choices = (await connectors.ListPersonPluginsAsync(tenantId, userId, cancellationToken))
            .ToDictionary(choice => choice.ConnectorId);
        var signedIn = (await connectors.ListUserTokensAsync(tenantId, userId, cancellationToken))
            .Select(token => token.ConnectorId).ToHashSet();
        var accepting = uses.Where(use => use.AcceptsPersonal).ToArray();
        var items = supported.Select(connector =>
        {
            var choice = choices.GetValueOrDefault(connector.Id);
            var usedBy = uses.Where(use => use.PluginIds.Contains(connector.Id)).Select(use => use.AgentName)
                .Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
            // A built-in plugin is worth adding only where an agent that takes own plugins does not have it.
            return new AgentPersonalPluginResponse(connector.Id, connector.Name, connector.Publisher, connector.IconUrl,
                connector.Description, connector.AuthMode == AgentConnectorAuthMode.Personal, signedIn.Contains(connector.Id),
                choice?.IsAdded == true, choice?.IsOn ?? true, usedBy,
                usedBy.Length == 0 || accepting.Any(use => !use.PluginIds.Contains(connector.Id)));
        }).ToArray();
        return new(await settings.GetPersonalPluginLimitAsync(tenantId, cancellationToken),
            items.Count(item => item.Added && item.On), items,
            accepting.Select(use => use.AgentName).Order(StringComparer.CurrentCultureIgnoreCase).ToArray());
    }

    public async Task<Result<bool>> AddAsync(Guid tenantId, Guid userId, Guid connectorId, CancellationToken cancellationToken)
    {
        var supported = await SupportedAsync(tenantId, cancellationToken);
        if (supported.All(connector => connector.Id != connectorId))
            return Result<bool>.Failure(AgentPersonalPluginErrors.NotSupported);
        var limit = await settings.GetPersonalPluginLimitAsync(tenantId, cancellationToken);
        if (limit == 0) return Result<bool>.Failure(AgentPersonalPluginErrors.TurnedOff);

        var choice = await connectors.GetPersonPluginAsync(userId, connectorId, cancellationToken);
        if (choice?.IsAdded == true) return Result<bool>.Success(choice.IsOn);
        var on = await OnCountAsync(tenantId, userId, supported, connectorId, cancellationToken) < limit;
        if (choice is null)
        {
            choice = new AgentPersonPluginEntity { TenantId = tenantId, UserId = userId, ConnectorId = connectorId };
            await connectors.AddPersonPluginAsync(choice, cancellationToken);
        }
        choice.IsAdded = true;
        choice.IsOn = on;
        choice.UpdatedAt = DateTime.UtcNow;
        await connectors.SaveChangesAsync(cancellationToken);
        return Result<bool>.Success(on);
    }

    public async Task<Result<bool>> SetOnAsync(Guid tenantId, Guid userId, Guid connectorId, bool on,
        CancellationToken cancellationToken)
    {
        var supported = await SupportedAsync(tenantId, cancellationToken);
        if (supported.All(connector => connector.Id != connectorId))
            return Result<bool>.Failure(AgentPersonalPluginErrors.NotSupported);
        var choice = await connectors.GetPersonPluginAsync(userId, connectorId, cancellationToken);

        if (choice?.IsAdded != true)
        {
            // A plugin only an agent brings: on is the default, so only "off" is kept. No limit applies.
            if (on)
            {
                if (choice is not null) connectors.RemovePersonPlugin(choice);
            }
            else if (choice is null)
            {
                await connectors.AddPersonPluginAsync(new AgentPersonPluginEntity
                {
                    TenantId = tenantId,
                    UserId = userId,
                    ConnectorId = connectorId
                }, cancellationToken);
            }
            await connectors.SaveChangesAsync(cancellationToken);
            return Result<bool>.Success(on);
        }

        if (choice.IsOn == on) return Result<bool>.Success(on);
        if (on)
        {
            var limit = await settings.GetPersonalPluginLimitAsync(tenantId, cancellationToken);
            if (limit == 0) return Result<bool>.Failure(AgentPersonalPluginErrors.TurnedOff);
            if (await OnCountAsync(tenantId, userId, supported, connectorId, cancellationToken) >= limit)
                return Result<bool>.Failure(AgentPersonalPluginErrors.LimitReached(limit));
        }
        choice.IsOn = on;
        choice.UpdatedAt = DateTime.UtcNow;
        await connectors.SaveChangesAsync(cancellationToken);
        return Result<bool>.Success(on);
    }

    public async Task<Result<bool>> RemoveAsync(Guid tenantId, Guid userId, Guid connectorId, CancellationToken cancellationToken)
    {
        var choice = await connectors.GetPersonPluginAsync(userId, connectorId, cancellationToken);
        if (choice is null || choice.TenantId != tenantId) return Result<bool>.Failure(AgentPersonalPluginErrors.NotSupported);
        if (await connectors.GetUserTokenAsync(userId, connectorId, cancellationToken) is not null &&
            await signIn.DisconnectAsync(tenantId, userId, connectorId, cancellationToken) is { IsSuccess: false } failed)
            return failed;
        connectors.RemovePersonPlugin(choice);
        await connectors.SaveChangesAsync(cancellationToken);
        return Result<bool>.Success(true);
    }

    public async Task<IReadOnlyList<Guid>> ForTurnAsync(Guid tenantId, Guid userId, AgentSessionSetup? setup,
        IReadOnlyCollection<string>? keepLabels, CancellationToken cancellationToken)
    {
        var builtIn = setup?.ConnectorList ?? [];
        var personal = setup?.PersonalPlugins == true;
        if (builtIn.Count == 0 && !personal) return [];

        var choices = await connectors.ListPersonPluginsAsync(tenantId, userId, cancellationToken);
        var off = choices.Where(choice => !choice.IsOn).Select(choice => choice.ConnectorId).ToHashSet();
        if (keepLabels is { Count: > 0 } && off.Count > 0)
        {
            var kept = (await connectors.ListAsync(tenantId, cancellationToken))
                .Where(connector => keepLabels.Contains(connector.Label)).Select(connector => connector.Id);
            off.ExceptWith(kept);
        }
        var chosen = builtIn.Where(id => !off.Contains(id)).ToList();
        if (!personal) return chosen;

        chosen.AddRange(await OwnOnAsync(tenantId, userId, choices, builtIn, chosen, cancellationToken));
        return chosen;
    }

    public async Task<IReadOnlyList<AgentChatPluginResponse>> ListForChatAsync(Guid tenantId, Guid userId, Guid agentId,
        Guid? sessionId, CancellationToken cancellationToken)
    {
        var agent = await agents.GetByIdForTenantAsync(agentId, tenantId, cancellationToken);
        if (agent is null) return [];
        // The same version rule as a turn: a conversation keeps the version it started on.
        var session = sessionId is Guid id
            ? await sessions.GetByIdForTenantUserAndAgentAsync(id, tenantId, userId, agentId, cancellationToken, false)
            : null;
        var version = versions is null ? null
            : session?.AgentVersionId is Guid pinned ? await versions.GetAsync(tenantId, pinned, cancellationToken)
            : session is null ? await versions.GetLatestAsync(tenantId, agentId, cancellationToken) : null;
        if (version is not null) agent = AgentVersions.Apply(agent, version);
        var setup = AgentSessionSetupJson.Read(agent.SessionSetup);

        var builtIn = setup?.ConnectorList ?? [];
        var choices = await connectors.ListPersonPluginsAsync(tenantId, userId, cancellationToken);
        var off = choices.Where(choice => !choice.IsOn).Select(choice => choice.ConnectorId).ToHashSet();
        // An agent that does not take own plugins still lists them, so the person sees why they cannot be picked.
        var own = await OwnOnAsync(tenantId, userId, choices, builtIn, builtIn.Where(item => !off.Contains(item)).ToArray(),
            cancellationToken);
        var blocked = setup?.PersonalPlugins != true;
        var listed = await signIn.ListForChatAsync(tenantId, userId, [.. builtIn, .. own], cancellationToken);
        return listed.Select(plugin =>
        {
            var personal = own.Contains(plugin.ConnectorId);
            var turnedOff = off.Contains(plugin.ConnectorId);
            return plugin with
            {
                Personal = personal,
                Off = turnedOff,
                Blocked = personal && blocked,
                Ready = plugin.Ready && !turnedOff && !(personal && blocked)
            };
        }).ToArray();
    }

    // The person's added plugins that are on and still supported, beyond the agent's own: the longest-on first, at most
    // the workspace's limit, and no more servers than the turn has places left after the agent's (builtInUsed).
    private async Task<IReadOnlyList<Guid>> OwnOnAsync(Guid tenantId, Guid userId, IReadOnlyList<AgentPersonPluginEntity> choices,
        IReadOnlyList<Guid> builtIn, IReadOnlyList<Guid> builtInUsed, CancellationToken cancellationToken)
    {
        var wanted = choices.Where(choice => choice.IsAdded && choice.IsOn).OrderBy(choice => choice.UpdatedAt)
            .Select(choice => choice.ConnectorId).ToArray();
        if (wanted.Length == 0) return [];
        var supported = (await SupportedAsync(tenantId, cancellationToken)).ToDictionary(connector => connector.Id);
        var limit = await settings.GetPersonalPluginLimitAsync(tenantId, cancellationToken);
        var signedIn = (await connectors.ListUserTokensAsync(tenantId, userId, cancellationToken))
            .Select(token => token.ConnectorId).ToHashSet();
        // A plugin still waiting for the person's sign-in sends no server.
        bool SendsServer(Guid id) => supported.TryGetValue(id, out var connector) && connector.ServerUrl.Length > 0 &&
            (connector.AuthMode != AgentConnectorAuthMode.Personal || signedIn.Contains(id));
        var places = AgentConnectorLimits.MaxServersPerTurn - builtInUsed.Count(SendsServer);
        var own = new List<Guid>();
        foreach (var id in wanted.Where(supported.ContainsKey).Take(Math.Min(limit, AgentConnectorLimits.MaxPersonalOn)))
        {
            // The agent's own already has its place.
            if (builtIn.Contains(id) || (SendsServer(id) && places-- <= 0)) continue;
            own.Add(id);
        }
        return own;
    }

    private async Task<int> OnCountAsync(Guid tenantId, Guid userId, IReadOnlyList<AgentConnectorEntity> supported, Guid except,
        CancellationToken cancellationToken) =>
        (await connectors.ListPersonPluginsAsync(tenantId, userId, cancellationToken))
            .Count(choice => choice.IsAdded && choice.IsOn && choice.ConnectorId != except &&
                supported.Any(connector => connector.Id == choice.ConnectorId));

    // Every enabled plugin of the workspace is one it supports.
    private async Task<IReadOnlyList<AgentConnectorEntity>> SupportedAsync(Guid tenantId, CancellationToken cancellationToken) =>
        (await connectors.ListAsync(tenantId, cancellationToken)).Where(connector => connector.IsEnabled).ToArray();
}
