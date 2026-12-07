using System.Text.Json;
using System.Text.Json.Nodes;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Audit.Contracts;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Features.Ontology.Engine;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Application.Features.Ontology.Packs;
using Lumora.Core.Application.Errors;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Ontology.Actions;

/// <summary>
/// The Ontology Engine's write path. An action is validated against its pack version, authorized by workspace role,
/// checked against its submission criteria, then applied as one transaction together with its action log entry.
/// Agents only create proposals; a person confirms (or an owner approves) before anything changes.
/// </summary>
public sealed class OntologyActionService(
    IOntologyPackRepository packs,
    IOntologyActionRepository actions,
    IOntologyObjectService objects,
    IOntologyAccessService workspaceAccess,
    IEnumerable<IOntologySystemWriter> systemWriters,
    IUnitOfWork unitOfWork,
    IAuditLogWriter auditLogWriter,
    IOntologyActionNotifier notifier,
    ILogger<OntologyActionService> logger,
    TimeProvider? clock = null) : IOntologyActionService
{
    public static readonly TimeSpan ProposalLifetime = TimeSpan.FromHours(24);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    private sealed record Context(OntologyPackEntity Pack, OntologyPackVersionEntity Version, OntologyModel Model, OntologyObjectScope Scope);

    private sealed record Prepared(
        ActionTypeDefinition Action, ResolvedParameters Parameters, IReadOnlyList<PlannedEdit> Edits, string Summary);

    public async Task<Result<ActionTypesResponse>> ListActionTypesAsync(
        Guid tenantId, Guid userId, Guid packId, string? objectType, CancellationToken cancellationToken)
    {
        var context = await LoadAsync(tenantId, userId, packId, null, cancellationToken);
        if (!context.IsSuccess) return Result<ActionTypesResponse>.Failure(context.Error!);
        var (pack, version, model, _) = context.Value!;
        var canEdit = pack.ArchivedAt is null &&
            await workspaceAccess.AuthorizeAsync(pack, userId, OntologyAccessRequirement.Edit, cancellationToken) is null;
        var canView = pack.ArchivedAt is null;
        var items = model.ActionTypes
            .Where(action => objectType is null || (action.Parameters ?? []).Any(parameter => parameter.ObjectType == objectType))
            .Select(action => new ActionTypeResponse(action.ApiName, action.DisplayName, action.Description, action.Confirmation, action.Revertible,
                (action.Parameters ?? []).Select(parameter => new ActionParameterResponse(parameter.ApiName, parameter.DisplayName, parameter.Description,
                    parameter.BaseType ?? model.ValueTypes.FirstOrDefault(item => item.ApiName == parameter.ValueType)?.BaseType,
                    parameter.ObjectType, parameter.IsRequired, parameter.AllowedValues ?? AllowedValuesOf(model, parameter.ValueType))).ToList(),
                action.Confirmation != OntologyActionConfirmation.ApproverConfirms && canEdit,
                action.Confirmation == OntologyActionConfirmation.ApproverConfirms && canView))
            .ToList();
        return Result<ActionTypesResponse>.Success(new(version.Id, version.Number, items));
    }

    public async Task<Result<ActionResultResponse>> ApplyAsync(
        Guid tenantId, Guid userId, Guid packId, string actionType, ApplyActionRequest request, CancellationToken cancellationToken)
    {
        var context = await LoadAsync(tenantId, userId, packId, null, cancellationToken);
        if (!context.IsSuccess) return Result<ActionResultResponse>.Failure(context.Error!);
        var action = context.Value!.Model.ActionTypes.FirstOrDefault(item => item.ApiName == actionType);
        if (action is null) return Result<ActionResultResponse>.Failure(OntologyActionErrors.ActionNotFound);
        var needsApproval = action.Confirmation == OntologyActionConfirmation.ApproverConfirms;
        var denied = await AuthorizeWriteAsync(context.Value, userId,
            needsApproval ? OntologyAccessRequirement.View : OntologyAccessRequirement.Edit, cancellationToken);
        if (denied is not null) return Result<ActionResultResponse>.Failure(denied);

        var prepared = await PrepareAsync(context.Value, userId, action, request.Parameters, cancellationToken);
        if (!prepared.IsSuccess) return Result<ActionResultResponse>.Failure(prepared.Error!);
        if (needsApproval)
        {
            var proposal = await CreateProposalAsync(context.Value, userId, null, prepared.Value!, cancellationToken);
            await AuditAsync(tenantId, userId, AuditActions.OntologyActionRequested, AuditEntityTypes.OntologyActionProposal, proposal.Id,
                new { packId, actionType, proposal.Summary });
            return Result<ActionResultResponse>.Success(new(OntologyActionOutcome.Pending, proposal.Summary, null,
                await ToResponseAsync(proposal, userId, context.Value.Pack, cancellationToken), []));
        }
        return await ExecuteAsync(context.Value, userId, null, prepared.Value!, null, cancellationToken);
    }

    public async Task<Result<ActionResultResponse>> ApplyForAutomationAsync(Guid tenantId, Guid principalUserId, Guid packId,
        string automation, string actionType, ApplyActionRequest request, int depth, CancellationToken cancellationToken)
    {
        var context = await LoadAsync(tenantId, principalUserId, packId, null, cancellationToken);
        if (!context.IsSuccess) return Result<ActionResultResponse>.Failure(context.Error!);
        var action = context.Value!.Model.ActionTypes.FirstOrDefault(item => item.ApiName == actionType);
        if (action is null) return Result<ActionResultResponse>.Failure(OntologyActionErrors.ActionNotFound);
        if (action.Confirmation != OntologyActionConfirmation.None)
            return Result<ActionResultResponse>.Failure(OntologyActionErrors.Invalid("ONTOLOGY_ACTION_NEEDS_CONFIRMATION", $"'{action.DisplayName}' needs confirmation, so an automation cannot run it.", ("action", action.DisplayName)));
        var denied = await AuthorizeWriteAsync(context.Value, principalUserId, OntologyAccessRequirement.Edit, cancellationToken);
        if (denied is not null) return Result<ActionResultResponse>.Failure(denied);
        var prepared = await PrepareAsync(context.Value, principalUserId, action, request.Parameters, cancellationToken);
        if (!prepared.IsSuccess) return Result<ActionResultResponse>.Failure(prepared.Error!);
        var marked = prepared.Value! with { Summary = Bounded($"Automation {automation}: {prepared.Value!.Summary}") };
        return await ExecuteAsync(context.Value, principalUserId, null, marked, null, cancellationToken, depth);
    }

    public async Task<Result<ActionProposalResponse>> ProposeAsync(
        OntologyObjectScope scope, Guid userId, ActionProposalOrigin origin, string actionType, JsonElement parameters,
        CancellationToken cancellationToken)
    {
        // The scope's model holds only the action types this agent may propose (its allow-lists); each one is checked and
        // proposed in the ontology that defines it.
        var allowed = scope.Model.ActionTypes.Select(item => item.ApiName).ToHashSet(StringComparer.Ordinal);
        var defined = scope.ActionPack(actionType);
        var context = await LoadAsync(scope.TenantId, userId, defined.PackId, defined.VersionId, cancellationToken);
        if (!context.IsSuccess) return Result<ActionProposalResponse>.Failure(context.Error!);
        var action = context.Value!.Model.ActionTypes.FirstOrDefault(item => item.ApiName == actionType && allowed.Contains(item.ApiName));
        if (action is null)
            return Result<ActionProposalResponse>.Failure(OntologyActionErrors.Invalid("ONTOLOGY_ACTION_NOT_ALLOWED_FOR_AGENT", $"'{actionType}' is not an action type this agent may propose. Actions: {string.Join(", ", allowed.Order(StringComparer.Ordinal))}.", ("actionType", actionType), ("allowed", string.Join(", ", allowed.Order(StringComparer.Ordinal)))));
        var denied = await AuthorizeWriteAsync(context.Value, userId, OntologyAccessRequirement.View, cancellationToken);
        if (denied is not null) return Result<ActionProposalResponse>.Failure(denied);
        var prepared = await PrepareAsync(context.Value, userId, action, parameters, cancellationToken);
        if (!prepared.IsSuccess) return Result<ActionProposalResponse>.Failure(prepared.Error!);
        var proposal = await CreateProposalAsync(context.Value, userId, origin, prepared.Value!, cancellationToken);
        return Result<ActionProposalResponse>.Success(await ToResponseAsync(proposal, userId, context.Value.Pack, cancellationToken));
    }

    public async Task<Result<ActionResultResponse>> ConfirmAsync(Guid tenantId, Guid userId, Guid proposalId, CancellationToken cancellationToken)
    {
        var proposal = await actions.GetProposalAsync(tenantId, proposalId, cancellationToken);
        if (proposal is null) return Result<ActionResultResponse>.Failure(OntologyActionErrors.ProposalNotFound);
        var context = await LoadAsync(tenantId, userId, proposal.PackId, proposal.VersionId, cancellationToken);
        if (!context.IsSuccess) return Result<ActionResultResponse>.Failure(
            context.Error == OntologyErrors.PackNotFound ? OntologyActionErrors.ProposalNotFound : context.Error!);
        if (!await CanSeeAsync(proposal, userId, context.Value!.Pack, cancellationToken))
            return Result<ActionResultResponse>.Failure(OntologyActionErrors.ProposalNotFound);
        var decision = await CheckDecisionAsync(proposal, userId, context.Value.Pack, approve: true, cancellationToken);
        if (decision is not null) return Result<ActionResultResponse>.Failure(decision);

        var action = context.Value.Model.ActionTypes.First(item => item.ApiName == proposal.ActionType);
        // Objects are read as the requester sees them: the approver decides on the request, and per-user System
        // records (threads, runs) are visible only to their owner.
        var prepared = await PrepareAsync(context.Value, proposal.RequestedByUserId, action, proposal.Parameters.RootElement, cancellationToken);
        if (!prepared.IsSuccess)
        {
            // The objects no longer satisfy the action (for example the criteria): the proposal cannot succeed later.
            await DecideAsync(proposal, userId, OntologyActionProposalStatus.Failed, prepared.Error!.Message, cancellationToken);
            return Result<ActionResultResponse>.Failure(prepared.Error);
        }
        var result = await ExecuteAsync(context.Value, proposal.RequestedByUserId,
            proposal.Confirmation == OntologyActionConfirmation.ApproverConfirms ? userId : null, prepared.Value!, proposal, cancellationToken);
        if (!result.IsSuccess && result.Error!.Type != ErrorType.Conflict)
        {
            // The rolled-back edits are discarded before the failure is recorded; a conflict leaves the proposal pending.
            actions.DiscardChanges();
            var fresh = await actions.GetProposalAsync(tenantId, proposalId, cancellationToken);
            if (fresh is { Status: OntologyActionProposalStatus.Pending })
                await DecideAsync(fresh, userId, OntologyActionProposalStatus.Failed, result.Error.Message, cancellationToken);
        }
        if (result.IsSuccess && proposal.Confirmation == OntologyActionConfirmation.ApproverConfirms)
            await notifier.ApprovalDecidedAsync(context.Value.Pack, proposal, userId, cancellationToken);
        return result;
    }

    public async Task<Result<ActionProposalResponse>> RejectAsync(Guid tenantId, Guid userId, Guid proposalId, CancellationToken cancellationToken)
    {
        var proposal = await actions.GetProposalAsync(tenantId, proposalId, cancellationToken);
        var pack = proposal is null ? null : await packs.GetAsync(tenantId, proposal.PackId, cancellationToken);
        if (proposal is null || pack is null || !await CanSeeAsync(proposal, userId, pack, cancellationToken))
            return Result<ActionProposalResponse>.Failure(OntologyActionErrors.ProposalNotFound);
        var decision = await CheckDecisionAsync(proposal, userId, pack, approve: false, cancellationToken);
        if (decision is not null) return Result<ActionProposalResponse>.Failure(decision);
        await DecideAsync(proposal, userId, OntologyActionProposalStatus.Rejected, null, cancellationToken);
        if (proposal.Confirmation == OntologyActionConfirmation.ApproverConfirms)
            await notifier.ApprovalDecidedAsync(pack, proposal, userId, cancellationToken);
        await AuditAsync(tenantId, userId, AuditActions.OntologyActionRejected, AuditEntityTypes.OntologyActionProposal, proposal.Id,
            new { proposal.PackId, proposal.ActionType });
        return Result<ActionProposalResponse>.Success(await ToResponseAsync(proposal, userId, pack, cancellationToken));
    }

    public async Task<Result<ActionProposalResponse>> GetProposalAsync(Guid tenantId, Guid userId, Guid proposalId, CancellationToken cancellationToken)
    {
        var proposal = await actions.GetProposalAsync(tenantId, proposalId, cancellationToken);
        var pack = proposal is null ? null : await packs.GetAsync(tenantId, proposal.PackId, cancellationToken);
        if (proposal is null || pack is null || !await CanSeeAsync(proposal, userId, pack, cancellationToken))
            return Result<ActionProposalResponse>.Failure(OntologyActionErrors.ProposalNotFound);
        return Result<ActionProposalResponse>.Success(await ToResponseAsync(proposal, userId, pack, cancellationToken));
    }

    public async Task<Result<IReadOnlyList<ActionProposalResponse>>> ListProposalsAsync(
        Guid tenantId, Guid userId, Guid packId, OntologyActionProposalStatus? status, CancellationToken cancellationToken)
    {
        var pack = await packs.GetAsync(tenantId, packId, cancellationToken);
        if (pack is null || await workspaceAccess.AuthorizeAsync(pack, userId, OntologyAccessRequirement.View, cancellationToken) is not null)
            return Result<IReadOnlyList<ActionProposalResponse>>.Failure(OntologyErrors.PackNotFound);
        var rows = await actions.ListProposalsAsync(tenantId, new OntologyProposalFilter(PackId: packId, Status: status, Limit: 100), cancellationToken);
        var visible = new List<OntologyActionProposalEntity>();
        foreach (var row in rows)
            if (await CanSeeAsync(row, userId, pack, cancellationToken)) visible.Add(row);
        return Result<IReadOnlyList<ActionProposalResponse>>.Success(await ToResponsesAsync(visible, userId, pack, cancellationToken));
    }

    public async Task<IReadOnlyList<ActionProposalResponse>> ListForRunsAsync(
        Guid tenantId, Guid userId, IReadOnlyCollection<Guid> runIds, CancellationToken cancellationToken)
    {
        if (runIds.Count == 0) return [];
        var rows = await actions.ListProposalsAsync(tenantId,
            new OntologyProposalFilter(RunIds: runIds, RequestedByUserId: userId, Limit: 200), cancellationToken);
        var result = new List<ActionProposalResponse>();
        foreach (var group in rows.GroupBy(row => row.PackId))
        {
            var pack = await packs.GetAsync(tenantId, group.Key, cancellationToken);
            if (pack is not null) result.AddRange(await ToResponsesAsync(group.ToList(), userId, pack, cancellationToken));
        }
        return result;
    }

    public async Task<IReadOnlyList<ActionProposalResponse>> ListForSessionAsync(
        Guid tenantId, Guid userId, Guid sessionId, CancellationToken cancellationToken)
    {
        var rows = await actions.ListProposalsAsync(tenantId,
            new OntologyProposalFilter(SessionId: sessionId, RequestedByUserId: userId, Limit: 10), cancellationToken);
        var result = new List<ActionProposalResponse>();
        foreach (var group in rows.GroupBy(row => row.PackId))
        {
            var pack = await packs.GetAsync(tenantId, group.Key, cancellationToken);
            if (pack is not null) result.AddRange(await ToResponsesAsync(group.ToList(), userId, pack, cancellationToken));
        }
        return result.OrderByDescending(item => item.CreatedAt).ToList();
    }

    public async Task<Result<ActionLogResponse>> ListLogAsync(
        Guid tenantId, Guid userId, Guid packId, Guid? before, CancellationToken cancellationToken)
    {
        var pack = await packs.GetAsync(tenantId, packId, cancellationToken);
        if (pack is null || await workspaceAccess.AuthorizeAsync(pack, userId, OntologyAccessRequirement.View, cancellationToken) is not null)
            return Result<ActionLogResponse>.Failure(OntologyErrors.PackNotFound);
        const int pageSize = 25;
        var entries = await actions.ListLogAsync(tenantId, packId, before, pageSize + 1, cancellationToken);
        var page = entries.Take(pageSize).ToList();
        var reverted = await actions.RevertedAsync(tenantId, page.Select(entry => entry.Id).ToList(), cancellationToken);
        var canEdit = pack.ArchivedAt is null &&
            await workspaceAccess.AuthorizeAsync(pack, userId, OntologyAccessRequirement.Edit, cancellationToken) is null;
        var names = await actions.GetUserNamesAsync(tenantId,
            page.SelectMany(entry => new[] { entry.RequestedByUserId, entry.ApprovedByUserId ?? Guid.Empty }).Where(id => id != Guid.Empty).ToHashSet(),
            cancellationToken);
        var revertible = new Dictionary<Guid, IReadOnlySet<string>>();
        foreach (var versionId in page.Select(entry => entry.VersionId).Distinct())
        {
            var version = await packs.GetPublishedVersionAsync(tenantId, versionId, cancellationToken);
            revertible[versionId] = version is null
                ? new HashSet<string>()
                : OntologyModelCodec.FromVersion(pack, version).ActionTypes.Where(action => action.Revertible).Select(action => action.ApiName).ToHashSet();
        }
        // Object security policies of the latest published version apply to the edits' snapshots (P8-D2).
        var edits = page.ToDictionary(entry => entry.Id, entry => EditsOf(entry.Edits));
        var mask = await objects.SnapshotMaskAsync(tenantId, userId, pack,
            edits.Values.SelectMany(list => list).Select(edit => (edit.ObjectType, edit.PrimaryKey)).ToHashSet(), cancellationToken);
        var responses = page.Select(entry => new ActionLogEntryResponse(entry.Id, entry.Kind, entry.ActionType, entry.Summary,
            entry.RequestedByUserId, names.GetValueOrDefault(entry.RequestedByUserId), entry.ApprovedByUserId,
            entry.ApprovedByUserId is { } approver ? names.GetValueOrDefault(approver) : null, entry.AgentId, entry.RunId, entry.ProposalId,
            entry.RevertsLogId, Masked(edits[entry.Id], mask), entry.CreatedAt, reverted.Contains(entry.Id),
            canEdit && entry.Kind == OntologyActionLogKind.Apply && !reverted.Contains(entry.Id) &&
            revertible[entry.VersionId].Contains(entry.ActionType))).ToList();
        return Result<ActionLogResponse>.Success(new(responses, entries.Count > pageSize ? page[^1].Id : null));
    }

    public async Task<Result<ActionResultResponse>> RevertAsync(
        Guid tenantId, Guid userId, Guid packId, Guid logEntryId, CancellationToken cancellationToken)
    {
        var entry = await actions.GetLogEntryAsync(tenantId, packId, logEntryId, cancellationToken);
        if (entry is null) return Result<ActionResultResponse>.Failure(OntologyActionErrors.LogEntryNotFound);
        var context = await LoadAsync(tenantId, userId, packId, entry.VersionId, cancellationToken);
        if (!context.IsSuccess) return Result<ActionResultResponse>.Failure(context.Error!);
        var denied = await AuthorizeWriteAsync(context.Value!, userId, OntologyAccessRequirement.Edit, cancellationToken);
        if (denied is not null) return Result<ActionResultResponse>.Failure(denied);
        var action = context.Value!.Model.ActionTypes.FirstOrDefault(item => item.ApiName == entry.ActionType);
        if (entry.Kind != OntologyActionLogKind.Apply || action is not { Revertible: true })
            return Result<ActionResultResponse>.Failure(OntologyActionErrors.NotRevertible);
        if ((await actions.RevertedAsync(tenantId, [entry.Id], cancellationToken)).Count > 0)
            return Result<ActionResultResponse>.Failure(OntologyActionErrors.AlreadyReverted);

        var logId = Guid.CreateVersion7();
        var inverse = new JsonArray();
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await actions.LockPackAsync(tenantId, packId, cancellationToken);
        foreach (var edit in entry.Edits.RootElement.EnumerateArray().Reverse())
        {
            var type = edit.GetProperty("objectType").GetString()!;
            var key = edit.GetProperty("primaryKey").GetString()!;
            var operation = Enum.Parse<OntologyObjectEditOperation>(edit.GetProperty("operation").GetString()!);
            var before = Node(edit, "before") as JsonObject;
            var after = Node(edit, "after") as JsonObject;
            var undo = await UndoAsync(context.Value, userId, type, key, operation, before, after, Node(edit, "patchBefore") as JsonObject,
                logId, cancellationToken);
            if (!undo.IsSuccess)
            {
                actions.DiscardChanges();
                return Result<ActionResultResponse>.Failure(undo.Error!);
            }
            inverse.Add(undo.Value);
        }
        var revert = new OntologyActionLogEntryEntity
        {
            Id = logId,
            TenantId = tenantId,
            PackId = packId,
            VersionId = entry.VersionId,
            ActionType = entry.ActionType,
            Kind = OntologyActionLogKind.Revert,
            RevertsLogId = entry.Id,
            RequestedByUserId = userId,
            Parameters = JsonDocument.Parse(entry.Parameters.RootElement.GetRawText()),
            Edits = JsonSerializer.SerializeToDocument(inverse),
            Summary = Bounded($"Reverted: {entry.Summary}"),
            CreatedAt = _clock.GetUtcNow().UtcDateTime
        };
        actions.AddLogEntry(revert);
        if (!await actions.TrySaveChangesAsync(cancellationToken))
            return Result<ActionResultResponse>.Failure((await actions.RevertedAsync(tenantId, [entry.Id], cancellationToken)).Count > 0
                ? OntologyActionErrors.AlreadyReverted
                : OntologyActionErrors.Conflict);
        await transaction.CommitAsync(cancellationToken);
        await AuditAsync(tenantId, userId, AuditActions.OntologyActionReverted, AuditEntityTypes.OntologyActionLogEntry, entry.Id,
            new { packId, entry.ActionType, revertId = logId });
        return Result<ActionResultResponse>.Success(new(OntologyActionOutcome.Applied, revert.Summary, logId, null,
            await VisibleEditsAsync(tenantId, userId, context.Value!.Pack, EditsOf(revert.Edits), cancellationToken)));
    }

    private async Task<Result<JsonObject>> UndoAsync(Context context, Guid userId, string type, string key,
        OntologyObjectEditOperation operation, JsonObject? before, JsonObject? after, JsonObject? patchBefore, Guid logId,
        CancellationToken cancellationToken)
    {
        var binding = context.Model.Datasources.First(item => item.ObjectType == type);
        var tenantId = context.Pack.TenantId;
        if (binding.Kind == OntologyBackingSourceKind.System)
        {
            var writer = systemWriters.First(item => item.Key == binding.Source);
            var restored = await writer.ModifyAsync(tenantId, userId, key, ToFields(binding, before!), ToFields(binding, after!), cancellationToken);
            if (!restored.IsSuccess) return Result<JsonObject>.Failure(restored.Error!);
            return Result<JsonObject>.Success(EditJson(type, key, OntologyObjectEditOperation.Modified, after, before, null));
        }
        var current = await actions.GetObjectForUpdateAsync(tenantId, context.Pack.Id, type, key, cancellationToken);
        switch (operation)
        {
            case OntologyObjectEditOperation.Created:
                if (current is null || !Matches(current, after!)) return Result<JsonObject>.Failure(OntologyActionErrors.ChangedSince);
                actions.RemoveObject(current);
                return Result<JsonObject>.Success(EditJson(type, key, OntologyObjectEditOperation.Deleted, after, null, null));
            case OntologyObjectEditOperation.Deleted:
                if (current is not null) return Result<JsonObject>.Failure(OntologyActionErrors.ChangedSince);
                actions.AddObject(NewObject(context, type, key, before!));
                return Result<JsonObject>.Success(EditJson(type, key, OntologyObjectEditOperation.Created, null, before, null));
            default:
                if (current is null || !Matches(current, after!)) return Result<JsonObject>.Failure(OntologyActionErrors.ChangedSince);
                SetProperties(context, current, before!);
                if (binding.Kind == OntologyBackingSourceKind.File)
                    await RestorePatchAsync(context, type, key, after!, patchBefore, logId, cancellationToken);
                return Result<JsonObject>.Success(EditJson(type, key, OntologyObjectEditOperation.Modified, after, before, null));
        }
    }

    // ---- preparation ----

    private async Task<Result<Context>> LoadAsync(Guid tenantId, Guid userId, Guid packId, Guid? versionId, CancellationToken cancellationToken)
    {
        var pack = await packs.GetAsync(tenantId, packId, cancellationToken);
        if (pack is null) return Result<Context>.Failure(OntologyErrors.PackNotFound);
        var denied = await workspaceAccess.AuthorizeAsync(pack, userId, OntologyAccessRequirement.View, cancellationToken);
        if (denied is not null) return Result<Context>.Failure(denied.Type == ErrorType.NotFound ? OntologyErrors.PackNotFound : denied);
        var version = versionId is { } id
            ? await packs.GetPublishedVersionAsync(tenantId, id, cancellationToken)
            : await packs.GetLatestPublishedAsync(tenantId, packId, cancellationToken);
        if (version is null || version.PackId != packId) return Result<Context>.Failure(OntologyEngineErrors.NoPublishedVersion);
        var model = OntologyModelCodec.FromVersion(pack, version);
        return Result<Context>.Success(new(pack, version, model, new(tenantId, packId, version.Id, model)));
    }

    private async Task<AppError?> AuthorizeWriteAsync(Context context, Guid userId, OntologyAccessRequirement requirement, CancellationToken cancellationToken)
    {
        if (context.Pack.ArchivedAt is not null) return OntologyErrors.PackArchived;
        var denied = await workspaceAccess.AuthorizeAsync(context.Pack, userId, requirement, cancellationToken);
        return denied is null ? null : requirement == OntologyAccessRequirement.Edit && denied.Type == ErrorType.Forbidden ? OntologyActionErrors.EditorRequired : denied;
    }

    private async Task<Result<Prepared>> PrepareAsync(Context context, Guid userId, ActionTypeDefinition action, JsonElement parameters,
        CancellationToken cancellationToken)
    {
        var read = OntologyActionPlanner.ReadParameters(context.Model, action, parameters);
        if (!read.IsSuccess) return Result<Prepared>.Failure(read.Error!);
        var (values, keys, normalized) = read.Value;
        var rows = new Dictionary<string, ObjectRowResponse>(StringComparer.Ordinal);
        foreach (var (name, key) in keys)
        {
            var parameter = action.Parameters!.First(item => item.ApiName == name);
            // A parameter may name an interface: the key is looked up in every implementing type.
            var candidates = context.Model.ObjectTypes.FirstOrDefault(item => item.ApiName == parameter.ObjectType) is { } concrete
                ? [concrete]
                : context.Model.Implementers(parameter.ObjectType!);
            var matches = new List<ObjectRowResponse>();
            foreach (var type in candidates)
            {
                var found = await objects.QueryInScopeAsync(context.Scope, userId, new ObjectQueryRequest(type.ApiName,
                    [new ObjectFilterRequest(type.PrimaryKeyProperty, Domain.Interfaces.OntologyFilterOperator.Equals, JsonSerializer.SerializeToElement(key))],
                    Limit: 1), 1, cancellationToken);
                if (!found.IsSuccess) return Result<Prepared>.Failure(found.Error!);
                matches.AddRange(found.Value!.Objects.Take(1).Select(row => row with { ObjectType = type.ApiName }));
            }
            if (matches.Count == 0)
            {
                var typeName = context.Model.ObjectTypes.FirstOrDefault(item => item.ApiName == parameter.ObjectType)?.DisplayName
                    ?? context.Model.InterfaceList.FirstOrDefault(item => item.ApiName == parameter.ObjectType)?.DisplayName ?? parameter.ObjectType;
                return Result<Prepared>.Failure(OntologyActionErrors.Invalid("ONTOLOGY_ACTION_OBJECT_NOT_FOUND", $"No {typeName} '{key}' was found for '{parameter.DisplayName}'.", ("objectType", typeName), ("key", key), ("parameter", parameter.DisplayName)));
            }
            if (matches.Count > 1)
                return Result<Prepared>.Failure(OntologyActionErrors.Invalid("ONTOLOGY_ACTION_OBJECT_AMBIGUOUS", $"'{key}' is a {string.Join(" and a ", matches.Select(row => row.ObjectType))}; '{parameter.DisplayName}' must name one object.", ("key", key), ("objectTypes", string.Join(" and a ", matches.Select(row => row.ObjectType))), ("parameter", parameter.DisplayName)));
            rows[name] = matches[0];
        }
        // Function rules compute from the stored object, never from the caller's view, which may hide restricted properties.
        var stored = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var rule in (action.Rules ?? []).Where(item => item.Kind == OntologyActionRuleKind.CallFunction))
            if (OntologyActionRules.ParameterName(rule.Object) is { } name && rows.TryGetValue(name, out var target) &&
                context.Model.Datasources.FirstOrDefault(binding => binding.ObjectType == target.ObjectType)?.Kind is OntologyBackingSourceKind.File or OntologyBackingSourceKind.Native &&
                await actions.GetObjectForUpdateAsync(context.Pack.TenantId, context.Pack.Id, target.ObjectType!, target.PrimaryKey, cancellationToken) is { } entity)
                stored[name] = entity.Properties.RootElement.Clone();
        // Many-to-many link rules need the join objects that already pair the two objects.
        var joinKeys = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var rule in (action.Rules ?? []).Where(item => item.Kind is OntologyActionRuleKind.AddLink or OntologyActionRuleKind.RemoveLink))
        {
            var link = context.Model.LinkTypes.FirstOrDefault(item => item.ApiName == rule.LinkType);
            if (link is not { Cardinality: OntologyLinkCardinality.ManyToMany, Through: { } through }) continue;
            if (!rows.TryGetValue(OntologyActionRules.ParameterName(rule.From) ?? "", out var from) ||
                !rows.TryGetValue(OntologyActionRules.ParameterName(rule.To) ?? "", out var to)) continue;
            var join = context.Model.ObjectTypes.First(item => item.ApiName == through.ObjectType);
            var pairs = await objects.QueryInScopeAsync(context.Scope, userId, new ObjectQueryRequest(join.ApiName,
                [
                    new ObjectFilterRequest(through.SourceKeyProperty, Domain.Interfaces.OntologyFilterOperator.Equals, JsonSerializer.SerializeToElement(from.PrimaryKey)),
                    new ObjectFilterRequest(through.TargetKeyProperty, Domain.Interfaces.OntologyFilterOperator.Equals, JsonSerializer.SerializeToElement(to.PrimaryKey))
                ], Limit: 20, Properties: [join.PrimaryKeyProperty]), 20, cancellationToken);
            if (!pairs.IsSuccess) return Result<Prepared>.Failure(pairs.Error!);
            joinKeys[ResolvedParameters.JoinKey(link.ApiName, from.PrimaryKey, to.PrimaryKey)] = pairs.Value!.Objects.Select(row => row.PrimaryKey).ToArray();
        }
        var resolved = new ResolvedParameters(values, rows, normalized, stored, joinKeys);
        if (OntologyActionPlanner.FailedCriterion(action, resolved) is { } message)
            return Result<Prepared>.Failure(OntologyActionErrors.CriterionFailed(message).WithValues(("message", message)));
        var plan = OntologyActionPlanner.Plan(context.Model, action, resolved, _clock.GetUtcNow().UtcDateTime,
            OntologyActionPlanner.NewNativeKey);
        if (!plan.IsSuccess) return Result<Prepared>.Failure(plan.Error!);
        return Result<Prepared>.Success(new(action, resolved, plan.Value!, OntologyActionPlanner.Summary(action, resolved)));
    }

    // ---- execution ----

    private async Task<Result<ActionResultResponse>> ExecuteAsync(Context context, Guid requesterId, Guid? approverId, Prepared prepared,
        OntologyActionProposalEntity? proposal, CancellationToken cancellationToken, int automationDepth = -1)
    {
        var tenantId = context.Pack.TenantId;
        var actorId = approverId ?? requesterId;
        var logId = Guid.CreateVersion7();
        var edits = new JsonArray();
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        // Re-indexing takes the same lock while it re-applies edit patches, so neither overwrites the other.
        await actions.LockPackAsync(tenantId, context.Pack.Id, cancellationToken);
        // System writers save through their owning service, so they run first and everything else joins the transaction.
        foreach (var edit in prepared.Edits.OrderBy(item =>
                     context.Model.Datasources.First(binding => binding.ObjectType == item.ObjectType).Kind == OntologyBackingSourceKind.System ? 0 : 1))
        {
            var applied = await ApplyEditAsync(context, actorId, requesterId, edit, logId, cancellationToken);
            if (!applied.IsSuccess)
            {
                actions.DiscardChanges();
                return Result<ActionResultResponse>.Failure(applied.Error!);
            }
            edits.Add(applied.Value);
        }
        var now = _clock.GetUtcNow().UtcDateTime;
        var entry = new OntologyActionLogEntryEntity
        {
            Id = logId,
            TenantId = tenantId,
            PackId = context.Pack.Id,
            VersionId = context.Version.Id,
            ActionType = prepared.Action.ApiName,
            ProposalId = proposal?.Id,
            RequestedByUserId = requesterId,
            ApprovedByUserId = approverId,
            AgentId = proposal?.AgentId,
            RunId = proposal?.RunId,
            Parameters = JsonSerializer.SerializeToDocument(prepared.Parameters.Normalized),
            Edits = JsonSerializer.SerializeToDocument(edits),
            Summary = prepared.Summary,
            CreatedAt = now
        };
        actions.AddLogEntry(entry);
        await EnqueueAutomationsAsync(context, prepared.Action.ApiName, edits, logId, automationDepth + 1, now, cancellationToken);
        if (proposal is not null)
        {
            proposal.Status = OntologyActionProposalStatus.Applied;
            proposal.DecidedByUserId = actorId;
            proposal.DecidedAt = now;
            proposal.ActionLogId = logId;
            proposal.UpdatedAt = now;
        }
        if (!await actions.TrySaveChangesAsync(cancellationToken)) return Result<ActionResultResponse>.Failure(OntologyActionErrors.Conflict);
        await transaction.CommitAsync(cancellationToken);
        await AuditAsync(tenantId, actorId, approverId is null ? AuditActions.OntologyActionApplied : AuditActions.OntologyActionApproved,
            AuditEntityTypes.OntologyActionLogEntry, logId, new { packId = context.Pack.Id, actionType = prepared.Action.ApiName, proposalId = proposal?.Id });
        var response = proposal is null ? null : await ToResponseAsync(proposal, actorId, context.Pack, cancellationToken);
        return Result<ActionResultResponse>.Success(new(OntologyActionOutcome.Applied, prepared.Summary, logId, response,
            await VisibleEditsAsync(tenantId, actorId, context.Pack, EditsOf(entry.Edits), cancellationToken)));
    }

    private async Task<Result<JsonObject>> ApplyEditAsync(Context context, Guid actorId, Guid requesterId, PlannedEdit edit, Guid logId,
        CancellationToken cancellationToken)
    {
        var tenantId = context.Pack.TenantId;
        var binding = context.Model.Datasources.First(item => item.ObjectType == edit.ObjectType);
        var values = new JsonObject(edit.Values.Select(pair => KeyValuePair.Create(pair.Key, pair.Value?.DeepClone())));
        if (binding.Kind == OntologyBackingSourceKind.System)
        {
            var writer = systemWriters.FirstOrDefault(item => item.Key == binding.Source);
            if (writer is null) return Result<JsonObject>.Failure(OntologyActionErrors.Invalid("ONTOLOGY_ACTION_SYSTEM_SOURCE_READ_ONLY", $"The system source '{binding.Source}' cannot be edited.", ("source", binding.Source)));
            // System records belong to the person they were read for: the requester.
            var written = await writer.ModifyAsync(tenantId, requesterId, edit.PrimaryKey, ToFields(binding, values), null, cancellationToken);
            if (!written.IsSuccess) return Result<JsonObject>.Failure(written.Error!);
            var previous = FromFields(binding, written.Value!);
            return Result<JsonObject>.Success(EditJson(edit.ObjectType, edit.PrimaryKey, edit.Operation, previous, values, null));
        }
        if (edit.Operation == OntologyObjectEditOperation.Created)
        {
            if (await actions.GetObjectForUpdateAsync(tenantId, context.Pack.Id, edit.ObjectType, edit.PrimaryKey, cancellationToken) is not null)
                return Result<JsonObject>.Failure(OntologyActionErrors.Invalid("ONTOLOGY_ACTION_OBJECT_EXISTS", $"A {edit.ObjectType} '{edit.PrimaryKey}' already exists.", ("objectType", edit.ObjectType), ("key", edit.PrimaryKey)));
            actions.AddObject(NewObject(context, edit.ObjectType, edit.PrimaryKey, values));
            return Result<JsonObject>.Success(EditJson(edit.ObjectType, edit.PrimaryKey, edit.Operation, null, values, null));
        }
        var current = await actions.GetObjectForUpdateAsync(tenantId, context.Pack.Id, edit.ObjectType, edit.PrimaryKey, cancellationToken);
        if (current is null) return Result<JsonObject>.Failure(OntologyActionErrors.Conflict);
        var properties = JsonNode.Parse(current.Properties.RootElement.GetRawText())!.AsObject();
        if (edit.Operation == OntologyObjectEditOperation.Deleted)
        {
            actions.RemoveObject(current);
            return Result<JsonObject>.Success(EditJson(edit.ObjectType, edit.PrimaryKey, edit.Operation, properties, null, null));
        }
        var before = new JsonObject(values.Select(pair => KeyValuePair.Create(pair.Key, properties[pair.Key]?.DeepClone())));
        SetProperties(context, current, values);
        JsonObject? patchBefore = null;
        if (binding.Kind == OntologyBackingSourceKind.File)
            patchBefore = await MergePatchAsync(context, edit.ObjectType, edit.PrimaryKey, values, logId, cancellationToken);
        return Result<JsonObject>.Success(EditJson(edit.ObjectType, edit.PrimaryKey, edit.Operation, before, values, patchBefore));
    }

    // Records the edit as a patch over the file row; returns what the patch held for these properties before
    // (properties it did not hold are absent), which revert restores.
    private async Task<JsonObject> MergePatchAsync(Context context, string type, string key, JsonObject values, Guid logId, CancellationToken cancellationToken)
    {
        var edit = await actions.GetEditAsync(context.Pack.TenantId, context.Pack.Id, type, key, cancellationToken);
        var patch = edit is null ? new JsonObject() : JsonNode.Parse(edit.Properties.RootElement.GetRawText())!.AsObject();
        var previous = new JsonObject();
        foreach (var (name, value) in values)
        {
            if (patch.ContainsKey(name)) previous[name] = patch[name]?.DeepClone();
            patch[name] = value?.DeepClone();
        }
        var now = _clock.GetUtcNow().UtcDateTime;
        if (edit is null)
            actions.AddEdit(new OntologyObjectEditEntity
            {
                TenantId = context.Pack.TenantId,
                PackId = context.Pack.Id,
                ObjectType = type,
                PrimaryKey = key,
                Properties = JsonSerializer.SerializeToDocument(patch),
                LastActionLogId = logId,
                CreatedAt = now,
                UpdatedAt = now
            });
        else
        {
            edit.Properties = JsonSerializer.SerializeToDocument(patch);
            edit.LastActionLogId = logId;
            edit.Orphaned = false;
            edit.UpdatedAt = now;
        }
        return previous;
    }

    private async Task RestorePatchAsync(Context context, string type, string key, JsonObject after, JsonObject? patchBefore, Guid logId,
        CancellationToken cancellationToken)
    {
        var edit = await actions.GetEditAsync(context.Pack.TenantId, context.Pack.Id, type, key, cancellationToken);
        if (edit is null) return;
        var patch = JsonNode.Parse(edit.Properties.RootElement.GetRawText())!.AsObject();
        foreach (var (name, _) in after)
        {
            if (patchBefore is not null && patchBefore.ContainsKey(name)) patch[name] = patchBefore[name]?.DeepClone();
            else patch.Remove(name);
        }
        if (patch.Count == 0) actions.RemoveEdit(edit);
        else
        {
            edit.Properties = JsonSerializer.SerializeToDocument(patch);
            edit.LastActionLogId = logId;
            edit.UpdatedAt = _clock.GetUtcNow().UtcDateTime;
        }
    }

    private void SetProperties(Context context, OntologyObjectEntity item, JsonObject values)
    {
        var properties = JsonNode.Parse(item.Properties.RootElement.GetRawText())!.AsObject();
        foreach (var (name, value) in values) properties[name] = value?.DeepClone();
        item.Properties = JsonSerializer.SerializeToDocument(properties);
        item.Title = TitleOf(context.Model, item.ObjectType, item.PrimaryKey, properties);
        item.Version++;
        item.UpdatedAt = _clock.GetUtcNow().UtcDateTime;
    }

    private OntologyObjectEntity NewObject(Context context, string type, string key, JsonObject properties)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        return new OntologyObjectEntity
        {
            TenantId = context.Pack.TenantId,
            PackId = context.Pack.Id,
            ObjectType = type,
            PrimaryKey = key,
            Title = TitleOf(context.Model, type, key, properties),
            Properties = JsonSerializer.SerializeToDocument(properties),
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    private static string? TitleOf(OntologyModel model, string type, string key, JsonObject properties)
    {
        var definition = model.ObjectTypes.First(item => item.ApiName == type);
        var title = OntologyActionPlanner.TextOf(properties[definition.TitleProperty]) ?? key;
        return title.Length <= 300 ? title : string.Concat(title.AsSpan(0, 299), "…");
    }

    private static bool Matches(OntologyObjectEntity item, JsonObject expected)
    {
        var properties = JsonNode.Parse(item.Properties.RootElement.GetRawText())!.AsObject();
        return expected.All(pair => JsonNode.DeepEquals(properties[pair.Key], pair.Value));
    }

    // ---- proposals ----

    private async Task<OntologyActionProposalEntity> CreateProposalAsync(Context context, Guid userId, ActionProposalOrigin? origin, Prepared prepared,
        CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var proposal = new OntologyActionProposalEntity
        {
            TenantId = context.Pack.TenantId,
            PackId = context.Pack.Id,
            VersionId = context.Version.Id,
            ActionType = prepared.Action.ApiName,
            Parameters = JsonSerializer.SerializeToDocument(prepared.Parameters.Normalized),
            Summary = prepared.Summary,
            Confirmation = prepared.Action.Confirmation,
            RequestedByUserId = userId,
            AgentId = origin?.AgentId,
            RunId = origin?.RunId,
            SessionId = origin?.SessionId,
            ExpiresAt = now + ProposalLifetime,
            CreatedAt = now,
            UpdatedAt = now
        };
        actions.AddProposal(proposal);
        await actions.TrySaveChangesAsync(cancellationToken);
        if (proposal.Confirmation == OntologyActionConfirmation.ApproverConfirms)
            await notifier.ApprovalRequestedAsync(context.Pack, proposal, cancellationToken);
        return proposal;
    }

    // Approval proposals are visible to the workspace; agent proposals only to the person they were made for.
    private async Task<bool> CanSeeAsync(OntologyActionProposalEntity proposal, Guid userId, OntologyPackEntity pack, CancellationToken cancellationToken) =>
        proposal.RequestedByUserId == userId ||
        proposal.Confirmation == OntologyActionConfirmation.ApproverConfirms &&
        await workspaceAccess.AuthorizeAsync(pack, userId, OntologyAccessRequirement.View, cancellationToken) is null;

    private async Task<AppError?> CheckDecisionAsync(OntologyActionProposalEntity proposal, Guid userId, OntologyPackEntity pack, bool approve,
        CancellationToken cancellationToken)
    {
        if (proposal.Status != OntologyActionProposalStatus.Pending) return OntologyActionErrors.NotPending;
        if (proposal.ExpiresAt <= _clock.GetUtcNow().UtcDateTime)
        {
            await DecideAsync(proposal, null, OntologyActionProposalStatus.Expired, null, cancellationToken);
            return OntologyActionErrors.Expired;
        }
        if (pack.ArchivedAt is not null) return OntologyErrors.PackArchived;
        if (proposal.Confirmation == OntologyActionConfirmation.ApproverConfirms)
        {
            // The requester may withdraw a request; deciding on someone else's needs an owner.
            if (!approve && proposal.RequestedByUserId == userId) return null;
            var owner = await workspaceAccess.AuthorizeAsync(pack, userId, OntologyAccessRequirement.Manage, cancellationToken);
            return owner is null && proposal.RequestedByUserId != userId ? null : OntologyActionErrors.OwnerRequired;
        }
        if (proposal.RequestedByUserId != userId) return OntologyActionErrors.NotRequester;
        if (!approve) return null;
        var editor = await workspaceAccess.AuthorizeAsync(pack, userId, OntologyAccessRequirement.Edit, cancellationToken);
        return editor is null ? null : OntologyActionErrors.EditorRequired;
    }

    public async Task CancelProposalsOfFailedReplyAsync(Guid tenantId, IReadOnlyCollection<Guid> proposalIds, CancellationToken cancellationToken)
    {
        var pending = await actions.ListPendingAsync(tenantId, proposalIds, cancellationToken);
        if (pending.Count == 0) return;
        var now = _clock.GetUtcNow().UtcDateTime;
        foreach (var proposal in pending)
        {
            proposal.Status = OntologyActionProposalStatus.Cancelled;
            proposal.DecidedAt = now;
            proposal.UpdatedAt = now;
        }
        await actions.TrySaveChangesAsync(cancellationToken);
    }

    public async Task<int> ExpirePendingAsync(int limit, CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var expired = await actions.ListExpiredPendingAsync(now, limit, cancellationToken);
        foreach (var proposal in expired)
        {
            proposal.Status = OntologyActionProposalStatus.Expired;
            proposal.DecidedAt = now;
            proposal.UpdatedAt = now;
        }
        // Decisions refuse expired proposals (CheckDecisionAsync), so the sweep never races a valid decision.
        return expired.Count > 0 && await actions.TrySaveChangesAsync(cancellationToken) ? expired.Count : 0;
    }

    private async Task DecideAsync(OntologyActionProposalEntity proposal, Guid? userId, OntologyActionProposalStatus status, string? failure,
        CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        proposal.Status = status;
        proposal.DecidedByUserId = userId;
        proposal.DecidedAt = now;
        proposal.FailureMessage = failure is null ? null : failure.Length <= 1000 ? failure : failure[..1000];
        proposal.UpdatedAt = now;
        await actions.TrySaveChangesAsync(cancellationToken);
    }

    private async Task<ActionProposalResponse> ToResponseAsync(OntologyActionProposalEntity proposal, Guid userId, OntologyPackEntity pack,
        CancellationToken cancellationToken) =>
        (await ToResponsesAsync([proposal], userId, pack, cancellationToken))[0];

    private async Task<IReadOnlyList<ActionProposalResponse>> ToResponsesAsync(IReadOnlyList<OntologyActionProposalEntity> proposals, Guid userId,
        OntologyPackEntity pack, CancellationToken cancellationToken)
    {
        if (proposals.Count == 0) return [];
        var names = await actions.GetUserNamesAsync(pack.TenantId,
            proposals.SelectMany(item => new[] { item.RequestedByUserId, item.DecidedByUserId ?? Guid.Empty }).Where(id => id != Guid.Empty).ToHashSet(),
            cancellationToken);
        var isOwner = await workspaceAccess.AuthorizeAsync(pack, userId, OntologyAccessRequirement.Manage, cancellationToken) is null;
        var isEditor = await workspaceAccess.AuthorizeAsync(pack, userId, OntologyAccessRequirement.Edit, cancellationToken) is null;
        var displayNames = new Dictionary<Guid, IReadOnlyDictionary<string, string>>();
        foreach (var versionId in proposals.Select(item => item.VersionId).Distinct())
        {
            var version = await packs.GetPublishedVersionAsync(pack.TenantId, versionId, cancellationToken);
            displayNames[versionId] = version is null
                ? new Dictionary<string, string>()
                : OntologyModelCodec.FromVersion(pack, version).ActionTypes.ToDictionary(item => item.ApiName, item => item.DisplayName);
        }
        var now = _clock.GetUtcNow().UtcDateTime;
        return proposals.Select(item =>
        {
            var expired = item.Status == OntologyActionProposalStatus.Pending && item.ExpiresAt <= now;
            var status = expired ? OntologyActionProposalStatus.Expired : item.Status;
            var open = status == OntologyActionProposalStatus.Pending && pack.ArchivedAt is null;
            var approval = item.Confirmation == OntologyActionConfirmation.ApproverConfirms;
            var canConfirm = open && (approval ? isOwner && item.RequestedByUserId != userId : item.RequestedByUserId == userId && isEditor);
            var canReject = open && (item.RequestedByUserId == userId || approval && isOwner);
            return new ActionProposalResponse(item.Id, item.PackId, item.ActionType,
                displayNames[item.VersionId].GetValueOrDefault(item.ActionType) ?? item.ActionType, item.Summary, item.Confirmation, status,
                item.Parameters.RootElement.Clone(), item.RequestedByUserId, names.GetValueOrDefault(item.RequestedByUserId), item.AgentId,
                item.RunId, item.SessionId, item.DecidedByUserId, item.DecidedByUserId is { } decider ? names.GetValueOrDefault(decider) : null,
                item.DecidedAt, item.FailureMessage, item.ActionLogId, item.ExpiresAt, item.CreatedAt, canConfirm, canReject);
        }).ToList();
    }

    // ---- automations (P8-D5) ----

    public const int MaxAutomationDepth = 3;

    // Queues the runs of automations this action starts, in the action's transaction, for the person who published the
    // version. An object trigger's conditions are checked against the object after the action.
    private async Task EnqueueAutomationsAsync(Context context, string actionType, JsonArray edits, Guid logId, int depth, DateTime now,
        CancellationToken cancellationToken)
    {
        var automations = context.Model.AutomationList.Where(item => item.Enabled && item.Trigger is not null && item.Effect is not null).ToArray();
        if (automations.Length == 0 || context.Version.PublishedByUserId is not { } principal) return;
        if (depth > MaxAutomationDepth)
        {
            logger.LogWarning("Automation chain stopped. PackId={PackId}, Depth={Depth}", context.Pack.Id, depth);
            return;
        }
        OntologyAutomationRunEntity Run(AutomationDefinition automation, string? type, string? key) => new()
        {
            TenantId = context.Pack.TenantId,
            PackId = context.Pack.Id,
            VersionId = context.Version.Id,
            AutomationApiName = automation.ApiName,
            TriggerKind = automation.Trigger.Kind,
            EffectKind = automation.Effect.Kind,
            PrincipalUserId = principal,
            ObjectType = type,
            ObjectKey = key,
            TriggerLogId = logId,
            Depth = depth,
            NextAttemptAt = now,
            CreatedAt = now
        };
        foreach (var automation in automations.Where(item => item.Trigger.Kind == OntologyAutomationTriggerKind.ActionApplied &&
                     item.Trigger.ActionType == actionType))
            actions.AddAutomationRun(Run(automation, null, null));
        foreach (var edit in edits.OfType<JsonObject>())
        {
            var type = edit["objectType"]!.GetValue<string>();
            var key = edit["primaryKey"]!.GetValue<string>();
            var operation = Enum.Parse<OntologyObjectEditOperation>(edit["operation"]!.GetValue<string>());
            foreach (var automation in automations.Where(item => item.Trigger.Kind == OntologyAutomationTriggerKind.ObjectChanged &&
                         item.Trigger.ObjectType == type && (item.Trigger.Operations is not { Count: > 0 } kinds || kinds.Contains(operation))))
            {
                if (automation.Trigger.Conditions is { Count: > 0 } conditions)
                {
                    var objectType = context.Model.ObjectTypes.FirstOrDefault(item => item.ApiName == type);
                    if (objectType is null) continue;
                    // The object as it is after the action: the stored row (tracked, already changed), or the snapshot.
                    var stored = operation == OntologyObjectEditOperation.Deleted
                        ? null
                        : await actions.GetObjectForUpdateAsync(context.Pack.TenantId, context.Pack.Id, type, key, cancellationToken);
                    var properties = stored?.Properties.RootElement ??
                        JsonSerializer.SerializeToElement(edit[operation == OntologyObjectEditOperation.Deleted ? "before" : "after"]);
                    var kinds = OntologyValues.KindsOf(objectType, context.Model);
                    var matches = true;
                    foreach (var condition in conditions)
                    {
                        var filter = OntologyObjectService.BuildFilter(objectType, kinds,
                            new ObjectFilterRequest(condition.Property, condition.Operator, condition.Value));
                        matches &= filter.IsSuccess && OntologyObjectEvaluator.Matches(properties, filter.Value!);
                    }
                    if (!matches) continue;
                }
                actions.AddAutomationRun(Run(automation, type, key));
            }
        }
    }

    // ---- helpers ----

    private static IReadOnlyList<string>? AllowedValuesOf(OntologyModel model, string? valueType) =>
        model.ValueTypes.FirstOrDefault(item => item.ApiName == valueType)?.Constraints?.AllowedValues;

    private static JsonObject EditJson(string type, string key, OntologyObjectEditOperation operation, JsonObject? before, JsonObject? after,
        JsonObject? patchBefore)
    {
        var edit = new JsonObject
        {
            ["objectType"] = type,
            ["primaryKey"] = key,
            ["operation"] = operation.ToString(),
            ["before"] = before?.DeepClone(),
            ["after"] = after?.DeepClone()
        };
        if (patchBefore is not null) edit["patchBefore"] = patchBefore.DeepClone();
        return edit;
    }

    private static IReadOnlyList<ObjectEditResponse> EditsOf(JsonDocument edits) =>
        edits.RootElement.EnumerateArray().Select(edit => new ObjectEditResponse(
            edit.GetProperty("objectType").GetString()!, edit.GetProperty("primaryKey").GetString()!,
            Enum.Parse<OntologyObjectEditOperation>(edit.GetProperty("operation").GetString()!),
            edit.TryGetProperty("before", out var before) && before.ValueKind != JsonValueKind.Null ? before.Clone() : null,
            edit.TryGetProperty("after", out var after) && after.ValueKind != JsonValueKind.Null ? after.Clone() : null)).ToList();

    // The edits as this person may see them (object security policies, P8-D2): a function rule may have changed a property
    // the person cannot read.
    private async Task<IReadOnlyList<ObjectEditResponse>> VisibleEditsAsync(Guid tenantId, Guid userId, OntologyPackEntity pack,
        IReadOnlyList<ObjectEditResponse> edits, CancellationToken cancellationToken) =>
        Masked(edits, await objects.SnapshotMaskAsync(tenantId, userId, pack,
            edits.Select(edit => (edit.ObjectType, edit.PrimaryKey)).ToHashSet(), cancellationToken));

    private static IReadOnlyList<ObjectEditResponse> Masked(IReadOnlyList<ObjectEditResponse> edits, OntologySnapshotMask? mask)
    {
        if (mask is null) return edits;
        var visible = new List<ObjectEditResponse>(edits.Count);
        foreach (var edit in edits)
            if (mask.TryMask(edit.ObjectType, edit.PrimaryKey, edit.Before, edit.After, out var before, out var after))
                visible.Add(edit with { Before = before, After = after });
        return visible;
    }

    private static JsonNode? Node(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? JsonNode.Parse(value.GetRawText()) : null;

    private static Dictionary<string, JsonNode?> ToFields(DatasourceBindingDefinition binding, JsonObject properties) =>
        properties.ToDictionary(pair => binding.Mappings.First(mapping => mapping.Property == pair.Key).SourceField, pair => pair.Value?.DeepClone());

    private static JsonObject FromFields(DatasourceBindingDefinition binding, IReadOnlyDictionary<string, JsonNode?> fields) =>
        new(fields.Select(pair => KeyValuePair.Create(binding.Mappings.First(mapping => mapping.SourceField == pair.Key).Property, pair.Value?.DeepClone())));

    private static string Bounded(string text) =>
        text.Length <= OntologyActionPlanner.MaxSummaryLength ? text : string.Concat(text.AsSpan(0, OntologyActionPlanner.MaxSummaryLength - 1), "…");

    private async Task AuditAsync(Guid tenantId, Guid userId, string action, string entityType, Guid entityId, object metadata)
    {
        try
        {
            await auditLogWriter.WriteAsync(new AuditLogEntry(tenantId, userId, action, entityType, entityId, AuditOutcome.Succeeded,
                null, null, null, JsonSerializer.SerializeToDocument(metadata)), CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Ontology action audit {Action} could not be written for {EntityId}.", action, entityId);
        }
    }
}
