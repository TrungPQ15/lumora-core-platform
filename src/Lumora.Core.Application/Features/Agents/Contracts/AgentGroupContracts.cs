using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Agents.Contracts;

public sealed record AgentGroupMemberRequest(Guid AgentId);

public sealed record SaveAgentGroupRequest(
    string Name,
    string? Description,
    Guid CoordinatorAgentId,
    IReadOnlyList<AgentGroupMemberRequest> Members);

public sealed record AgentGroupMemberResponse(
    Guid AgentId,
    string Name,
    string? Description,
    bool IsCoordinator,
    bool IsAvailable,
    int SortOrder);

public sealed record AgentGroupResponse(
    Guid Id,
    string Name,
    string Description,
    Guid CoordinatorAgentId,
    IReadOnlyList<AgentGroupMemberResponse> Members,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? LastActivityAt);

public sealed record AgentGroupConversationResponse(
    Guid Id,
    Guid GroupId,
    string Title,
    AgentChatSessionStatus Status,
    string LastMessagePreview,
    int MessageCount,
    long LastSequence,
    DateTime CreatedAt,
    DateTime UpdatedAt);

public sealed record UpdateAgentGroupConversationRequest(string Title, AgentChatSessionStatus Status);

public sealed record AgentGroupMessageResponse(
    Guid Id,
    long Sequence,
    AgentGroupMessageSender Sender,
    Guid? AgentId,
    string? AgentName,
    AgentGroupMessageKind Kind,
    Guid? TargetAgentId,
    Guid? RunId,
    string Content,
    Guid? AiModelDeploymentId,
    DateTime CreatedAt,
    IReadOnlyList<ChatAttachmentResponse> Attachments,
    // A member reply made with LumoraOntology functions: its trace summary and sources (Phase 7 P6.3).
    AgentChatRunSummaryResponse? Run = null,
    IReadOnlyList<AgentChatCitationResponse>? Citations = null,
    // Action proposals the reply made; the person confirms or rejects each on the message (Phase 8 P6.1).
    IReadOnlyList<Ontology.Actions.ActionProposalResponse>? Proposals = null);

public sealed record AgentGroupRunResponse(
    Guid Id,
    AgentGroupRunStatus Status,
    AgentGroupRunStep Step,
    Guid? ActiveAgentId,
    string? PartialContent,
    int StepCount,
    string? ErrorCode,
    bool StopRequested,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? CompletedAt);

public sealed record AgentGroupStateResponse(
    AgentGroupConversationResponse Conversation,
    IReadOnlyList<AgentGroupMessageResponse> Messages,
    AgentGroupRunResponse? Run);

public sealed record SendAgentGroupMessageRequest(
    Guid? ConversationId,
    string Message,
    Guid ClientRequestId,
    Guid? TargetAgentId,
    IReadOnlyList<Guid>? AttachmentIds = null);

/// <summary>Requests a short-lived create-only upload for a group chat attachment.</summary>
public sealed record CreateAgentGroupAttachmentRequest(
    string FileName,
    string ContentType,
    long SizeBytes,
    Guid? ConversationId = null);

public sealed record SendAgentGroupMessageResponse(
    AgentGroupConversationResponse Conversation,
    AgentGroupMessageResponse Message,
    AgentGroupRunResponse? Run);
