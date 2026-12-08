using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Application.Features.Agents.Interfaces;

public interface IAgentGroupService
{
    Task<Result<IReadOnlyList<AgentGroupResponse>>> ListAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken);

    Task<Result<AgentGroupResponse>> GetAsync(Guid tenantId, Guid userId, Guid groupId, CancellationToken cancellationToken);

    Task<Result<AgentGroupResponse>> CreateAsync(
        Guid tenantId, Guid userId, SaveAgentGroupRequest request, CancellationToken cancellationToken);

    Task<Result<AgentGroupResponse>> UpdateAsync(
        Guid tenantId, Guid userId, Guid groupId, SaveAgentGroupRequest request, CancellationToken cancellationToken);

    Task<Result> DeleteAsync(Guid tenantId, Guid userId, Guid groupId, CancellationToken cancellationToken);
}

public interface IAgentGroupConversationService
{
    // The steps of a member's traced reply (Phase 8 P6.1).
    Task<Result<AgentChatRunResponse>> GetRunAsync(
        Guid tenantId, Guid userId, Guid groupId, Guid conversationId, Guid runId, CancellationToken cancellationToken);

    Task<Result<AgentChatPageResponse<AgentGroupConversationResponse>>> ListConversationsAsync(
        Guid tenantId, Guid userId, Guid groupId, string? cursor, int pageSize, CancellationToken cancellationToken);

    Task<Result<AgentGroupConversationResponse>> UpdateConversationAsync(
        Guid tenantId, Guid userId, Guid groupId, Guid conversationId, UpdateAgentGroupConversationRequest request,
        CancellationToken cancellationToken);

    Task<Result> DeleteConversationAsync(
        Guid tenantId, Guid userId, Guid groupId, Guid conversationId, CancellationToken cancellationToken);

    /// <summary>Soft-deletes every conversation of an owned group (stopping active runs) and keeps the group.</summary>
    Task<Result<int>> DeleteAllConversationsAsync(
        Guid tenantId, Guid userId, Guid groupId, CancellationToken cancellationToken);

    Task<Result<AgentChatPageResponse<AgentGroupMessageResponse>>> ListMessagesAsync(
        Guid tenantId, Guid userId, Guid groupId, Guid conversationId, string? cursor, int pageSize,
        CancellationToken cancellationToken);

    Task<Result<AgentGroupStateResponse>> GetStateAsync(
        Guid tenantId, Guid userId, Guid groupId, Guid conversationId, long afterSequence,
        CancellationToken cancellationToken);

    Task<Result<SendAgentGroupMessageResponse>> SendAsync(
        Guid tenantId, Guid userId, Guid groupId, SendAgentGroupMessageRequest request, CancellationToken cancellationToken);

    Task<Result<AgentGroupRunResponse>> StopAsync(
        Guid tenantId, Guid userId, Guid groupId, Guid conversationId, Guid runId, CancellationToken cancellationToken);

    Task<Result<AgentGroupRunResponse>> RetryAsync(
        Guid tenantId, Guid userId, Guid groupId, Guid conversationId, Guid runId, CancellationToken cancellationToken);
}

/// <summary>Group chat files reuse the direct chat upload rules and private blob storage.</summary>
public interface IAgentGroupAttachmentService
{
    Task<Result<ChatAttachmentUploadResponse>> CreateAsync(
        Guid tenantId, Guid userId, Guid groupId, CreateAgentGroupAttachmentRequest request, CancellationToken cancellationToken);

    Task<Result<ChatAttachmentResponse>> VerifyAsync(
        Guid tenantId, Guid userId, Guid groupId, Guid attachmentId, CancellationToken cancellationToken);

    Task<Result<ChatAttachmentContent>> DownloadAsync(
        Guid tenantId, Guid userId, Guid groupId, Guid attachmentId, CancellationToken cancellationToken);

    /// <summary>A short-lived read-only link to the file, with the same checks as the download.</summary>
    Task<Result<ChatAttachmentLink>> LinkAsync(
        Guid tenantId, Guid userId, Guid groupId, Guid attachmentId, CancellationToken cancellationToken);

    /// <summary>Deletes an unsent draft; files already attached to a message are removed with their conversation.</summary>
    Task<Result> DeleteAsync(
        Guid tenantId, Guid userId, Guid groupId, Guid attachmentId, CancellationToken cancellationToken);

    /// <summary>Loads verified, unsent drafts for a message; the caller attaches them in the message save.</summary>
    Task<Result<IReadOnlyList<AgentGroupAttachmentEntity>>> PrepareAsync(
        Guid tenantId, Guid userId, Guid groupId, Guid? conversationId, IReadOnlyList<Guid>? attachmentIds,
        CancellationToken cancellationToken);

    Task DeleteForConversationsAsync(
        Guid tenantId, Guid groupId, IReadOnlyCollection<Guid> conversationIds, CancellationToken cancellationToken);

    Task DeleteForGroupAsync(Guid tenantId, Guid groupId, CancellationToken cancellationToken);
}

/// <summary>Announces queued group runs on their queue (a message, not polling); the resume job covers a lost message.</summary>
public interface IAgentGroupRunSignal
{
    void Notify();
}

/// <summary>Announces chat cleanup work on its queue (after a deletion); the resume job covers retries.</summary>
public interface IChatCleanupSignal
{
    void Notify();
}

/// <summary>Live link between a run processor and its lease heartbeat.</summary>
public interface IAgentGroupRunMonitor
{
    /// <summary>Cancelled when the user requested stop or the lease was lost.</summary>
    CancellationToken Interrupted { get; }

    bool StopRequested { get; }

    bool LeaseLost { get; }

    void Report(Guid? activeAgentId, string? partialContent);

    /// <summary>Serializes final step saves with heartbeat writes so stale progress never overwrites a saved step.</summary>
    Task<IDisposable> LockAsync(CancellationToken cancellationToken);
}

public interface IAgentGroupRunProcessor
{
    Task ProcessAsync(Guid runId, string leaseOwner, IAgentGroupRunMonitor monitor, CancellationToken cancellationToken);

    /// <summary>Marks a still-owned run failed after an unexpected error so it is not reclaimed forever.</summary>
    Task FailUnexpectedAsync(Guid runId, string leaseOwner, IAgentGroupRunMonitor monitor, CancellationToken cancellationToken);
}
