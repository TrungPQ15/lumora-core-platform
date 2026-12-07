namespace Lumora.Core.Domain.Entities;

// One ontology an agent works with (Phase 25). Every ontology of an agent counts alike: its types, links, actions,
// functions and operational spec. Position only keeps the order people chose them in.
public class AgentOntologyPackEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid AgentId { get; set; }
    public Guid PackId { get; set; }
    // A null version follows the latest published version.
    public Guid? VersionId { get; set; }
    // Action types of this ontology the agent may propose with actions.propose; null allows every action type.
    public List<string>? ActionTypes { get; set; }
    public int Position { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public AgentEntity Agent { get; set; } = null!;
    public OntologyPackEntity? Pack { get; set; }
    public OntologyPackVersionEntity? Version { get; set; }
}
