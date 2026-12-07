using Lumora.Core.Application.Features.Agents.Runtime;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Access;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using FluentValidation;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Agents.Services;

public sealed class AgentGroupConversationService(
    IAgentGroupRepository groups,
    IAgentGroupAttachmentService attachments,
    IAgentAccessService access,
    IAgentProviderResourceCleanupService providerResources,
    IValidator<SendAgentGroupMessageRequest> validator,
    IAgentGroupRunSignal signal,
    IAgentRunRepository agentRuns,
    ILogger<AgentGroupConversationService> logger,
    Ontology.Actions.IOntologyActionService? ontologyActions = null,
    Billing.Interfaces.IUsageLimitService? usageLimits = null) : IAgentGroupConversationService
{
    public const string StoppedNotice = "Stopped by the user.";
    private const int StateMessageLimit = 100;

    public async Task<Result<AgentChatPageResponse<AgentGroupConversationResponse>>> ListConversationsAsync(
        Guid tenantId, Guid userId, Guid groupId, string? cursor, int pageSize, CancellationToken cancellationToken)
    {
        if (pageSize is < 1 or > 100 || !AgentGroupMapping.TryDecodeCursor(cursor, out var before, out var beforeId))
            return Result<AgentChatPageResponse<AgentGroupConversationResponse>>.Failure(AgentGroupErrors.InvalidPagination);
        if (await groups.GetForOwnerAsync(groupId, tenantId, userId, cancellationToken) is null)
            return Result<AgentChatPageResponse<AgentGroupConversationResponse>>.Failure(AgentGroupErrors.NotFound);
        var items = await groups.ListConversationsAsync(tenantId, userId, groupId, before, beforeId, pageSize + 1,
            cancellationToken);
        var page = items.Take(pageSize).ToArray();
        return Result<AgentChatPageResponse<AgentGroupConversationResponse>>.Success(new(
            page.Select(AgentGroupMapping.Conversation).ToArray(),
            items.Count > pageSize ? AgentGroupMapping.EncodeCursor(page[^1].UpdatedAt, page[^1].Id) : null));
    }

    public async Task<Result<AgentGroupConversationResponse>> UpdateConversationAsync(
        Guid tenantId, Guid userId, Guid groupId, Guid conversationId, UpdateAgentGroupConversationRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Title) || request.Title.Trim().Length > 200 || request.Title.Any(char.IsControl) ||
            request.Status is not (AgentChatSessionStatus.Active or AgentChatSessionStatus.Archived))
            return Result<AgentGroupConversationResponse>.Failure(AgentGroupErrors.InvalidConversationUpdate);
        var conversation = await groups.GetConversationAsync(conversationId, groupId, tenantId, userId, cancellationToken);
        if (conversation is null) return Result<AgentGroupConversationResponse>.Failure(AgentGroupErrors.ConversationNotFound);
        conversation.Title = request.Title.Trim();
        conversation.Status = request.Status;
        await groups.SaveAsync(null, [], cancellationToken);
        return Result<AgentGroupConversationResponse>.Success(AgentGroupMapping.Conversation(conversation));
    }

    public async Task<Result> DeleteConversationAsync(
        Guid tenantId, Guid userId, Guid groupId, Guid conversationId, CancellationToken cancellationToken)
    {
        var conversation = await groups.GetConversationAsync(conversationId, groupId, tenantId, userId, cancellationToken);
        if (conversation is null) return Result.Failure(AgentGroupErrors.ConversationNotFound);
        var now = DateTime.UtcNow;
        await AgentGroupService.StopActiveRunsAsync(groups, tenantId, [conversation.Id], now, cancellationToken);
        conversation.DeletedAt = now;
        conversation.UpdatedAt = now;
        var providerIds = await groups.ListProviderConversationIdsAsync(tenantId, [conversation.Id], cancellationToken);
        await groups.SaveAsync(null, [], cancellationToken);
        await attachments.DeleteForConversationsAsync(tenantId, groupId, [conversation.Id], cancellationToken);
        await AgentGroupService.CleanupProviderConversationsAsync(providerResources, logger, providerIds, cancellationToken);
        return Result.Success();
    }

    public async Task<Result<int>> DeleteAllConversationsAsync(
        Guid tenantId, Guid userId, Guid groupId, CancellationToken cancellationToken)
    {
        if (await groups.GetForOwnerAsync(groupId, tenantId, userId, cancellationToken) is null)
            return Result<int>.Failure(AgentGroupErrors.NotFound);
        var owned = await groups.ListConversationsForGroupAsync(tenantId, groupId, cancellationToken);
        var ids = owned.Select(conversation => conversation.Id).ToArray();
        var now = DateTime.UtcNow;
        await AgentGroupService.StopActiveRunsAsync(groups, tenantId, ids, now, cancellationToken);
        foreach (var conversation in owned)
        {
            conversation.DeletedAt = now;
            conversation.UpdatedAt = now;
        }
        var providerIds = await groups.ListProviderConversationIdsAsync(tenantId, ids, cancellationToken);
        await groups.SaveAsync(null, [], cancellationToken);
        await attachments.DeleteForConversationsAsync(tenantId, groupId, ids, cancellationToken);
        await AgentGroupService.CleanupProviderConversationsAsync(providerResources, logger, providerIds, cancellationToken);
        return Result<int>.Success(owned.Count);
    }

    public async Task<Result<AgentChatPageResponse<AgentGroupMessageResponse>>> ListMessagesAsync(
        Guid tenantId, Guid userId, Guid groupId, Guid conversationId, string? cursor, int pageSize,
        CancellationToken cancellationToken)
    {
        if (pageSize is < 1 or > 100 || !AgentGroupMapping.TryDecodeSequenceCursor(cursor, out var before))
            return Result<AgentChatPageResponse<AgentGroupMessageResponse>>.Failure(AgentGroupErrors.InvalidPagination);
        if (await groups.GetConversationAsync(conversationId, groupId, tenantId, userId, cancellationToken) is null)
            return Result<AgentChatPageResponse<AgentGroupMessageResponse>>.Failure(AgentGroupErrors.ConversationNotFound);
        var items = await groups.ListMessagesBeforeAsync(tenantId, conversationId, before, pageSize + 1, cancellationToken);
        var page = items.Take(pageSize).ToArray();
        return Result<AgentChatPageResponse<AgentGroupMessageResponse>>.Success(new(
            await MessagesAsync(tenantId, userId, conversationId, page, cancellationToken),
            items.Count > pageSize ? AgentGroupMapping.EncodeSequenceCursor(page[^1].Sequence) : null));
    }

    public async Task<Result<AgentGroupStateResponse>> GetStateAsync(
        Guid tenantId, Guid userId, Guid groupId, Guid conversationId, long afterSequence,
        CancellationToken cancellationToken)
    {
        if (afterSequence < 0) return Result<AgentGroupStateResponse>.Failure(AgentGroupErrors.InvalidPagination);
        var conversation = await groups.GetConversationAsync(conversationId, groupId, tenantId, userId, cancellationToken);
        if (conversation is null) return Result<AgentGroupStateResponse>.Failure(AgentGroupErrors.ConversationNotFound);
        var messages = await groups.ListMessagesAfterAsync(tenantId, conversationId, afterSequence, StateMessageLimit,
            cancellationToken);
        var run = await groups.GetLatestRunAsync(tenantId, conversationId, cancellationToken);
        return Result<AgentGroupStateResponse>.Success(new(AgentGroupMapping.Conversation(conversation),
            await MessagesAsync(tenantId, userId, conversationId, messages, cancellationToken), run is null ? null : AgentGroupMapping.Run(run)));
    }

    // Member replies made with functions carry their trace summary, sources and the action proposals they made.
    private async Task<AgentGroupMessageResponse[]> MessagesAsync(Guid tenantId, Guid userId, Guid conversationId,
        IReadOnlyList<AgentGroupMessageEntity> messages, CancellationToken cancellationToken)
    {
        var replies = messages.Where(message => message.Sender == AgentGroupMessageSender.Agent).Select(message => message.Id).ToArray();
        var traces = (await agentRuns.ListForGroupMessagesAsync(tenantId, conversationId, replies, cancellationToken))
            .ToDictionary(run => run.GroupMessageId!.Value);
        var proposals = ontologyActions is null || traces.Count == 0
            ? []
            : await ontologyActions.ListForRunsAsync(tenantId, userId, traces.Values.Select(run => run.Id).ToArray(), cancellationToken);
        return messages.Select(message =>
        {
            var trace = traces.GetValueOrDefault(message.Id);
            var mapped = AgentGroupMapping.Message(message, trace);
            var own = trace is null ? [] : proposals.Where(proposal => proposal.RunId == trace.Id).ToArray();
            return own.Length == 0 ? mapped : mapped with { Proposals = own };
        }).ToArray();
    }

    // The steps (inputs and outputs) of a member's traced reply, for the person whose conversation it is.
    public async Task<Result<AgentChatRunResponse>> GetRunAsync(
        Guid tenantId, Guid userId, Guid groupId, Guid conversationId, Guid runId, CancellationToken cancellationToken)
    {
        if (await groups.GetConversationAsync(conversationId, groupId, tenantId, userId, cancellationToken) is null)
            return Result<AgentChatRunResponse>.Failure(AgentGroupErrors.ConversationNotFound);
        var run = await agentRuns.GetForGroupAsync(runId, conversationId, tenantId, cancellationToken);
        return run is null
            ? Result<AgentChatRunResponse>.Failure(AgentChatErrors.RunNotFound)
            : Result<AgentChatRunResponse>.Success(AgentRunMapper.Detail(run));
    }

    public async Task<Result<SendAgentGroupMessageResponse>> SendAsync(
        Guid tenantId, Guid userId, Guid groupId, SendAgentGroupMessageRequest request, CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid) return Result<SendAgentGroupMessageResponse>.Failure(AgentValidation.Error(validation));
        if (await ReplayAsync(tenantId, userId, groupId, request.ClientRequestId, cancellationToken) is { } replay)
            return replay;

        var group = await groups.GetForOwnerAsync(groupId, tenantId, userId, cancellationToken);
        if (group is null) return Result<SendAgentGroupMessageResponse>.Failure(AgentGroupErrors.NotFound);
        if (await AgentGroupService.CheckMembersAsync(access, tenantId, userId,
                group.Members.Select(member => member.Agent), cancellationToken) is { } unavailable)
            return Result<SendAgentGroupMessageResponse>.Failure(unavailable);
        if (request.TargetAgentId is Guid explicitTarget && group.Members.All(member => member.AgentId != explicitTarget))
            return Result<SendAgentGroupMessageResponse>.Failure(AgentGroupErrors.TargetNotMember);
        if (usageLimits is not null &&
            await usageLimits.TryStartAsync(userId, tenantId, cancellationToken) is { IsSuccess: false } limited)
            return Result<SendAgentGroupMessageResponse>.Failure(limited.Error!);

        var now = DateTime.UtcNow;
        var text = request.Message.Trim();
        AgentGroupConversationEntity? existing = null;
        if (request.ConversationId is Guid conversationId)
        {
            existing = await groups.GetConversationAsync(conversationId, groupId, tenantId, userId, cancellationToken);
            if (existing is null) return Result<SendAgentGroupMessageResponse>.Failure(AgentGroupErrors.ConversationNotFound);
            if (existing.Status != AgentChatSessionStatus.Active)
                return Result<SendAgentGroupMessageResponse>.Failure(AgentGroupErrors.ConversationReadOnly);
        }
        var files = await attachments.PrepareAsync(tenantId, userId, groupId, existing?.Id, request.AttachmentIds,
            cancellationToken);
        // A concurrent duplicate may have attached these files already; answer it like a replay.
        if (!files.IsSuccess)
            return await ReplayAsync(tenantId, userId, groupId, request.ClientRequestId, cancellationToken)
                ?? Result<SendAgentGroupMessageResponse>.Failure(files.Error!);

        AgentGroupConversationEntity conversation;
        if (existing is not null)
            conversation = existing;
        else
        {
            conversation = new AgentGroupConversationEntity
            {
                TenantId = tenantId,
                GroupId = groupId,
                UserId = userId,
                Title = AgentGroupMapping.Title(text),
                CreatedAt = now,
                UpdatedAt = now
            };
            await groups.AddConversationAsync(conversation, cancellationToken);
        }

        var target = ResolveTarget(group, request.TargetAgentId, text);
        var message = new AgentGroupMessageEntity
        {
            TenantId = tenantId,
            ConversationId = conversation.Id,
            Sender = AgentGroupMessageSender.User,
            Kind = AgentGroupMessageKind.Message,
            TargetAgentId = target,
            Content = text,
            ClientRequestId = request.ClientRequestId,
            CreatedAt = now
        };
        foreach (var file in files.Value!)
        {
            file.ConversationId = conversation.Id;
            file.MessageId = message.Id;
            file.Status = AgentChatAttachmentStatus.Attached;
            message.Attachments.Add(file);
        }
        await groups.AddMessageAsync(message, cancellationToken);
        AgentGroupMapping.Touch(conversation, text, now);

        var run = await groups.GetActiveRunAsync(tenantId, conversation.Id, cancellationToken);
        AgentGroupRunEntity? created = null;
        if (run is null)
        {
            // Earlier user messages were handled by previous runs; only this message and later nudges are pending.
            created = new AgentGroupRunEntity
            {
                TenantId = tenantId,
                GroupId = groupId,
                ConversationId = conversation.Id,
                UserId = userId,
                Step = target is null ? AgentGroupRunStep.Coordinator : AgentGroupRunStep.Member,
                TargetAgentId = target,
                NextAgentId = target,
                AllowedAgentIds = group.Members.Select(member => member.AgentId).ToList(),
                LastHandledUserSequence = conversation.LastSequence,
                CreatedAt = now,
                UpdatedAt = now
            };
            await groups.AddRunAsync(created, cancellationToken);
        }

        var outcome = await groups.SaveAsync(conversation, [message], cancellationToken);
        if (outcome == AgentGroupSaveOutcome.DuplicateClientRequest)
            return await ReplayAsync(tenantId, userId, groupId, request.ClientRequestId, cancellationToken)
                ?? Result<SendAgentGroupMessageResponse>.Failure(AgentGroupErrors.ClientRequestReused);
        if (outcome == AgentGroupSaveOutcome.ActiveRunExists)
            run = await groups.GetActiveRunAsync(tenantId, conversation.Id, cancellationToken);
        else if (created is not null)
            run = created;
        signal.Notify();
        return Result<SendAgentGroupMessageResponse>.Success(new(AgentGroupMapping.Conversation(conversation),
            AgentGroupMapping.Message(message), run is null ? null : AgentGroupMapping.Run(run)));
    }

    public async Task<Result<AgentGroupRunResponse>> StopAsync(
        Guid tenantId, Guid userId, Guid groupId, Guid conversationId, Guid runId, CancellationToken cancellationToken)
    {
        var conversation = await groups.GetConversationAsync(conversationId, groupId, tenantId, userId, cancellationToken);
        var run = conversation is null ? null : await groups.GetRunAsync(runId, cancellationToken);
        if (conversation is null || run is null || run.TenantId != tenantId || run.ConversationId != conversationId)
            return Result<AgentGroupRunResponse>.Failure(AgentGroupErrors.RunNotFound);
        var now = DateTime.UtcNow;
        if (run.Status == AgentGroupRunStatus.Queued ||
            run.Status == AgentGroupRunStatus.Running && (run.LeaseExpiresAt is null || run.LeaseExpiresAt < now))
        {
            run.Status = AgentGroupRunStatus.Stopped;
            run.StopRequested = true;
            run.LeaseOwner = null;
            run.ActiveAgentId = null;
            run.PartialContent = null;
            run.UpdatedAt = now;
            run.CompletedAt = now;
            var notice = new AgentGroupMessageEntity
            {
                TenantId = tenantId,
                Sender = AgentGroupMessageSender.System,
                Kind = AgentGroupMessageKind.Notice,
                RunId = run.Id,
                Content = StoppedNotice,
                CreatedAt = now
            };
            await groups.AddMessageAsync(notice, cancellationToken);
            AgentGroupMapping.Touch(conversation, notice.Content, now);
            await groups.SaveAsync(conversation, [notice], cancellationToken);
        }
        else if (run.Status == AgentGroupRunStatus.Running && !run.StopRequested)
        {
            run.StopRequested = true;
            await groups.SaveAsync(null, [], cancellationToken);
        }
        return Result<AgentGroupRunResponse>.Success(AgentGroupMapping.Run(run));
    }

    public async Task<Result<AgentGroupRunResponse>> RetryAsync(
        Guid tenantId, Guid userId, Guid groupId, Guid conversationId, Guid runId, CancellationToken cancellationToken)
    {
        var conversation = await groups.GetConversationAsync(conversationId, groupId, tenantId, userId, cancellationToken);
        if (conversation is null) return Result<AgentGroupRunResponse>.Failure(AgentGroupErrors.RunNotFound);
        if (conversation.Status != AgentChatSessionStatus.Active)
            return Result<AgentGroupRunResponse>.Failure(AgentGroupErrors.ConversationReadOnly);
        var group = await groups.GetForOwnerAsync(groupId, tenantId, userId, cancellationToken);
        if (group is null) return Result<AgentGroupRunResponse>.Failure(AgentGroupErrors.NotFound);
        if (await AgentGroupService.CheckMembersAsync(access, tenantId, userId,
                group.Members.Select(member => member.Agent), cancellationToken) is { } unavailable)
            return Result<AgentGroupRunResponse>.Failure(unavailable);
        var run = await groups.GetLatestRunAsync(tenantId, conversationId, cancellationToken);
        if (run is null || run.Id != runId) return Result<AgentGroupRunResponse>.Failure(AgentGroupErrors.RunNotRetryable);
        if (run.Status is not (AgentGroupRunStatus.Failed or AgentGroupRunStatus.Stopped))
            return Result<AgentGroupRunResponse>.Failure(AgentGroupErrors.RunNotRetryable);
        var now = DateTime.UtcNow;
        run.Status = AgentGroupRunStatus.Queued;
        run.AllowedAgentIds = group.Members.Select(member => member.AgentId).ToList();
        // A member removed from the group cannot resume its step; the coordinator reassigns the work instead.
        if (run.Step == AgentGroupRunStep.Member &&
            (run.NextAgentId is not Guid next || !run.AllowedAgentIds.Contains(next)))
            AgentGroupRunProcessor.ReturnToCoordinator(run);
        run.ErrorCode = null;
        run.StopRequested = false;
        run.LeaseOwner = null;
        run.LeaseExpiresAt = null;
        run.ActiveAgentId = null;
        run.PartialContent = null;
        run.CompletedAt = null;
        run.UpdatedAt = now;
        if (await groups.SaveAsync(null, [], cancellationToken) == AgentGroupSaveOutcome.ActiveRunExists)
            return Result<AgentGroupRunResponse>.Failure(AgentGroupErrors.RunNotRetryable);
        signal.Notify();
        return Result<AgentGroupRunResponse>.Success(AgentGroupMapping.Run(run));
    }

    /// <summary>Explicit UI target wins; otherwise exactly one non-coordinator "@Name" mention targets that agent.</summary>
    internal static Guid? ResolveTarget(AgentGroupEntity group, Guid? explicitTarget, string message)
    {
        if (explicitTarget is Guid target)
            return target == group.CoordinatorAgentId ? null : target;
        var mentioned = group.Members
            .Where(member => member.AgentId != group.CoordinatorAgentId && Mentions(message, member.Agent.Name))
            .Select(member => member.AgentId)
            .Distinct()
            .ToArray();
        return mentioned.Length == 1 ? mentioned[0] : null;
    }

    private static bool Mentions(string message, string name)
    {
        if (name.Length == 0) return false;
        var token = "@" + name;
        for (var index = message.IndexOf(token, StringComparison.OrdinalIgnoreCase); index >= 0;
             index = message.IndexOf(token, index + 1, StringComparison.OrdinalIgnoreCase))
        {
            var end = index + token.Length;
            if (end == message.Length || !char.IsLetterOrDigit(message[end])) return true;
        }
        return false;
    }

    private async Task<Result<SendAgentGroupMessageResponse>?> ReplayAsync(
        Guid tenantId, Guid userId, Guid groupId, Guid clientRequestId, CancellationToken cancellationToken)
    {
        var existing = await groups.GetMessageByClientRequestIdAsync(tenantId, clientRequestId, cancellationToken);
        if (existing is null) return null;
        var conversation = await groups.GetConversationAsync(existing.ConversationId, groupId, tenantId, userId,
            cancellationToken);
        if (conversation is null) return Result<SendAgentGroupMessageResponse>.Failure(AgentGroupErrors.ClientRequestReused);
        var run = await groups.GetLatestRunAsync(tenantId, conversation.Id, cancellationToken);
        return Result<SendAgentGroupMessageResponse>.Success(new(AgentGroupMapping.Conversation(conversation),
            AgentGroupMapping.Message(existing), run is null ? null : AgentGroupMapping.Run(run)));
    }
}
