using System.Text.Json;

namespace Lumora.Core.Domain.Entities;

// A published, immutable version of an agent (Phase 16, after Palantir's Agent Stack): its instructions, models,
// functions, ontology scope and session setup at publish time. Sessions pin the version they started with, so editing
// the agent never changes an open session; a new version is used by new sessions or when the person switches.
public class AgentVersionEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid AgentId { get; set; }
    public int Number { get; set; }
    // AgentVersionSnapshot (Application layer).
    public JsonDocument Snapshot { get; set; } = null!;
    public Guid PublishedByUserId { get; set; }
    public DateTime PublishedAt { get; set; } = DateTime.UtcNow;
}
