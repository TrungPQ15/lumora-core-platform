using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Agents.Services;

/// <summary>A person's own memories of an agent (Phase 18, P18-D4): only that person lists or deletes them.</summary>
public interface IAgentMemoryService
{
    Task<IReadOnlyList<AgentMemoryResponse>> ListMineAsync(Guid tenantId, Guid userId, Guid agentId, CancellationToken cancellationToken);
    /// <summary>Deletes one memory, or all of them when id is null; returns how many were deleted.</summary>
    Task<int> DeleteMineAsync(Guid tenantId, Guid userId, Guid agentId, Guid? id, CancellationToken cancellationToken);
}

public sealed class AgentMemoryService(IAgentMemoryRepository memories) : IAgentMemoryService
{
    public async Task<IReadOnlyList<AgentMemoryResponse>> ListMineAsync(Guid tenantId, Guid userId, Guid agentId,
        CancellationToken cancellationToken) =>
        (await memories.ListAsync(tenantId, userId, agentId, cancellationToken))
            .Select(memory => new AgentMemoryResponse(memory.Id, memory.Content, memory.SessionId, memory.CreatedAt)).ToArray();

    public async Task<int> DeleteMineAsync(Guid tenantId, Guid userId, Guid agentId, Guid? id, CancellationToken cancellationToken)
    {
        var deleted = await memories.DeleteAsync(tenantId, userId, agentId, id is Guid one ? [one] : null, cancellationToken);
        await memories.SaveChangesAsync(cancellationToken);
        return deleted;
    }
}
