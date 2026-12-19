using System.Text.Json;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Agents.Contracts;

// Inputs: values of the agent's inputs (name -> value) when a new session starts; ignored for an existing session.
// ContinueAfterProposalId (Phase 16): continue the session after the person decided that proposal; Message is then empty.
public sealed record SendAgentChatMessageRequest(Guid? SessionId, string Message, Guid? AiModelDeploymentId = null,
    IReadOnlyList<Guid>? AttachmentIds = null, IReadOnlyDictionary<string, JsonElement>? Inputs = null,
    Guid? ContinueAfterProposalId = null,
    // The person's answers to the agent's form, by question id (Phase 16); Message is their readable summary.
    IReadOnlyDictionary<string, string>? Answers = null,
    // Phase 19: decisions on the connector calls the session waits for; Message is their readable summary.
    IReadOnlyList<AgentToolApprovalDecision>? Approvals = null,
    // 2026-11-27: the agent's plugins the person picked with "@" for this message (they must be ready for the person).
    IReadOnlyList<Guid>? PluginIds = null);

public sealed record SendAgentChatMessageCommand(
    Guid AgentId,
    Guid TenantId,
    Guid UserId,
    Guid? SessionId,
    string Message,
    Guid? AiModelDeploymentId = null,
    IReadOnlyList<Guid>? AttachmentIds = null,
    IReadOnlyDictionary<string, JsonElement>? Inputs = null,
    Guid? ContinueAfterProposalId = null,
    // Who starts a new session: a person's chat, or an automation's Run agent effect (Phase 16).
    AgentSessionOrigin Origin = AgentSessionOrigin.Chat,
    // An automation's Send event to session effect (Phase 16); never taken from an HTTP request.
    string? SessionEvent = null,
    IReadOnlyDictionary<string, string>? Answers = null,
    // Phase 19: decisions on the connector calls the session waits for.
    IReadOnlyList<AgentToolApprovalDecision>? Approvals = null,
    // 2026-11-27: the plugins the person picked with "@" (checked by the caller); their names are stored with the message.
    IReadOnlyList<AgentPickedPlugin>? PickedPlugins = null);

/// <summary>2026-11-28: a plugin picked with "@" for one message, with what it does, so the model knows what the message is about.</summary>
public sealed record AgentPickedPlugin(string Name, string Description);

public sealed record AgentChatMessageResponse(
    Guid Id,
    AgentChatMessageRole Role,
    string Content,
    DateTime CreatedAt,
    Guid? AiModelDeploymentId = null,
    IReadOnlyList<ChatAttachmentResponse>? Attachments = null,
    AgentChatRunSummaryResponse? Run = null,
    IReadOnlyList<AgentChatCitationResponse>? Citations = null,
    // Actions the agent proposed in this reply, with their current status (Phase 5).
    IReadOnlyList<Lumora.Core.Application.Features.Ontology.Actions.ActionProposalResponse>? ActionProposals = null,
    // Phase 16: Event (a decision that continued the session) or Clarification (the agent's question).
    AgentChatMessageKind Kind = AgentChatMessageKind.Message,
    // Phase 17: the session owner's rating of this answer.
    AgentMessageFeedback? Feedback = null,
    // 2026-11-27: the plugins the person picked with "@" for this message.
    IReadOnlyList<string>? Plugins = null);

// A source the answer may cite as [Marker]. Quote is a bounded excerpt of the passage.
// Kind is "Knowledge" (KnowledgeFileId set) or "Object" (PackId, ObjectType and ObjectKey set; FileName is the label).
public sealed record AgentChatCitationResponse(
    string Marker,
    Guid? KnowledgeFileId,
    string FileName,
    string Quote,
    string Kind = "Knowledge",
    string? ObjectType = null,
    string? ObjectKey = null,
    Guid? PackId = null,
    // Web citations: the page's address (FileName holds its title or host).
    string? Url = null);

// Compact activity for an assistant message; full inputs and outputs come from the run detail route.
public sealed record AgentChatRunSummaryResponse(
    Guid Id,
    AgentRunStatus Status,
    int? ThinkingMs,
    IReadOnlyList<AgentChatRunStepSummaryResponse> Steps);

// Full trace of one run for its owner. Input and Output are bounded and may contain user data.
public sealed record AgentChatRunResponse(
    Guid Id,
    AgentRunStatus Status,
    string? PolicyVersion,
    int ModelCallCount,
    long? InputTokenCount,
    long? OutputTokenCount,
    string? ErrorCode,
    DateTime StartedAt,
    DateTime? CompletedAt,
    int? ThinkingMs,
    IReadOnlyList<AgentChatRunStepResponse> Steps,
    IReadOnlyList<AgentChatCitationResponse> Citations);

