using System.Text.Json;
using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Application.Features.Agents.Sessions;

// What a published agent version freezes (Phase 16): the agent's behavior. Models are not frozen: people choose among
// the agent's current models per message, as before.
public sealed record AgentVersionSnapshot(
    string? Instructions,
    IReadOnlyList<string> Functions,
    // The main ontology of versions published before Phase 25; newer versions use Ontologies.
    Guid? OntologyPackId,
    Guid? OntologyPackVersionId,
    IReadOnlyList<string>? OntologyActionTypes,
    AgentSessionSetup? SessionSetup,
    // The extra ontologies of versions published between Phase 23 and Phase 25.
    IReadOnlyList<Guid>? OntologyExtraPackIds = null,
    // Phase 25: every ontology the agent works with.
    IReadOnlyList<AgentVersionOntology>? Ontologies = null)
{
    // The version's ontologies, whichever shape it was published in. Extra ontologies of the old shape gave the agent
    // no actions, so they allow none.
    public IReadOnlyList<AgentVersionOntology> OntologyList()
    {
        if (Ontologies is not null) return Ontologies;
        if (OntologyPackId is not Guid main) return [];
        return [new AgentVersionOntology(main, OntologyPackVersionId, OntologyActionTypes),
            .. (OntologyExtraPackIds ?? []).Where(id => id != main).Distinct().Select(id => new AgentVersionOntology(id, null, []))];
    }
}

public sealed record AgentVersionOntology(Guid PackId, Guid? VersionId, IReadOnlyList<string>? ActionTypes);

public static class AgentVersions
{
    public static AgentVersionSnapshot Capture(AgentEntity agent) => new(
        agent.Instructions,
        agent.OntologyFunctions.Select(function => function.FunctionApiName).ToArray(),
        null,
        null,
        null,
        AgentSessionSetupJson.Read(agent.SessionSetup),
        Ontologies: agent.Ontologies.OrderBy(item => item.Position).ThenBy(item => item.PackId)
            .Select(item => new AgentVersionOntology(item.PackId, item.VersionId, item.ActionTypes?.ToArray())).ToArray());

    public static JsonDocument Write(AgentVersionSnapshot snapshot) =>
        JsonSerializer.SerializeToDocument(snapshot, AgentSessionSetupJson.Options);

    public static AgentVersionSnapshot? Read(JsonDocument document)
    {
        try { return document.RootElement.Deserialize<AgentVersionSnapshot>(AgentSessionSetupJson.Options); }
        catch (JsonException) { return null; }
    }

    // A copy of the agent that behaves as the version (never the tracked entity, so nothing is saved back). Identity,
    // models, bindings and status stay the agent's own.
    public static AgentEntity Apply(AgentEntity agent, AgentVersionEntity version)
    {
        if (Read(version.Snapshot) is not { } snapshot) return agent;
        return new AgentEntity
        {
            Id = agent.Id,
            TenantId = agent.TenantId,
            CreatedByUserId = agent.CreatedByUserId,
            Name = agent.Name,
            Description = agent.Description,
            CategoryId = agent.CategoryId,
            Status = agent.Status,
            Visibility = agent.Visibility,
            IsPublished = agent.IsPublished,
            PublishedAt = agent.PublishedAt,
            CreatedAt = agent.CreatedAt,
            UpdatedAt = agent.UpdatedAt,
            Metadata = agent.Metadata,
            Instructions = snapshot.Instructions,
            SessionSetup = AgentSessionSetupJson.Write(snapshot.SessionSetup),
            Ontologies = snapshot.OntologyList().Select((item, position) => new AgentOntologyPackEntity
            {
                AgentId = agent.Id,
                TenantId = agent.TenantId,
                PackId = item.PackId,
                VersionId = item.VersionId,
                ActionTypes = item.ActionTypes?.ToList(),
                Position = position
            }).ToList(),
            OntologyFunctions = snapshot.Functions.Select(name => new AgentOntologyFunctionEntity
            { AgentId = agent.Id, TenantId = agent.TenantId, FunctionApiName = name }).ToList(),
            DeploymentModels = agent.DeploymentModels,
            ProviderBindings = agent.ProviderBindings,
            KnowledgeFiles = agent.KnowledgeFiles
        };
    }
}
