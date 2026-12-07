using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

// The append-only event log of agent sessions (Phase 16).
public interface IAgentSessionEventRepository
{
    Task<long> GetLastSequenceAsync(Guid sessionId, CancellationToken cancellationToken);

    // Added to the unit of work; the caller saves.
    void Add(AgentSessionEventEntity entity);

    Task<IReadOnlyList<AgentSessionEventEntity>> ListAsync(Guid tenantId, Guid sessionId, int limit, CancellationToken cancellationToken);
}
