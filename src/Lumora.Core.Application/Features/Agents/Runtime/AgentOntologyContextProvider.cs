using Lumora.Core.Application.Features.Agents.Sessions;
using Lumora.Core.Application.Features.Ontology.Engine;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Application.Features.Ontology.Packs;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Agents.Runtime;

// VersionIds: the version read of each chosen ontology. TruncatedPackIds: packs the instructions hold only in part.
public sealed record AgentOntologyContext(IReadOnlyList<Guid> VersionIds, string Text, OntologyObjectScope Scope,
    IReadOnlyList<Guid> TruncatedPackIds);

public interface IAgentOntologyContextProvider
{
    // The ontology section for the agent's scope (each ontology's pinned version, else its latest published one), or null
    // without a scope.
    Task<AgentOntologyContext?> GetAsync(AgentEntity agent, CancellationToken cancellationToken);
}

public sealed class AgentOntologyContextProvider(
    IOntologyPackRepository packs,
    OntologyModelCache models,
    ILogger<AgentOntologyContextProvider> logger,
    IOntologyModelComposer? composer = null) : IAgentOntologyContextProvider
{
    private readonly IOntologyModelComposer _composer = composer ?? new OntologyModelComposer(packs);

    public async Task<AgentOntologyContext?> GetAsync(AgentEntity agent, CancellationToken cancellationToken)
    {
        var selected = new List<OntologySelectedPack>();
        foreach (var item in agent.Ontologies.OrderBy(item => item.Position).ThenBy(item => item.PackId))
        {
            // One light query per ontology and reply; the parsed model comes from the cache when this version was read before.
            var stamp = await packs.GetPublishedStampAsync(agent.TenantId, item.PackId, item.VersionId, cancellationToken);
            if (stamp is null)
            {
                // The scope is checked when it is saved; this only happens if data changed underneath.
                logger.LogWarning("Agent ontology has no published version. AgentId={AgentId}, PackId={PackId}", agent.Id, item.PackId);
                continue;
            }
            if (!models.TryGet(stamp.VersionId, stamp.PackUpdatedAt, out var model))
            {
                var version = await packs.GetPublishedVersionAsync(agent.TenantId, stamp.VersionId, cancellationToken);
                if (version is null) continue;
                model = OntologyModelCodec.FromVersion(version.Pack, version);
                models.Set(stamp.VersionId, stamp.PackUpdatedAt, model);
            }
            // An allow-list narrows the actions the agent sees and may propose (actions.propose checks the scope's model).
            selected.Add(new OntologySelectedPack(item.PackId, stamp.VersionId, stamp.Number, Allow(model, item.ActionTypes)));
        }
        if (selected.Count == 0) return null;

        // Conflicts were refused when the scope was saved; any that appear later leave the later definition out.
        var combined = await _composer.CombineAsync(agent.TenantId, selected, cancellationToken);
        if (combined.Issues.Count > 0)
            logger.LogWarning("Agent ontologies do not combine cleanly. AgentId={AgentId}, Issue={Issue}", agent.Id, combined.Issues[0].Message);
        // The agent's object scope (Phase 16) narrows the types and properties it may read.
        var narrowed = AgentObjectScopeNarrowing.Apply(combined.Model, AgentSessionSetupJson.Read(agent.SessionSetup)?.ObjectScope);
        var context = Compose(narrowed, selected, combined);
        var first = selected[0];
        return new AgentOntologyContext(selected.Select(pack => pack.VersionId).ToArray(), context.Text,
            new OntologyObjectScope(agent.TenantId, first.PackId, first.VersionId, narrowed, combined.TypePacks, combined.ActionPacks),
            context.TruncatedPackIds);
    }

    internal static OntologyModel Allow(OntologyModel model, IReadOnlyList<string>? allowed) => allowed is null ? model
        : model with { ActionTypes = model.ActionTypes.Where(action => allowed.Contains(action.ApiName)).ToList() };

    // One ontology reads as a single pack with what it imports; several read as one part each.
    internal static OntologyContextText Compose(OntologyModel model, IReadOnlyList<OntologySelectedPack> selected,
        OntologyComposition combined)
    {
        if (selected.Count > 1) return OntologyPackContext.ComposeMany(model, combined.Packs!, combined.NameOrigins!);
        var text = OntologyPackContext.Compose(model, selected[0].VersionNumber);
        var truncated = text.Contains(OntologyPackContext.SummaryTruncated, StringComparison.Ordinal) ||
            text.Contains(OntologyPackContext.SpecTruncated, StringComparison.Ordinal);
        return new OntologyContextText(text, truncated ? [selected[0].PackId] : []);
    }
}
