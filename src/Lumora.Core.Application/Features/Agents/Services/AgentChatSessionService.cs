using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Agents.Services;

public sealed class AgentChatSessionService(
    IAgentChatSessionRepository sessions,
    IAgentChatAttachmentService attachments,
    IAgentProviderResourceCleanupService providerResources,
    IUnitOfWork unitOfWork,
    IChatCleanupSignal cleanupSignal,
    ILogger<AgentChatSessionService> logger) : IAgentChatSessionService
{
    // Up to this many threads are cleaned up inside the request; larger deletions return at once and the cleanup
    // worker finishes them (it also retries anything that failed here).
    public const int InlineCleanupSessions = 5;

    public async Task<Result<AgentChatSessionResponse>> UpdateAsync(Guid tenantId, Guid userId, Guid agentId,
        Guid sessionId, UpdateChatSessionRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Title) || request.Title.Trim().Length > 200 ||
            request.Title.Any(char.IsControl) || request.Status is not (AgentChatSessionStatus.Active or AgentChatSessionStatus.Archived))
            return Result<AgentChatSessionResponse>.Failure(AgentChatErrors.InvalidSessionUpdate);
        var session = await sessions.GetByIdForTenantUserAndAgentAsync(
            sessionId, tenantId, userId, agentId, cancellationToken, false);
        if (session is null) return Result<AgentChatSessionResponse>.Failure(AgentChatErrors.SessionNotFound);
        session.Title = request.Title.Trim();
        session.Status = request.Status;
        session.ArchivedAt = request.Status == AgentChatSessionStatus.Archived ? DateTime.UtcNow : null;
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<AgentChatSessionResponse>.Success(new(session.Id, session.Title, session.CreatedAt,
            session.UpdatedAt, session.AiModelDeploymentId, session.Status));
    }

    public async Task<Result<bool>> DeleteAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid sessionId, CancellationToken cancellationToken)
    {
        var session = await sessions.GetByIdForTenantUserAndAgentAsync(sessionId, tenantId, userId, agentId, cancellationToken);
        if (session is null) return Result<bool>.Failure(AgentChatErrors.SessionNotFound);
        MarkDeleted(session, DateTime.UtcNow);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await CleanupOrHandOffAsync([session]);
        return Result<bool>.Success(true);
    }

    public async Task<Result<int>> DeleteAllAsync(
        Guid tenantId, Guid userId, Guid agentId, CancellationToken cancellationToken)
    {
        var owned = await sessions.ListUndeletedForUserAsync(tenantId, userId, agentId, cancellationToken);
        var now = DateTime.UtcNow;
        foreach (var session in owned) MarkDeleted(session, now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await CleanupOrHandOffAsync(owned);
        return Result<int>.Success(owned.Count);
    }

    private static void MarkDeleted(AgentChatSessionEntity session, DateTime now)
    {
        session.Status = AgentChatSessionStatus.Deleted;
        session.DeletedAt = now;
        // Equal to DeletedAt until a cleanup attempt fails (the worker's retry clock).
        session.UpdatedAt = now;
        foreach (var message in session.Messages) message.DeletedAt = now;
        foreach (var run in session.Runs) run.DeletedAt = now;
        // Mark owned blobs for retry before committing the deletion, so cancellation cannot orphan cleanup.
        foreach (var attachment in session.Attachments)
        {
            attachment.DeletedAt = now;
            attachment.Status = AgentChatAttachmentStatus.Deleted;
            attachment.CleanupPending = true;
        }
    }

    private async Task CleanupOrHandOffAsync(IReadOnlyList<AgentChatSessionEntity> deleted)
    {
        if (deleted.Count == 0) return;
        if (deleted.Count > InlineCleanupSessions)
        {
            cleanupSignal.Notify();
            return;
        }
        await CleanupAsync(deleted);
    }

    // Runs after the deletion is committed, so it does not use the request's token: a client that
    // disconnects must not leave provider data behind. Failures stay pending for the cleanup worker.
    private async Task CleanupAsync(IReadOnlyList<AgentChatSessionEntity> deleted)
    {
        var owner = deleted[0];
        await attachments.DeleteForSessionsAsync(owner.TenantId, owner.UserId, owner.AgentId,
            deleted.Select(session => session.Id).ToArray(), CancellationToken.None);

        using var timeout = new CancellationTokenSource(AgentChatAttachmentService.CleanupTimeout);
        var conversations = deleted.Where(session => !string.IsNullOrWhiteSpace(session.ProviderConversationId))
            .Select(session => (session.Id, session.AgentId, session.ProviderConversationId)).ToArray();
        var done = new global::System.Collections.Concurrent.ConcurrentBag<Guid>();
        await Parallel.ForEachAsync(conversations,
            new ParallelOptions { MaxDegreeOfParallelism = AgentChatAttachmentService.CleanupConcurrency },
            async (conversation, _) =>
            {
                bool deletedConversation;
                try
                {
                    deletedConversation = await providerResources.DeleteConversationAsync(
                        conversation.ProviderConversationId, timeout.Token);
                }
                catch (OperationCanceledException)
                {
                    deletedConversation = false;
                }
                if (deletedConversation) done.Add(conversation.Id);
                else
                    logger.LogWarning("Provider conversation cleanup failed. SessionId={SessionId}, AgentId={AgentId}",
                        conversation.Id, conversation.AgentId);
            });
        // An empty conversation id means nothing is left at the provider; the rest stay for the worker.
        if (done.IsEmpty) return;
        foreach (var session in deleted.Where(session => done.Contains(session.Id))) session.ProviderConversationId = string.Empty;
        try
        {
            await unitOfWork.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning("Operation {Operation} failed. ErrorType={ErrorType}", "RecordConversationCleanup", exception.GetType().Name);
        }
    }
}
