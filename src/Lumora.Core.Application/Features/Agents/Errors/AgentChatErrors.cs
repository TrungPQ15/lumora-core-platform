using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;

namespace Lumora.Core.Application.Features.Agents.Errors;

public static class AgentChatErrors
{
    // The session's input values do not match the agent's inputs (Phase 16); the message names the input.
    public static AppError InvalidSessionInputs(string message) => new(ErrorCode.BAD_REQUEST, message, ErrorType.Validation);
    public static AppError InvalidSessionInputs(string code, string message, params (string Name, object? Value)[] values) =>
        AppError.Validation(code, message, values);
    public static readonly AppError SessionCompleted = new(
        "AGENT_CHAT_SESSION_COMPLETED", "This session has returned its result and takes no more messages. Start a new one.", ErrorType.Conflict);
    public static readonly AppError AnswerWithoutFiles = new(
        "AGENT_CHAT_ANSWER_WITHOUT_FILES", "Answer the agent's question first; attach files in your next message.", ErrorType.Validation);
    public static readonly AppError ApprovalsRequired = new(
        "AGENT_CHAT_APPROVALS_REQUIRED", "Allow or deny each tool call the agent waits for.", ErrorType.Validation);
    public static readonly AppError NoApprovalWaiting = new(
        "AGENT_CHAT_NO_APPROVAL_WAITING", "The agent is not waiting for a tool call decision.", ErrorType.Conflict);
    public static readonly AppError EventWhileWaiting = new(
        "AGENT_CHAT_EVENT_WHILE_WAITING", "The session waits for a person's answer and cannot take an event now.", ErrorType.Conflict);
    public static readonly AppError ProposalNotDecided = new(
        "AGENT_CHAT_PROPOSAL_NOT_DECIDED", "The session can continue only after a decided proposal of this conversation.", ErrorType.Validation);
    public static readonly AppError InvalidAttachment = new(
        "AGENT_CHAT_INVALID_ATTACHMENT", "The attachment is unavailable, unverified, or outside the supported file limits.", ErrorType.Validation);
    public static readonly AppError AttachmentNotFound = new(
        "AGENT_CHAT_ATTACHMENT_NOT_FOUND", "Chat attachment was not found.", ErrorType.NotFound);
    public static readonly AppError InvalidSessionUpdate = new(
        "AGENT_CHAT_INVALID_SESSION_UPDATE", "Use a title of 1-200 characters and an active or archived session status.", ErrorType.Validation);
    public static readonly AppError SessionReadOnly = new(
        "AGENT_CHAT_SESSION_READ_ONLY", "This conversation is archived or uses an unsupported storage mode.", ErrorType.Conflict);
    public static readonly AppError ModelUnavailable = new(
        "AGENT_CHAT_MODEL_UNAVAILABLE",
        "Select an enabled Chat model assigned to this agent.",
        ErrorType.Validation);

    public static readonly AppError InvalidPagination = new(
        "AGENT_CHAT_INVALID_PAGINATION",
        "The chat cursor or page size is invalid.",
        ErrorType.Validation);

    public static readonly AppError SessionNotFound = new(
        "AGENT_CHAT_SESSION_NOT_FOUND",
        "Chat session was not found.",
        ErrorType.NotFound);

    public static readonly AppError RunNotFound = new(
        "AGENT_CHAT_RUN_NOT_FOUND",
        "Agent run was not found.",
        ErrorType.NotFound);

    public static readonly AppError AgentNotReady = new(
        "AGENT_CHAT_AGENT_NOT_READY",
        "The agent is not ready for chat.",
        ErrorType.Conflict);

    public static readonly AppError UnsupportedAgentMode = new(
        "AGENT_CHAT_UNSUPPORTED_AGENT_MODE",
        "Only text prompt agents are currently supported for chat.",
        ErrorType.Validation);

    public static readonly AppError VoiceUnavailable = new(
        "AGENT_CHAT_VOICE_UNAVAILABLE",
        "Voice conversations are not available for this agent.",
        ErrorType.Validation);

    public static readonly AppError ProviderUnavailable = new(
        "AGENT_CHAT_PROVIDER_UNAVAILABLE",
        "Microsoft Foundry could not complete the chat request.",
        ErrorType.Failure);

    public static readonly AppError GeneratedFileUnavailable = new(
        "AGENT_CHAT_GENERATED_FILE_UNAVAILABLE",
        "A file the analysis produced could not be read.",
        ErrorType.Failure);

    public static readonly AppError FileStagingUnavailable = new(
        "AGENT_CHAT_FILE_STAGING_UNAVAILABLE",
        "The attached file could not be prepared for analysis.",
        ErrorType.Failure);

    public static readonly AppError KnowledgeSearchUnavailable = new(
        "AGENT_CHAT_KNOWLEDGE_SEARCH_UNAVAILABLE",
        "The agent's knowledge could not be searched.",
        ErrorType.Failure);
}