using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Commands;

namespace Lumora.Core.Application.Features.Agents.Interfaces;

public interface IAgentKnowledgeFileDeletionService
{
    // Removes one knowledge entry: the provider file leaves the agent's vector store and is deleted, the entry is
    // marked Deleted, and its file is released unless another record (for example the chat attachment) still uses it.
    Task<Result> DeleteAsync(DeleteAgentKnowledgeFileCommand command, CancellationToken cancellationToken);

    // The same removal for the retention worker (no person, no membership check).
    Task<Result> DeleteForRetentionAsync(Guid tenantId, Guid agentId, Guid knowledgeFileId, CancellationToken cancellationToken);
}
