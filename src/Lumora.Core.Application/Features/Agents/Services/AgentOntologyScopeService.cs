using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Runtime;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Application.Features.Ontology.Packs;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Agents.Services;

public interface IAgentOntologyScopeService
{
    // Applies the requested ontologies to the agent. Null keeps the current ones; an empty list removes them.
    Task<AppError?> ApplyAsync(
        AgentEntity agent, AgentOntologyScopeRequest? scope, Guid actorUserId, CancellationToken cancellationToken);

    // What a selection would give an agent, before it is saved. Ontologies the user cannot view are left out.
    Task<Result<AgentOntologyCheckResponse>> CheckAsync(
        Guid tenantId, Guid actorUserId, AgentOntologyScopeRequest scope, CancellationToken cancellationToken);
}

/// <summary>
/// Adding an ontology, or changing its version, requires view access to it, an active pack and a published version; the
/// ontologies must combine without name conflicts. An unchanged one is always kept, so editing other agent fields never
/// fails because a pack was archived later or the editor cannot view it.
/// </summary>
public sealed class AgentOntologyScopeService(
    IOntologyPackRepository packs,
    IOntologyAccessService access,
    IOntologyModelComposer? composer = null) : IAgentOntologyScopeService
{
    public const int MaxActionTypes = 100;

    private readonly IOntologyModelComposer _composer = composer ?? new OntologyModelComposer(packs);

    public async Task<AppError?> ApplyAsync(
        AgentEntity agent, AgentOntologyScopeRequest? scope, Guid actorUserId, CancellationToken cancellationToken)
    {
        if (scope is null) return null;
        if (Validate(scope) is { } invalid) return invalid;
        var requested = scope.Packs!;

        var current = agent.Ontologies.ToDictionary(item => item.PackId);
        var changes = new List<(AgentOntologyRequest Request, List<string>? Actions, OntologyPackEntity? Pack, OntologyPackVersionEntity? Version)>();
        var changed = requested.Count != current.Count;
        foreach (var item in requested)
        {
            current.TryGetValue(item.PackId, out var existing);
            var sameVersion = existing is not null && existing.VersionId == item.VersionId;
            if (sameVersion && SameActions(existing!.ActionTypes, item.ActionTypes))
            {
                changes.Add((item, existing.ActionTypes, existing.Pack, existing.Version));
                continue;
            }
            changed = true;
            var pack = await packs.GetAsync(agent.TenantId, item.PackId, cancellationToken);
            if (pack is null) return OntologyErrors.PackNotFound;
            if (await access.AuthorizeAsync(pack, actorUserId, OntologyAccessRequirement.View, cancellationToken) is { } denied)
                return denied;
            OntologyPackVersionEntity? version = null;
            if (item.VersionId is Guid versionId)
                version = pack.Versions.FirstOrDefault(candidate => candidate.Id == versionId);
            // Only the allowed action types of a kept version change: an archived pack still allows that.
            if (!sameVersion)
            {
                if (pack.ArchivedAt is not null) return OntologyErrors.PackArchived;
                if (item.VersionId is not null)
                {
                    if (version is null) return OntologyErrors.VersionNotFound;
                    if (version.Status != OntologyPackVersionStatus.Published) return OntologyErrors.VersionNotPublished;
                }
                else if (pack.Versions.All(candidate => candidate.Status != OntologyPackVersionStatus.Published))
                {
                    return OntologyErrors.NoPublishedVersion;
                }
            }
            var actions = await CheckActionsAsync(agent.TenantId, pack, version, item.ActionTypes, cancellationToken);
            if (!actions.IsSuccess) return actions.Error;
            changes.Add((item, actions.Value, pack, version));
        }

        if (changed)
        {
            var selected = await SelectAsync(agent.TenantId,
                changes.Select(change => (change.Request.PackId, change.Request.VersionId, (IReadOnlyList<string>?)change.Actions)),
                cancellationToken);
            if (selected.Count > 1)
            {
                var combined = await _composer.CombineAsync(agent.TenantId, selected, cancellationToken);
                if (combined.Issues.FirstOrDefault() is { } issue)
                    return OntologyErrors.Invalid("ONTOLOGY_MODEL_INVALID", issue.Message, ("count", combined.Issues.Count),
                        ("issues", issue.Message));
            }
            agent.LegacyOntologyPackId = null;
            agent.LegacyOntologyPackVersionId = null;
            agent.LegacyOntologyActionTypes = null;
            agent.LegacyOntologyExtraPackIds = [];
        }

        agent.Ontologies.RemoveAll(item => requested.All(request => request.PackId != item.PackId));
        for (var position = 0; position < changes.Count; position++)
        {
            var (request, actions, pack, version) = changes[position];
            if (!current.TryGetValue(request.PackId, out var item))
            {
                item = new AgentOntologyPackEntity { TenantId = agent.TenantId, AgentId = agent.Id, PackId = request.PackId };
                agent.Ontologies.Add(item);
            }
            item.VersionId = request.VersionId;
            item.ActionTypes = actions;
            item.Position = position;
            item.Pack = pack;
            item.Version = version;
        }
        return null;
    }

    public async Task<Result<AgentOntologyCheckResponse>> CheckAsync(
        Guid tenantId, Guid actorUserId, AgentOntologyScopeRequest scope, CancellationToken cancellationToken)
    {
        if (Validate(scope) is { } invalid) return Result<AgentOntologyCheckResponse>.Failure(invalid);
        var visible = new List<(Guid, Guid?, IReadOnlyList<string>?)>();
        foreach (var item in scope.Packs!)
        {
            var pack = await packs.GetAsync(tenantId, item.PackId, cancellationToken);
            if (pack is not null &&
                await access.AuthorizeAsync(pack, actorUserId, OntologyAccessRequirement.View, cancellationToken) is null)
                visible.Add((item.PackId, item.VersionId, item.ActionTypes));
        }
        var selected = await SelectAsync(tenantId, visible, cancellationToken);
        if (selected.Count == 0) return Result<AgentOntologyCheckResponse>.Success(new([], []));
        var combined = await _composer.CombineAsync(tenantId, selected, cancellationToken);
        var context = AgentOntologyContextProvider.Compose(combined.Model, selected, combined);
        return Result<AgentOntologyCheckResponse>.Success(new(
            combined.Issues.Select(issue => issue.Message).Distinct(StringComparer.Ordinal).ToArray(), context.TruncatedPackIds));
    }

    private static AppError? Validate(AgentOntologyScopeRequest scope)
    {
        if (scope.Packs is not { } requested) return OntologyErrors.Invalid("AGENT_ONTOLOGIES_REQUIRED", "List the agent's ontologies; an empty list removes them all.");
        if (requested.Any(item => item is null || item.PackId == Guid.Empty)) return OntologyErrors.Invalid("AGENT_ONTOLOGY_ID_REQUIRED", "Every ontology needs its ID.");
        if (requested.Select(item => item.PackId).Distinct().Count() != requested.Count)
            return OntologyErrors.Invalid("AGENT_ONTOLOGY_DUPLICATE", "An ontology can be chosen only once.");
        if (requested.Count > OntologyModelComposer.MaxAgentPacks)
            return OntologyErrors.Invalid("AGENT_ONTOLOGIES_TOO_MANY", $"An agent reads at most {OntologyModelComposer.MaxAgentPacks} ontologies.", ("max", OntologyModelComposer.MaxAgentPacks));
        return null;
    }

    // The published version each entry reads; entries without one (kept although data changed underneath) are skipped.
    private async Task<List<OntologySelectedPack>> SelectAsync(Guid tenantId,
        IEnumerable<(Guid PackId, Guid? VersionId, IReadOnlyList<string>? Actions)> entries, CancellationToken cancellationToken)
    {
        var selected = new List<OntologySelectedPack>();
        foreach (var (packId, versionId, actions) in entries)
        {
            var version = versionId is Guid pinned
                ? await packs.GetPublishedVersionAsync(tenantId, pinned, cancellationToken)
                : await packs.GetLatestPublishedAsync(tenantId, packId, cancellationToken);
            if (version is null || version.PackId != packId) continue;
            selected.Add(new OntologySelectedPack(packId, version.Id, version.Number,
                AgentOntologyContextProvider.Allow(OntologyModelCodec.FromVersion(version.Pack, version), actions)));
        }
        return selected;
    }

    // Null allows every action type; otherwise each name must be an action type of the pinned version, or of the latest
    // published version when the agent follows the latest. An empty list allows none and needs no version.
    private async Task<Result<List<string>?>> CheckActionsAsync(Guid tenantId, OntologyPackEntity pack,
        OntologyPackVersionEntity? pinned, IReadOnlyList<string>? names, CancellationToken cancellationToken)
    {
        if (names is null) return Result<List<string>?>.Success(null);
        var distinct = names.Select(name => name.Trim()).Where(name => name.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        if (distinct.Count > MaxActionTypes)
            return Result<List<string>?>.Failure(OntologyErrors.Invalid("AGENT_ACTION_TYPES_TOO_MANY", $"At most {MaxActionTypes} action types can be allowed.", ("max", MaxActionTypes)));
        if (distinct.Count == 0) return Result<List<string>?>.Success(distinct);
        var target = pinned ?? pack.Versions.Where(item => item.Status == OntologyPackVersionStatus.Published)
            .OrderByDescending(item => item.Number).FirstOrDefault();
        var version = target is null ? null : await packs.GetPublishedVersionAsync(tenantId, target.Id, cancellationToken);
        if (version is null) return Result<List<string>?>.Failure(OntologyErrors.NoPublishedVersion);
        var known = OntologyModelCodec.FromVersion(version.Pack, version).ActionTypes.Select(action => action.ApiName)
            .ToHashSet(StringComparer.Ordinal);
        if (distinct.FirstOrDefault(name => !known.Contains(name)) is { } unknown)
            return Result<List<string>?>.Failure(
                OntologyErrors.Invalid("AGENT_ACTION_TYPE_UNKNOWN", $"'{unknown}' is not an action type of {pack.DisplayName} v{version.Number}.", ("actionType", unknown), ("ontology", pack.DisplayName), ("version", version.Number)));
        return Result<List<string>?>.Success(distinct);
    }

    private static bool SameActions(IReadOnlyList<string>? current, IReadOnlyList<string>? requested) =>
        current is null ? requested is null : requested is not null && current.Order(StringComparer.Ordinal).SequenceEqual(
            requested.Select(name => name.Trim()).Where(name => name.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
}
