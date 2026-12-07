using System.Text.Json;

namespace Lumora.Core.Domain.Entities;

// One entry of a session's append-only event log (Phase 16, after Palantir's Agent Stack): what happened, in order, and
// who did it. Messages, runs and proposals keep their own tables; an event refers to them by id in its payload.
public class AgentSessionEventEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid SessionId { get; set; }
    public long Sequence { get; set; }
    // Stable type name, for example "session.started", "message.user", "clarification.asked", "output.returned".
    public string Type { get; set; } = string.Empty;
    // Person, Agent, Automation or System.
    public string Actor { get; set; } = string.Empty;
    public Guid? ActorUserId { get; set; }
    public Guid? RunId { get; set; }
    // Bounded, typed per event type; never prompts or full file contents.
    public JsonDocument? Payload { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