public sealed record AgentChatRunStepResponse(
    Guid Id,
    int Sequence,
    AgentRunStepKind Kind,
    string Name,
    string InputSummary,
    AgentRunStepStatus Status,
    string? Input,
    string? Output,
    string? ErrorCode,
    DateTime StartedAt,
    DateTime? CompletedAt,
    long? DurationMs);

// Text carries a bounded reasoning summary so restored history still shows it; null for tool calls.
public sealed record AgentChatRunStepSummaryResponse(
    Guid Id,
    AgentRunStepKind Kind,
    string Name,
    string InputSummary,
    AgentRunStepStatus Status,
    long? DurationMs,
    string? ErrorCode,
    string? Text = null);

public sealed record AgentChatResponse(
    Guid SessionId,
    IReadOnlyList<AgentChatMessageResponse> Messages,
    DateTime UpdatedAt);

public sealed record AgentChatProviderRequest(
    string ModelDeploymentName,
    string Message,
    string? ProviderConversationId = null,
    string? Instructions = null,
    IReadOnlyList<string>? VectorStoreIds = null,
    double? Temperature = null,
    int? MaxOutputTokenCount = null,
    IReadOnlyList<ChatAttachmentContent>? Attachments = null,
    IReadOnlyList<AgentChatProviderTool>? Tools = null,
    IReadOnlyList<AgentChatToolResult>? ToolResults = null,
    bool IncludeReasoningSummary = false,
    IReadOnlyList<string>? CodeInterpreterFileIds = null,
    string? ReasoningEffort = null,
    // The provider's hosted web search (web.search); the run loop sets it when the function is offered.
    bool WebSearch = false,
    // The agent's MCP connectors (Phase 18); the run loop sets them when connectors.call is offered.
    IReadOnlyList<AgentChatMcpServer>? McpServers = null,
    // Decisions on connector calls the previous model call asked to approve (Phase 19).
    IReadOnlyList<AgentToolApprovalDecision>? McpApprovals = null,
    // The transcript of a conversation that began by voice; it seeds the provider conversation the first text turn
    // creates (2026-12-19).
    IReadOnlyList<Lumora.AI.Platform.Abstractions.Chat.AiConversationMessage>? History = null);

// A connector as the provider receives it: the token is decrypted only for the call and never stored in the trace.
// Approval is the effective mode of this run (Phase 19); AlwaysAllowedTools are the person's "Always allow" choices, which
// the run loop approves itself.
public sealed record AgentChatMcpServer(
    string Label,
    string Name,
    string Url,
    string Description,
    string? Token,
    bool ReadOnlyOnly,
    IReadOnlyList<string> AllowedTools,
    Lumora.Core.Domain.Entities.AgentConnectorApprovalMode Approval = Lumora.Core.Domain.Entities.AgentConnectorApprovalMode.AllowAll,
    IReadOnlyList<string>? AlwaysAllowedTools = null,
    Guid? ConnectorId = null);

// A connector call waiting for the person (Phase 19): the provider's request ID, the server, the tool and its arguments.
public sealed record AgentToolApprovalRequest(string Id, string ServerLabel, string ToolName, string? Arguments);

// The person's decision; Remember adds "Always allow" for the tool.
public sealed record AgentToolApprovalDecision(string RequestId, bool Approved, bool Remember = false);

public enum AgentHostedToolKind { CodeInterpreter, WebSearch, Mcp }

// A call the provider executed itself (its code interpreter or web search). Started has only the ID; a completed code
// run names the container it ran in, where the files it wrote can be listed. For a web search, Code is the query and
// Logs the pages found, one URL per line.
public sealed record AgentChatHostedToolCall(
    string Id,
    bool IsCompleted,
    string? Code = null,
    string? Logs = null,
    int ImageOutputCount = 0,
    bool Succeeded = true,
    string? ContainerId = null,
    AgentHostedToolKind Kind = AgentHostedToolKind.CodeInterpreter,
    // MCP calls: "label.tool".
    string? Name = null);

// A web page an answer cites (web search).
public sealed record AgentChatWebSource(string Url, string? Title);

// A function offered to the model. Name is provider-safe; Schema is a JSON Schema object.
public sealed record AgentChatProviderTool(string Name, string Description, string Schema);

public sealed record AgentChatToolCall(string Id, string Name, string Arguments);

