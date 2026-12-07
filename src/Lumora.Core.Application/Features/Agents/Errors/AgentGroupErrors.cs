using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;

namespace Lumora.Core.Application.Features.Agents.Errors;

public static class AgentGroupErrors
{
    public static readonly AppError NotFound = new("AGENT_GROUP_NOT_FOUND", "Agent group was not found.", ErrorType.NotFound);
    public static readonly AppError ConversationNotFound = new(
        "AGENT_GROUP_CONVERSATION_NOT_FOUND", "Group conversation was not found.", ErrorType.NotFound);
    public static readonly AppError RunNotFound = new("AGENT_GROUP_RUN_NOT_FOUND", "Group run was not found.", ErrorType.NotFound);
    public static readonly AppError CoordinatorNotMember = new(
        "AGENT_GROUP_COORDINATOR_NOT_MEMBER", "The coordinator must be one of the group members.", ErrorType.Validation);
    public static readonly AppError ConversationReadOnly = new(
        "AGENT_GROUP_CONVERSATION_READ_ONLY", "This group conversation is archived.", ErrorType.Conflict);
    public static readonly AppError InvalidConversationUpdate = new(
        "AGENT_GROUP_INVALID_CONVERSATION_UPDATE", "Use a title of 1-200 characters and an active or archived status.", ErrorType.Validation);
    public static readonly AppError InvalidPagination = new(
        "AGENT_GROUP_INVALID_PAGINATION", "The cursor, page size or sequence is invalid.", ErrorType.Validation);
    public static readonly AppError ClientRequestReused = new(
        ErrorCode.IDEMPOTENCY_KEY_REUSED, "This client request id was already used for another conversation.", ErrorType.Conflict);
    public static readonly AppError TargetNotMember = new(
        "AGENT_GROUP_TARGET_NOT_MEMBER", "The mentioned agent is not a member of this group.", ErrorType.Validation);
    public static readonly AppError RunNotStoppable = new(
        "AGENT_GROUP_RUN_NOT_STOPPABLE", "Only queued or running group runs can be stopped.", ErrorType.Conflict);
    public static readonly AppError RunNotRetryable = new(
        "AGENT_GROUP_RUN_NOT_RETRYABLE", "Only the latest failed or stopped run can be retried while no other run is active.", ErrorType.Conflict);

    public static AppError MemberUnavailable(string agentName) => new AppError(
        "AGENT_GROUP_MEMBER_UNAVAILABLE",
        $"Agent \"{agentName}\" is unavailable: it must be active, chat-enabled for you and have a default Chat model.",
        ErrorType.Validation).WithValues(("agentName", agentName));
}
