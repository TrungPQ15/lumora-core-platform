using System.Text.Json;
using System.Text.Json.Nodes;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Ontology.Engine;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Ontology.Actions;

public enum OntologyActionOutcome
{
    Applied = 1,
    // Waiting for the person who asked (agent proposals) or for a workspace owner (approval actions).
    Pending = 2
}

public enum OntologyObjectEditOperation
{
    Created = 1,
    Modified = 2,
    Deleted = 3
}

public sealed record ActionParameterResponse(
    string ApiName,
    string DisplayName,
    string? Description,
    OntologyBaseType? BaseType,
    string? ObjectType,
    bool IsRequired,
    IReadOnlyList<string>? AllowedValues);

// CanApply: the caller may run it now (Editor, no approver needed). CanRequest: the caller may ask an owner to approve it.
public sealed record ActionTypeResponse(
    string ApiName,
    string DisplayName,
    string? Description,
    OntologyActionConfirmation Confirmation,
    bool Revertible,
    IReadOnlyList<ActionParameterResponse> Parameters,
    bool CanApply,
    bool CanRequest);

public sealed record ActionTypesResponse(Guid VersionId, int VersionNumber, IReadOnlyList<ActionTypeResponse> Actions);

// Parameters is a JSON object: parameter API name -> value (an object parameter takes the object's primary key).
public sealed record ApplyActionRequest(JsonElement Parameters);

public sealed record ObjectEditResponse(
    string ObjectType,
    string PrimaryKey,
    OntologyObjectEditOperation Operation,
    JsonElement? Before,
    JsonElement? After);

public sealed record ActionProposalResponse(
    Guid Id,
    Guid PackId,
    string ActionType,
    string ActionDisplayName,
    string Summary,
    OntologyActionConfirmation Confirmation,
    OntologyActionProposalStatus Status,
    JsonElement Parameters,
    Guid RequestedByUserId,
    string? RequestedByName,
    Guid? AgentId,
    Guid? RunId,
    Guid? SessionId,
    Guid? DecidedByUserId,
    string? DecidedByName,
    DateTime? DecidedAt,
    string? FailureMessage,
    Guid? ActionLogId,
    DateTime ExpiresAt,
    DateTime CreatedAt,
    bool CanConfirm,
    bool CanReject);

public sealed record ActionResultResponse(
    OntologyActionOutcome Outcome,
    string Summary,
    Guid? LogEntryId,
    ActionProposalResponse? Proposal,
    IReadOnlyList<ObjectEditResponse> Edits);

public sealed record ActionLogEntryResponse(
    Guid Id,
    OntologyActionLogKind Kind,
    string ActionType,
    string Summary,
    Guid RequestedByUserId,
    string? RequestedByName,
    Guid? ApprovedByUserId,
    string? ApprovedByName,
    Guid? AgentId,
    Guid? RunId,
    Guid? ProposalId,
    Guid? RevertsLogId,
    IReadOnlyList<ObjectEditResponse> Edits,
    DateTime CreatedAt,
    bool Reverted,
    bool CanRevert);

public sealed record ActionLogResponse(IReadOnlyList<ActionLogEntryResponse> Entries, Guid? NextBefore);

/// <summary>Where an agent proposal comes from; the invoking user is the requester.</summary>
public sealed record ActionProposalOrigin(Guid AgentId, Guid? RunId, Guid? SessionId);

public interface IOntologyActionService
{
    // Action types of the latest published version, with what the caller may do; objectType narrows to actions that
    // take an object of that type.
    Task<Result<ActionTypesResponse>> ListActionTypesAsync(
        Guid tenantId, Guid userId, Guid packId, string? objectType, CancellationToken cancellationToken);

    // A person runs an action: applied at once, or requested for an owner's approval (ApproverConfirms).
    Task<Result<ActionResultResponse>> ApplyAsync(
        Guid tenantId, Guid userId, Guid packId, string actionType, ApplyActionRequest request, CancellationToken cancellationToken);

    // An automation runs an action (confirmation None only) for its principal, who needs Editor on the workspace.
    // Depth counts the automations that led here; runs it starts are queued at Depth + 1 up to a limit.
    Task<Result<ActionResultResponse>> ApplyForAutomationAsync(Guid tenantId, Guid principalUserId, Guid packId, string automation,
        string actionType, ApplyActionRequest request, int depth, CancellationToken cancellationToken);

    // An agent proposes an action in the scope's pinned version; nothing changes until a person confirms it.
    Task<Result<ActionProposalResponse>> ProposeAsync(
        OntologyObjectScope scope, Guid userId, ActionProposalOrigin origin, string actionType, JsonElement parameters,
        CancellationToken cancellationToken);

    Task<Result<ActionResultResponse>> ConfirmAsync(Guid tenantId, Guid userId, Guid proposalId, CancellationToken cancellationToken);

    Task<Result<ActionProposalResponse>> RejectAsync(Guid tenantId, Guid userId, Guid proposalId, CancellationToken cancellationToken);

    Task<Result<ActionProposalResponse>> GetProposalAsync(Guid tenantId, Guid userId, Guid proposalId, CancellationToken cancellationToken);

