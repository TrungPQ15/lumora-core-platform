using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

public enum AgentGroupSaveOutcome
{
    Saved,
    DuplicateClientRequest,
    ActiveRunExists
}

public sealed record AgentGroupLeaseState(bool Owned, bool StopRequested);

public interface IAgentGroupRepository
{
    Task AddGroupAsync(AgentGroupEntity group, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AgentGroupEntity>> ListForOwnerAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Tracked group with members and each member's agent, models and deployments.</summary>
    Task<AgentGroupEntity?> GetForOwnerAsync(Guid groupId, Guid tenantId, Guid userId, CancellationToken cancellationToken = default);

    Task<AgentGroupEntity?> GetForRunAsync(Guid groupId, Guid tenantId, CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<Guid, DateTime>> GetLastActivityAsync(
        Guid tenantId, Guid userId, IReadOnlyCollection<Guid> groupIds, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AgentEntity>> GetAgentsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> agentIds, CancellationToken cancellationToken = default);

    /// <summary>Number of indexed (searchable) knowledge files per agent; agents without any are omitted.</summary>
    Task<IReadOnlyDictionary<Guid, int>> CountIndexedKnowledgeFilesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> agentIds, CancellationToken cancellationToken = default);

    void RemoveMember(AgentGroupMemberEntity member);

    Task<IReadOnlyList<AgentGroupConversationEntity>> ListConversationsAsync(
        Guid tenantId, Guid userId, Guid groupId, DateTime? before, Guid? beforeId, int take,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AgentGroupConversationEntity>> ListConversationsForGroupAsync(
        Guid tenantId, Guid groupId, CancellationToken cancellationToken = default);

    Task<AgentGroupConversationEntity?> GetConversationAsync(
        Guid conversationId, Guid groupId, Guid tenantId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Includes soft-deleted conversations so the worker can stop runs that lost their conversation.</summary>
    Task<AgentGroupConversationEntity?> GetConversationForRunAsync(
        Guid conversationId, Guid tenantId, CancellationToken cancellationToken = default);

    Task AddConversationAsync(AgentGroupConversationEntity conversation, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AgentGroupMessageEntity>> ListMessagesBeforeAsync(
        Guid tenantId, Guid conversationId, long? beforeSequence, int take, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AgentGroupMessageEntity>> ListMessagesAfterAsync(
        Guid tenantId, Guid conversationId, long afterSequence, int take, CancellationToken cancellationToken = default);

    Task<AgentGroupMessageEntity?> GetMessageByClientRequestIdAsync(
        Guid tenantId, Guid clientRequestId, CancellationToken cancellationToken = default);

    Task<bool> HasUserMessageAfterAsync(
        Guid tenantId, Guid conversationId, long sequence, CancellationToken cancellationToken = default);

    Task AddMessageAsync(AgentGroupMessageEntity message, CancellationToken cancellationToken = default);

    Task<AgentGroupRunEntity?> GetActiveRunAsync(Guid tenantId, Guid conversationId, CancellationToken cancellationToken = default);

    Task<AgentGroupRunEntity?> GetLatestRunAsync(Guid tenantId, Guid conversationId, CancellationToken cancellationToken = default);

    Task<AgentGroupRunEntity?> GetRunAsync(Guid runId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AgentGroupRunEntity>> ListActiveRunsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> conversationIds, CancellationToken cancellationToken = default);

    Task AddRunAsync(AgentGroupRunEntity run, CancellationToken cancellationToken = default);

    Task<AgentGroupParticipantEntity?> GetParticipantAsync(
        Guid tenantId, Guid conversationId, Guid agentId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<string>> ListProviderConversationIdsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> conversationIds, CancellationToken cancellationToken = default);

    Task AddParticipantAsync(AgentGroupParticipantEntity participant, CancellationToken cancellationToken = default);

    Task AddUsageAsync(AiUsageRecordEntity usage, CancellationToken cancellationToken = default);

    /// <summary>
    /// Assigns the next conversation sequence numbers to <paramref name="appended"/> and saves every pending change,
    /// retrying when another writer advanced the conversation first.
    /// </summary>
    Task<AgentGroupSaveOutcome> SaveAsync(
        AgentGroupConversationEntity? conversation,
        IReadOnlyList<AgentGroupMessageEntity> appended,
        CancellationToken cancellationToken = default);

    void DiscardChanges();
}

/// <summary>Atomic run leasing for background workers; each call must use its own database context.</summary>
public interface IAgentGroupRunLeaseStore
{
    Task<Guid?> TryClaimAsync(string owner, TimeSpan lease, CancellationToken cancellationToken = default);

    Task<AgentGroupLeaseState> RenewAsync(
        Guid runId, string owner, TimeSpan lease, Guid? activeAgentId, string? partialContent,
        CancellationToken cancellationToken = default);

    /// <summary>Expires a still-running lease at shutdown so another worker resumes the unsaved step promptly.</summary>
    Task ReleaseAsync(Guid runId, string owner, CancellationToken cancellationToken = default);
}
