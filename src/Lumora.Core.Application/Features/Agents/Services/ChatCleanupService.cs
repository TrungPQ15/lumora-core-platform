using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Agents.Services;

public interface IChatCleanupService
{
    // One pass over what deleted chats left behind: provider conversations, and attachments still pending cleanup.
    // Returns how many items were handled (0 when nothing waits).
    Task<int> RunPendingAsync(CancellationToken cancellationToken);
}

public sealed class ChatCleanupService(
    IAgentChatSessionRepository sessions,
    IAgentChatAttachmentRepository attachmentRows,
    IAgentChatAttachmentService attachments,
    IAgentProviderResourceCleanupService providerResources,
    IUnitOfWork unitOfWork,
    TimeProvider clock,
    ILogger<ChatCleanupService> logger) : IChatCleanupService
{
    public const int BatchSize = 50;
    public static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(5);

    public async Task<int> RunPendingAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var handled = 0;
        foreach (var session in await sessions.ListConversationCleanupAsync(now - RetryDelay, BatchSize, cancellationToken))
        {
            bool deleted;
            try
            {
                deleted = await providerResources.DeleteConversationAsync(session.ProviderConversationId, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                deleted = false;
            }
            if (deleted) session.ProviderConversationId = string.Empty;
            else
                logger.LogWarning("Provider conversation cleanup failed; it is retried later. SessionId={SessionId}, AgentId={AgentId}",
                    session.Id, session.AgentId);
            // The retry clock: a failure waits RetryDelay before the next attempt.
            session.UpdatedAt = now;
            handled++;
        }
        if (handled > 0) await unitOfWork.SaveChangesAsync(cancellationToken);

        foreach (var (tenantId, userId, agentId) in await attachmentRows.ListPendingCleanupOwnersAsync(now, BatchSize, cancellationToken))
            handled += (await attachments.CleanupAsync(tenantId, userId, agentId, cancellationToken)).Value;
        return handled;
    }
}