    // A pack's proposals the caller may see (pending first when status is null).
    Task<Result<IReadOnlyList<ActionProposalResponse>>> ListProposalsAsync(
        Guid tenantId, Guid userId, Guid packId, OntologyActionProposalStatus? status, CancellationToken cancellationToken);

    // The caller's proposals made in the given runs (chat history).
    Task<IReadOnlyList<ActionProposalResponse>> ListForRunsAsync(
        Guid tenantId, Guid userId, IReadOnlyCollection<Guid> runIds, CancellationToken cancellationToken);

    // The caller's proposals in one conversation, newest first (for the agent's context).
    Task<IReadOnlyList<ActionProposalResponse>> ListForSessionAsync(
        Guid tenantId, Guid userId, Guid sessionId, CancellationToken cancellationToken);

    Task<Result<ActionLogResponse>> ListLogAsync(
        Guid tenantId, Guid userId, Guid packId, Guid? before, CancellationToken cancellationToken);

    Task<Result<ActionResultResponse>> RevertAsync(
        Guid tenantId, Guid userId, Guid packId, Guid logEntryId, CancellationToken cancellationToken);

    // Cancels the still-pending proposals of a reply that failed (the person never saw them, for example in a JSON chat).
    Task CancelProposalsOfFailedReplyAsync(Guid tenantId, IReadOnlyCollection<Guid> proposalIds, CancellationToken cancellationToken);

    // Marks up to `limit` pending proposals whose expiry passed as Expired; returns how many changed.
    Task<int> ExpirePendingAsync(int limit, CancellationToken cancellationToken);
}

/// <summary>
/// Edits a System source through its owning application service. Values and the returned previous values are keyed by
/// the source's field names (the binding maps them to properties).
/// </summary>
public interface IOntologySystemWriter
{
    string Key { get; }

    // Applies the values to the caller's record. When expected is given, the current values must equal it (used by
    // revert); otherwise the edit is refused as a conflict. Returns the previous values of the edited fields.
    Task<Result<IReadOnlyDictionary<string, JsonNode?>>> ModifyAsync(
        Guid tenantId, Guid userId, string primaryKey, IReadOnlyDictionary<string, JsonNode?> values,
        IReadOnlyDictionary<string, JsonNode?>? expected, CancellationToken cancellationToken);
}

public static class OntologyActionErrors
{
    public static readonly AppError ActionNotFound = new("ONTOLOGY_ACTION_NOT_FOUND", "The action type was not found in this pack version.", ErrorType.NotFound);
    public static readonly AppError ProposalNotFound = new("ONTOLOGY_ACTION_PROPOSAL_NOT_FOUND", "The action proposal was not found.", ErrorType.NotFound);
    public static readonly AppError LogEntryNotFound = new("ONTOLOGY_ACTION_LOG_ENTRY_NOT_FOUND", "The action log entry was not found.", ErrorType.NotFound);
    public static readonly AppError EditorRequired = new("ONTOLOGY_ACTION_EDITOR_REQUIRED",
        "Running this action needs the Editor role in the pack's workspace.", ErrorType.Forbidden);
    public static readonly AppError OwnerRequired = new("ONTOLOGY_ACTION_OWNER_REQUIRED",
        "Only a workspace owner other than the requester can approve this action.", ErrorType.Forbidden);
    public static readonly AppError NotRequester = new("ONTOLOGY_ACTION_NOT_REQUESTER",
        "Only the person the proposal was made for can confirm it.", ErrorType.Forbidden);
    public static readonly AppError NotPending = new("ONTOLOGY_ACTION_NOT_PENDING", "The proposal has already been decided.", ErrorType.Conflict);
    public static readonly AppError Expired = new("ONTOLOGY_ACTION_EXPIRED", "The proposal expired; propose the action again.", ErrorType.Conflict);
    public static readonly AppError Conflict = new("ONTOLOGY_ACTION_CONFLICT",
        "An object changed while the action ran; nothing was applied. Try again.", ErrorType.Conflict);
    public static readonly AppError NotRevertible = new("ONTOLOGY_ACTION_NOT_REVERTIBLE", "This action cannot be reverted.", ErrorType.Validation);
    public static readonly AppError AlreadyReverted = new("ONTOLOGY_ACTION_ALREADY_REVERTED", "This action has already been reverted.", ErrorType.Conflict);
    public static readonly AppError ChangedSince = new("ONTOLOGY_ACTION_CHANGED_SINCE",
        "The objects changed after this action, so it cannot be reverted without losing those changes.", ErrorType.Conflict);
    public static readonly AppError ApprovalNeeded = new("ONTOLOGY_ACTION_APPROVAL_NEEDED",
        "This action needs a workspace owner's approval; request it instead.", ErrorType.Validation);

    public static AppError Invalid(string message) => new(ErrorCode.VALIDATION_ERROR, message, ErrorType.Validation);
    public static AppError Invalid(string code, string message, params (string Name, object? Value)[] values) =>
        AppError.Validation(code, message, values);

    /// <summary>The action's own condition failed; <paramref name="message"/> is the text its author wrote.</summary>
    public static AppError CriterionFailed(string message) => new("ONTOLOGY_ACTION_CRITERION_FAILED", message, ErrorType.Validation);
}
