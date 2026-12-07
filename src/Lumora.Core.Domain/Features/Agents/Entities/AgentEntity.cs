using Lumora.Core.Domain.Enums;
using System.Text.Json;

namespace Lumora.Core.Domain.Entities;

public class AgentEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    // Cleared when the creator is deleted: the agent stays with the tenant.
    public Guid? CreatedByUserId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    /// <summary>The tenant category the agent is filed under; null when uncategorized.</summary>
    public Guid? CategoryId { get; set; }
    public TenantAgentCategoryEntity? Category { get; set; }
    public string? Instructions { get; set; }
    public AgentStatus Status { get; set; } = AgentStatus.Draft;
    public AgentVisibility Visibility { get; set; } = AgentVisibility.Private;
    public bool IsPublished { get; set; }
    public DateTime? PublishedAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ArchivedAt { get; set; }
    public DateTime? DeletionStartedAt { get; set; }
    public JsonDocument? Metadata { get; set; }
    // Session setup (Phase 16, P1): inputs, pre-computed variables, initial user message and the object types and
    // properties the agent may read. Shape: AgentSessionSetup in the Application layer; null when none is set.
    public JsonDocument? SessionSetup { get; set; }


    public List<AgentKnowledgeFileEntity> KnowledgeFiles { get; set; } = [];

    public List<IngestionJobEntity> IngestionJobs { get; set; } = [];

    // The ontologies the agent works with, all alike (Phase 25).
    public List<AgentOntologyPackEntity> Ontologies { get; set; } = [];

    // Before Phase 25 an agent had one main ontology and extra ones. These columns keep that data until a later
    // migration drops them; nothing reads them, and they are cleared when the agent's ontologies change.
    public Guid? LegacyOntologyPackId { get; set; }
    public Guid? LegacyOntologyPackVersionId { get; set; }
    public List<string>? LegacyOntologyActionTypes { get; set; }
    public List<Guid> LegacyOntologyExtraPackIds { get; set; } = [];

    public List<AgentOntologyFunctionEntity> OntologyFunctions { get; set; } = [];

    public List<AgentDeploymentModelEntity> DeploymentModels { get; set; } = [];

    public List<AgentProviderBindingEntity> ProviderBindings { get; set; } = [];

}