public sealed record AgentChatToolResult(string CallId, string Content);

/// <summary>An enabled catalog Chat deployment assigned to this agent.</summary>
public sealed record AgentChatModelResponse(Guid AiModelDeploymentId, string DisplayName, bool IsDefault);

/// <summary>A conversation owned by the current tenant and authenticated user.</summary>
// Inputs: the agent input values the session started with; State, Origin, Output and the pinned version (Phase 16).
public sealed record AgentChatSessionResponse(Guid Id, string Title, DateTime CreatedAt, DateTime UpdatedAt,
    Guid? AiModelDeploymentId = null, AgentChatSessionStatus Status = AgentChatSessionStatus.Active,
    IReadOnlyDictionary<string, JsonElement>? Inputs = null,
    AgentSessionState State = AgentSessionState.Idle,
    AgentSessionOrigin Origin = AgentSessionOrigin.Chat,
    JsonElement? Output = null,
    int? AgentVersionNumber = null,
    // While the session waits: the agent's question and the answers it offers (the person may also write another one).
    AgentPendingQuestionResponse? PendingQuestion = null,
    // Phase 19: connector calls waiting for the person's decision.
    IReadOnlyList<AgentToolApprovalRequest>? PendingApprovals = null);

// Question: the intro (or the only question); Questions: the form's fields, answered together.
public sealed record AgentPendingQuestionResponse(string Question, IReadOnlyList<Ontology.Functions.ClarificationQuestion> Questions);

/// <summary>Updates the owner's title and archive state without modifying provider history.</summary>
public sealed record UpdateChatSessionRequest(string Title, AgentChatSessionStatus Status = AgentChatSessionStatus.Active);

/// <summary>A bounded page with an opaque cursor for older entries.</summary>
public sealed record AgentChatPageResponse<T>(IReadOnlyList<T> Items, string? NextCursor);

public sealed record AgentChatProviderResult(
    string ProviderConversationId,
    string AssistantMessage,
    long? InputTokenCount = null,
    long? OutputTokenCount = null);

public sealed record AgentChatProviderStreamEvent(
    string? Text = null,
    string? ProviderConversationId = null,
    bool IsStarted = false,
    bool IsCompleted = false,
    string? Error = null,
    long? InputTokenCount = null,
    long? OutputTokenCount = null,
    string? ReasoningText = null,
    IReadOnlyList<AgentChatToolCall>? ToolCalls = null,
    AgentChatHostedToolCall? HostedToolCall = null,
    IReadOnlyList<AgentChatGeneratedFile>? GeneratedFiles = null,
    long? CachedInputTokenCount = null,
    long? CacheWriteInputTokenCount = null,
    IReadOnlyList<AgentChatWebSource>? WebSources = null,
    IReadOnlyList<AgentToolApprovalRequest>? McpApprovalRequests = null);

// A file the provider's code interpreter wrote and the reply cites; delivered to the chat as an attachment.
public sealed record AgentChatGeneratedFile(string ContainerId, string FileId, string FileName);

public enum AgentChatStreamEventType
{
    Started,
    Delta,
    Completed,
    Reasoning,
    ToolCallStarted,
    ToolCallCompleted,
    ActionProposed
}

public sealed record AgentChatStreamEvent(
    AgentChatStreamEventType Type,
    Guid? SessionId = null,
    string? Text = null,
    Guid? AssistantMessageId = null,
    DateTime? CreatedAt = null,
    Guid? UserMessageId = null,
    Guid? RunId = null,
    Guid? StepId = null,
    string? FunctionName = null,
    string? InputSummary = null,
    AgentRunStepStatus? StepStatus = null,
    long? DurationMs = null,
    string? ErrorCode = null,
    IReadOnlyList<AgentChatCitationResponse>? Citations = null,
    int? ThinkingMs = null,
    // On Completed: files the reply produced, attached to the assistant message (Phase 7 P6.2).
    IReadOnlyList<ChatAttachmentResponse>? Attachments = null,
    Lumora.Core.Application.Features.Ontology.Actions.ActionProposalResponse? ActionProposal = null,
    // On Completed (Phase 16): the session's state after the reply, the reply's kind (Clarification when the agent asks
    // a question) and the typed output when the session ended with one.
    AgentSessionState? SessionState = null,
    AgentChatMessageKind? MessageKind = null,
    JsonElement? Output = null,
    AgentPendingQuestionResponse? Question = null,
    IReadOnlyList<AgentToolApprovalRequest>? Approvals = null);