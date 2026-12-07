using System.Diagnostics;
using System.Text;
using Lumora.Core.Application.Features.Agents.Access;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Runtime;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Agents.Services;

/// <summary>
/// Advances one claimed group run until it reaches a terminal state. Each step is one agent turn whose result, usage,
/// participant state and run state are saved together, so a crashed worker only repeats the unsaved step.
/// </summary>
public sealed class AgentGroupRunProcessor(
    IAgentGroupRepository groups,
    IAgentChatProviderService provider,
    IAgentProviderResourceCleanupService providerResources,
    IAiUsagePricing pricing,
    IChatAttachmentStorage attachmentStorage,
    AgentRunLoop runLoop,
    IOntologyFunctionRegistry functions,
    IAgentOntologyContextProvider ontologyContext,
    IAgentRunRepository agentRuns,
    IDelegatedPrincipalService principals,
    ILogger<AgentGroupRunProcessor> logger,
    IGroupFileStagingService? groupFiles = null,
    IAgentConnectorResolver? connectorResolver = null) : IAgentGroupRunProcessor
{
    // Functions a member may call in a group: reads (P7-D8), proposals confirmed on the group message's card (Phase 8),
    // and file analysis over the conversation's files staged with the provider (Phase 9, P9-D1).
    public static readonly IReadOnlySet<string> GroupFunctions = new HashSet<string>(StringComparer.Ordinal)
    {
        OntologyFunctionApiNames.KnowledgeSearch, OntologyFunctionApiNames.ObjectsQuery, OntologyFunctionApiNames.ActionsPropose,
        OntologyFunctionApiNames.FilesAnalyze, OntologyFunctionApiNames.WebSearch
    };

    // One member reply driven by the run loop and recorded as a run trace.
    private sealed class TracedTurn(AgentRunRecorder recorder, AgentRunLoopRequest request, OntologyCitationScope citations)
    {
        public AgentRunRecorder Recorder { get; } = recorder;
        public AgentRunLoopRequest Request { get; } = request;
        public OntologyCitationScope Citations { get; } = citations;
        public AgentRunCompleted? Completed { get; set; }
    }

    private bool lastCommitSaved;

    public const int RotateAfterCalls = 24;
    public const string ProviderErrorCode = "ProviderError";
    public const string ProviderTimeoutCode = "ProviderTimeout";
    public const string InvalidActionCode = "InvalidCoordinatorAction";
    public const string MemberUnavailableCode = "MemberUnavailable";
    public const string EmptyResponseCode = "EmptyResponse";
    public const string UnexpectedCode = "Unexpected";
    public const string AccessRevokedCode = AgentRunErrorCodes.AccessRevoked;
    public const string NoDeclineReason = "No reason given.";
    private const int TranscriptFetchLimit = 200;

    /// <summary>Fails a call only when the provider sends nothing for this long; long answers are never cut off.</summary>
    public TimeSpan InactivityTimeout { get; init; } = TimeSpan.FromSeconds(180);

    private enum CallStatus { Completed, Failed, TimedOut, Stopped, LeaseLost, AccessRevoked }

    private sealed record CallResult(
        CallStatus Status, string Text, string? ProviderConversationId = null, long? InputTokens = null, long? OutputTokens = null,
        long? CachedInputTokens = null, long? CacheWriteInputTokens = null);

    private enum StepOutcome { Continue, Done }

    public async Task ProcessAsync(Guid runId, string leaseOwner, IAgentGroupRunMonitor monitor, CancellationToken cancellationToken)
    {
        var run = await groups.GetRunAsync(runId, cancellationToken);
        if (run is null || run.Status != AgentGroupRunStatus.Running || run.LeaseOwner != leaseOwner) return;
        var conversation = await groups.GetConversationForRunAsync(run.ConversationId, run.TenantId, cancellationToken);
        var group = await groups.GetForRunAsync(run.GroupId, run.TenantId, cancellationToken);
        if (conversation is null || conversation.DeletedAt is not null || group is null)
        {
            await CommitAsync(run, null, [], AgentGroupRunStatus.Stopped, monitor, cancellationToken);
            return;
        }
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (monitor.LeaseLost) return;
            if (monitor.StopRequested)
            {
                await StopAsync(run, conversation, null, null, monitor, cancellationToken);
                return;
            }
            if (await StepAsync(run, conversation, group, monitor, cancellationToken) == StepOutcome.Done) return;
        }
    }

    public async Task FailUnexpectedAsync(Guid runId, string leaseOwner, IAgentGroupRunMonitor monitor,
        CancellationToken cancellationToken)
    {
        var run = await groups.GetRunAsync(runId, cancellationToken);
        if (run is null || run.Status != AgentGroupRunStatus.Running || run.LeaseOwner != leaseOwner) return;
        var conversation = await groups.GetConversationForRunAsync(run.ConversationId, run.TenantId, cancellationToken);
        run.ErrorCode = UnexpectedCode;
        await CommitAsync(run, conversation,
            conversation is null
                ? []
                : [SystemMessage(run, AgentGroupMessageKind.Error,
                    "Something went wrong while the group was working. Retry to continue.", DateTime.UtcNow, null)],
            AgentGroupRunStatus.Failed, monitor, cancellationToken);
    }

    private async Task<StepOutcome> StepAsync(AgentGroupRunEntity run, AgentGroupConversationEntity conversation,
        AgentGroupEntity group, IAgentGroupRunMonitor monitor, CancellationToken cancellationToken)
    {
        var names = group.Members.ToDictionary(member => member.AgentId, member => member.Agent.Name);
        var members = group.Members.Where(member => run.AllowedAgentIds.Contains(member.AgentId))
            .OrderBy(member => member.SortOrder).ToArray();
        var isCoordinator = run.Step == AgentGroupRunStep.Coordinator;
        var actorId = isCoordinator ? group.CoordinatorAgentId : run.NextAgentId ?? Guid.Empty;
        var actor = members.FirstOrDefault(member => member.AgentId == actorId);
        if (actor is null || !AgentGroupMapping.IsUsable(actor.Agent))
            return await FailAsync(run, conversation, actor, MemberUnavailableCode,
                $"{actor?.Agent.Name ?? "The assigned agent"} is no longer available in this group.", monitor, cancellationToken);
        // The run works for the person who started it: each turn re-reads that person's access (P8-D3).
        if (!await principals.CanContinueAsync(run.TenantId, run.UserId, [actorId], cancellationToken))
            return await AccessRevokedAsync(run, conversation, actor, monitor, cancellationToken);

        var model = AgentChatModels.Select(actor.Agent, null)!;
        var participant = await groups.GetParticipantAsync(run.TenantId, conversation.Id, actorId, cancellationToken);
        var isNewParticipant = participant is null;
        participant ??= new AgentGroupParticipantEntity
        {
            TenantId = run.TenantId,
            ConversationId = conversation.Id,
            AgentId = actorId
        };
        var providerConversationId = participant.ProviderConversationId;
        var lastSeen = participant.LastSeenSequence;
        var startSequence = participant.StartSequence;
        var callCount = participant.CallCount;
        string? rotatedProviderConversationId = null;
        if (providerConversationId is not null && callCount >= RotateAfterCalls)
        {
            // A fresh provider conversation bounds context growth; the recap below replaces its memory.
            rotatedProviderConversationId = providerConversationId;
            providerConversationId = null;
            lastSeen = 0;
            callCount = 0;
        }

        var recent = await groups.ListMessagesBeforeAsync(run.TenantId, conversation.Id, null, TranscriptFetchLimit,
            cancellationToken);
        var ascending = recent.Reverse().ToArray();
        if (providerConversationId is null)
            startSequence = ascending.Length == 0 ? lastSeen : Math.Max(lastSeen, ascending[^1].Sequence);
        var transcript = AgentGroupPrompts.Transcript(ascending, actorId, startSequence, lastSeen, group.CoordinatorAgentId,
            names, recent.Count == TranscriptFetchLimit && ascending[0].Sequence > lastSeen + 1);
        // Knowledge is read only through knowledge.search, so only members that selected it can search their files.
        var knowledgeFiles = isCoordinator
            ? await groups.CountIndexedKnowledgeFilesAsync(run.TenantId, members
                .Where(member => AgentCommandService.SelectedFunctions(member.Agent).Contains(OntologyFunctionApiNames.KnowledgeSearch))
                .Select(member => member.AgentId).ToArray(), cancellationToken)
            : null;
        // Only a conversation still carrying its automatic first-message title asks the coordinator for a better one.
        var firstUserMessage = ascending.FirstOrDefault(message => message.Sender == AgentGroupMessageSender.User);
        var requestTitle = isCoordinator && firstUserMessage is { Sequence: 1 } &&
            conversation.Title == AgentGroupMapping.Title(firstUserMessage.Content);
        var instructions = isCoordinator
            ? AgentGroupPrompts.CoordinatorInstructions(group, members, actor.Agent.Instructions, knowledgeFiles!)
            : AgentGroupPrompts.MemberInstructions(group, members, actor);
        var isMention = !isCoordinator && run.TargetAgentId == actorId && run.NextTask is null;
        var inDiscussion = !isCoordinator && !isMention && run.DiscussionAgentIds.Contains(actorId);
        var coordinatorName = names.GetValueOrDefault(group.CoordinatorAgentId, "The coordinator");
        // A colleague who @mentioned this member wrote the latest message of this run (members hand the word over directly).
        var latest = ascending.LastOrDefault();
        var askedBy = !isCoordinator && latest is { Sender: AgentGroupMessageSender.Agent, Kind: AgentGroupMessageKind.Message } &&
            latest.RunId == run.Id && latest.TargetAgentId == actorId
                ? latest.AgentName ?? names.GetValueOrDefault(latest.AgentId ?? Guid.Empty, "A colleague")
                : null;
        var turn = isCoordinator
            ? AgentGroupPrompts.CoordinatorTurn(transcript.Text, requestTitle)
            : askedBy is not null
                ? AgentGroupPrompts.ColleagueTurn(transcript.Text, askedBy)
                : inDiscussion
                    ? AgentGroupPrompts.DiscussionTurn(transcript.Text, run.NextTask ?? "", coordinatorName,
                        UpcomingSpeakers(run, actorId).Select(id => names.GetValueOrDefault(id, "a member")).ToArray(),
                        latest is { Sender: AgentGroupMessageSender.Agent } && latest.AgentId != group.CoordinatorAgentId)
                    : AgentGroupPrompts.MemberTurn(transcript.Text, isMention ? null : run.NextTask, coordinatorName);

        monitor.Report(actorId, null);
        var files = await ReadUnseenFilesAsync(run, ascending, lastSeen, cancellationToken);
        var request = Request(model, providerConversationId, instructions, turn, files);
        // Members with functions run them through the run loop, traced like direct chat; the coordinator only routes.
        var traced = isCoordinator ? null : await PrepareTracedTurnAsync(run, conversation, actor, model, request, cancellationToken);
        var result = traced is null
            ? await CallAsync(request, isCoordinator ? null : text => monitor.Report(actorId, text), monitor, cancellationToken)
            : await RunTracedAsync(traced, text => monitor.Report(actorId, text), monitor, cancellationToken);
        if (result.Status == CallStatus.AccessRevoked)
        {
            await agentRuns.AddAsync(traced!.Recorder.Run, cancellationToken);
            return await AccessRevokedAsync(run, conversation, actor, monitor, cancellationToken);
        }
        if (result.Status != CallStatus.Completed)
        {
            if (traced is not null && result.Status != CallStatus.LeaseLost)
            {
                if (traced.Recorder.Run.Status == AgentRunStatus.Running)
                    traced.Recorder.Close(result.Status == CallStatus.Stopped ? AgentRunStatus.Cancelled : AgentRunStatus.Failed,
                        result.Status == CallStatus.TimedOut ? ProviderTimeoutCode
                            : result.Status == CallStatus.Stopped ? null : ProviderErrorCode);
                await agentRuns.AddAsync(traced.Recorder.Run, cancellationToken);
            }
            return await InterruptedAsync(run, conversation, actor, result, isCoordinator, monitor, cancellationToken);
        }
        providerConversationId = result.ProviderConversationId ?? providerConversationId;
        callCount++;
        long? inputTokens = result.InputTokens;
        long? outputTokens = result.OutputTokens;
        var cachedInputTokens = result.CachedInputTokens ?? 0;
        var cacheWriteTokens = result.CacheWriteInputTokens ?? 0;

        var now = DateTime.UtcNow;
        var appended = new List<AgentGroupMessageEntity>();
        AgentGroupRunStatus? terminal = null;
        if (isCoordinator)
        {
            var declined = ascending.Where(message => message.RunId == run.Id &&
                    message.Kind == AgentGroupMessageKind.Declined && message.AgentId is not null)
                .Select(message => message.AgentId!.Value).ToHashSet();
            // Silence is only allowed once a member has actually replied to the user's latest message.
            var lastUserSequence = ascending.LastOrDefault(message => message.Sender == AgentGroupMessageSender.User)
                ?.Sequence ?? 0;
            var canWait = ascending.Any(message => message.Sequence > lastUserSequence &&
                message.Sender == AgentGroupMessageSender.Agent && message.Kind == AgentGroupMessageKind.Message &&
                message.AgentId != group.CoordinatorAgentId);
            AgentGroupPrompts.TryParseAction(result.Text, members, group.CoordinatorAgentId, out var action);
            var title = action?.Title;
            var problem = RejectedAction(action, declined, names, canWait);
            if (action is null || problem is not null)
            {
                var repair = await CallAsync(Request(model, providerConversationId, instructions,
                    AgentGroupPrompts.CoordinatorRepairTurn(problem)), null, monitor, cancellationToken);
                if (repair.Status != CallStatus.Completed)
                    return await InterruptedAsync(run, conversation, actor, repair, true, monitor, cancellationToken);
                providerConversationId = repair.ProviderConversationId ?? providerConversationId;
                callCount++;
                inputTokens = Sum(inputTokens, repair.InputTokens);
                outputTokens = Sum(outputTokens, repair.OutputTokens);
                cachedInputTokens += repair.CachedInputTokens ?? 0;
                cacheWriteTokens += repair.CacheWriteInputTokens ?? 0;
                AgentGroupPrompts.TryParseAction(repair.Text, members, group.CoordinatorAgentId, out action);
                title ??= action?.Title;
                problem = RejectedAction(action, declined, names, canWait);
            }
            if (requestTitle && title is not null) conversation.Title = title;
            if (action is null || action.Kind == AgentGroupActionKind.Wait && problem is not null)
            {
                appended.Add(SystemMessage(run, AgentGroupMessageKind.Error,
                    $"{actor.Agent.Name} did not return a valid coordination action. Retry or rephrase your request.", now, actor));
                run.ErrorCode = InvalidActionCode;
                terminal = AgentGroupRunStatus.Failed;
            }
            else if (problem is not null)
            {
                appended.Add(SystemMessage(run, AgentGroupMessageKind.Notice,
                    $"{actor.Agent.Name} kept assigning the task to {names[action.MemberId!.Value]}, who said they cannot " +
                    "do it, so the group paused. Reply to continue.", now, actor));
                terminal = AgentGroupRunStatus.WaitingForUser;
            }
            else if (action.Kind == AgentGroupActionKind.Wait)
            {
                terminal = AgentGroupRunStatus.WaitingForUser;
            }
            else if (action.Kind == AgentGroupActionKind.Discuss)
            {
                var speakers = action.MemberIds!;
                var key = AgentGroupPrompts.DiscussionKey(speakers, action.Text);
                if (run.AssignmentKeys.Contains(key))
                {
                    appended.Add(SystemMessage(run, AgentGroupMessageKind.Notice,
                        $"{actor.Agent.Name} opened the same discussion again, so the group paused. Reply to continue.",
                        now, actor));
                    terminal = AgentGroupRunStatus.WaitingForUser;
                }
                else
                {
                    // The opener is an ordinary chat message from the lead; members then reply in the listed order.
                    run.AssignmentKeys = [.. run.AssignmentKeys, key];
                    appended.Add(AgentMessage(run, actor, AgentGroupMessageKind.Message, action.Text, now, null));
                    run.Step = AgentGroupRunStep.Member;
                    run.NextAgentId = speakers[0];
                    run.NextTask = action.Text;
                    run.TargetAgentId = null;
                    run.DiscussionAgentIds = [.. speakers];
                }
            }
            else if (action.Kind == AgentGroupActionKind.Assign)
            {
                var memberId = action.MemberId!.Value;
                var key = AgentGroupPrompts.AssignmentKey(memberId, action.Text);
                if (run.AssignmentKeys.Contains(key))
                {
                    appended.Add(SystemMessage(run, AgentGroupMessageKind.Notice,
                        $"{actor.Agent.Name} repeated the same assignment to {names[memberId]}, so the group paused. " +
                        "Reply to continue.", now, actor));
                    terminal = AgentGroupRunStatus.WaitingForUser;
                }
                else
                {
                    run.AssignmentKeys = [.. run.AssignmentKeys, key];
                    appended.Add(AgentMessage(run, actor, AgentGroupMessageKind.Assignment, action.Text, now, memberId));
                    run.Step = AgentGroupRunStep.Member;
                    run.NextAgentId = memberId;
                    run.NextTask = action.Text;
                    run.TargetAgentId = null;
                    run.DiscussionAgentIds = [];
                }
            }
            else
            {
                var finish = action.Kind == AgentGroupActionKind.Finish;
                appended.Add(AgentMessage(run, actor,
                    finish ? AgentGroupMessageKind.Final : AgentGroupMessageKind.Question, action.Text, now, null));
                terminal = finish ? AgentGroupRunStatus.Completed : AgentGroupRunStatus.WaitingForUser;
            }
        }
        else
        {
            var text = result.Text.Trim();
            if (text.Length == 0)
            {
                appended.Add(SystemMessage(run, AgentGroupMessageKind.Error,
                    $"{actor.Agent.Name} returned an empty reply. Retry to continue.", now, actor));
                run.ErrorCode = EmptyResponseCode;
                terminal = AgentGroupRunStatus.Failed;
            }
            else if (AgentGroupPrompts.TryParseDecline(text, out var reason))
            {
                // The coordinator decides who else can help; a declining coordinator has nobody to hand over to.
                appended.Add(AgentMessage(run, actor, AgentGroupMessageKind.Declined,
                    reason.Length > 0 ? reason : NoDeclineReason, now, null));
                if (actorId == group.CoordinatorAgentId) terminal = AgentGroupRunStatus.Completed;
                else AdvanceAfterMember(run, actorId);
            }
            else
            {
                var colleague = Handoff(run, ascending, group, members, actorId, text);
                appended.Add(AgentMessage(run, actor, AgentGroupMessageKind.Message, text, now, colleague));
                if (colleague is not null) AdvanceAfterMember(run, actorId, colleague);
                else if (isMention) terminal = AgentGroupRunStatus.Completed;
                else AdvanceAfterMember(run, actorId);
            }
        }

        if (traced is not null)
        {
            var produced = appended.FirstOrDefault(message => message.AgentId == actorId &&
                message.Kind is AgentGroupMessageKind.Message or AgentGroupMessageKind.Declined);
            if (produced is not null) traced.Recorder.CompleteInGroup(produced.Id, traced.Completed!, traced.Citations.Citations);
            else traced.Recorder.Close(AgentRunStatus.Failed, EmptyResponseCode);
            await agentRuns.AddAsync(traced.Recorder.Run, cancellationToken);
        }

        participant.ProviderConversationId = providerConversationId;
        participant.StartSequence = startSequence;
        participant.LastSeenSequence = transcript.LastSequence;
        participant.CallCount = callCount;
        participant.UpdatedAt = now;
        if (isNewParticipant) await groups.AddParticipantAsync(participant, cancellationToken);
        run.LastHandledUserSequence = Math.Max(run.LastHandledUserSequence, transcript.LastSequence);
        run.StepCount++;
        await RecordUsageAsync(run, actorId, appended.FirstOrDefault(), model.AiModelDeploymentId,
            pricing.GetPrice(model.AiModelDeployment), inputTokens, outputTokens, cachedInputTokens, cacheWriteTokens, now, cancellationToken);
        if (terminal is AgentGroupRunStatus.Completed or AgentGroupRunStatus.WaitingForUser &&
            await groups.HasUserMessageAfterAsync(run.TenantId, conversation.Id, run.LastHandledUserSequence, cancellationToken))
        {
            // The user wrote while this run was busy; let the coordinator handle it instead of ending.
            terminal = null;
            ReturnToCoordinator(run);
        }
        var outcome = await CommitAsync(run, conversation, appended, terminal, monitor, cancellationToken);
        if (rotatedProviderConversationId is not null && lastCommitSaved)
            await DeleteProviderConversationAsync(rotatedProviderConversationId);
        return outcome;
    }

    private async Task DeleteProviderConversationAsync(string providerConversationId)
    {
        try
        {
            if (!await providerResources.DeleteConversationAsync(providerConversationId, CancellationToken.None))
                logger.LogWarning("Rotated group provider conversation was not deleted.");
        }
        catch (Exception exception)
        {
            logger.LogWarning("Rotated group provider conversation cleanup failed. ErrorType={ErrorType}",
                exception.GetType().Name);
        }
    }

    private async Task<StepOutcome> CommitAsync(AgentGroupRunEntity run, AgentGroupConversationEntity? conversation,
        IReadOnlyList<AgentGroupMessageEntity> appended, AgentGroupRunStatus? terminal, IAgentGroupRunMonitor monitor,
        CancellationToken cancellationToken)
    {
        using var _ = await monitor.LockAsync(cancellationToken);
        lastCommitSaved = false;
        if (monitor.LeaseLost)
        {
            groups.DiscardChanges();
            return StepOutcome.Done;
        }
        monitor.Report(null, null);
        var now = DateTime.UtcNow;
        foreach (var message in appended) await groups.AddMessageAsync(message, cancellationToken);
        if (conversation is not null && appended.Count > 0) AgentGroupMapping.Touch(conversation, appended[^1].Content, now);
        run.ActiveAgentId = null;
        run.PartialContent = null;
        run.UpdatedAt = now;
        if (terminal is { } status)
        {
            run.Status = status;
            run.CompletedAt = now;
        }
        lastCommitSaved = await groups.SaveAsync(conversation, appended, cancellationToken) == AgentGroupSaveOutcome.Saved;
        if (!lastCommitSaved) return StepOutcome.Done;
        if (terminal is not (AgentGroupRunStatus.Completed or AgentGroupRunStatus.WaitingForUser) || conversation is null)
            return terminal is null ? StepOutcome.Continue : StepOutcome.Done;
        if (!await groups.HasUserMessageAfterAsync(run.TenantId, conversation.Id, run.LastHandledUserSequence, cancellationToken))
            return StepOutcome.Done;
        // A message arrived while the final step was saving; reopen this run unless the user already started a new one.
        run.Status = AgentGroupRunStatus.Running;
        run.CompletedAt = null;
        ReturnToCoordinator(run);
        return await groups.SaveAsync(null, [], cancellationToken) == AgentGroupSaveOutcome.Saved
            ? StepOutcome.Continue
            : StepOutcome.Done;
    }

    private async Task<StepOutcome> InterruptedAsync(AgentGroupRunEntity run, AgentGroupConversationEntity conversation,
        AgentGroupMemberEntity actor, CallResult result, bool isCoordinator, IAgentGroupRunMonitor monitor,
        CancellationToken cancellationToken) => result.Status switch
        {
            CallStatus.LeaseLost => Abandon(),
            CallStatus.Stopped => await StopAsync(run, conversation, isCoordinator ? null : actor, result.Text, monitor,
                cancellationToken),
            CallStatus.TimedOut => await FailAsync(run, conversation, actor, ProviderTimeoutCode,
                $"{actor.Agent.Name} stopped responding. Retry to continue.", monitor, cancellationToken),
            _ => await FailAsync(run, conversation, actor, ProviderErrorCode,
                $"{actor.Agent.Name} could not respond right now. Retry to continue.", monitor, cancellationToken)
        };

    private StepOutcome Abandon()
    {
        groups.DiscardChanges();
        return StepOutcome.Done;
    }

    private Task<StepOutcome> StopAsync(AgentGroupRunEntity run, AgentGroupConversationEntity conversation,
        AgentGroupMemberEntity? actor, string? partialText, IAgentGroupRunMonitor monitor, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var appended = new List<AgentGroupMessageEntity>();
        if (actor is not null && !string.IsNullOrWhiteSpace(partialText))
            appended.Add(AgentMessage(run, actor, AgentGroupMessageKind.Message, partialText.Trim(), now, null));
        appended.Add(SystemMessage(run, AgentGroupMessageKind.Notice, AgentGroupConversationService.StoppedNotice, now, null));
        return CommitAsync(run, conversation, appended, AgentGroupRunStatus.Stopped, monitor, cancellationToken);
    }

    private Task<StepOutcome> AccessRevokedAsync(AgentGroupRunEntity run, AgentGroupConversationEntity conversation,
        AgentGroupMemberEntity actor, IAgentGroupRunMonitor monitor, CancellationToken cancellationToken) =>
        FailAsync(run, conversation, actor, AccessRevokedCode,
            $"The group stopped: the person who started it can no longer use {actor.Agent.Name}.", monitor, cancellationToken);

    private Task<StepOutcome> FailAsync(AgentGroupRunEntity run, AgentGroupConversationEntity conversation,
        AgentGroupMemberEntity? actor, string errorCode, string content, IAgentGroupRunMonitor monitor,
        CancellationToken cancellationToken)
    {
        run.ErrorCode = errorCode;
        logger.LogWarning("Group run step failed. RunId={RunId} ErrorCode={ErrorCode}", run.Id, errorCode);
        return CommitAsync(run, conversation,
            [SystemMessage(run, AgentGroupMessageKind.Error, content, DateTime.UtcNow, actor)],
            AgentGroupRunStatus.Failed, monitor, cancellationToken);
    }

    private async Task<CallResult> CallAsync(AgentChatProviderRequest request, Action<string>? onText,
        IAgentGroupRunMonitor monitor, CancellationToken cancellationToken)
    {
        using var inactivity = new CancellationTokenSource(InactivityTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, monitor.Interrupted, inactivity.Token);
        var text = new StringBuilder();
        string? conversationId = null;
        try
        {
            await foreach (var item in provider.StreamMessageAsync(request, linked.Token).WithCancellation(linked.Token))
            {
                inactivity.CancelAfter(InactivityTimeout);
                if (!string.IsNullOrWhiteSpace(item.Error))
                    return new(Unsuccessful(linked.Token, monitor, cancellationToken), text.ToString());
                if (!string.IsNullOrWhiteSpace(item.ProviderConversationId)) conversationId = item.ProviderConversationId;
                if (!string.IsNullOrEmpty(item.Text))
                {
                    text.Append(item.Text);
                    onText?.Invoke(Tail(text));
                }
                if (item.IsCompleted)
                    return new(CallStatus.Completed, text.ToString(), conversationId,
                        item.InputTokenCount >= 0 ? item.InputTokenCount : null,
                        item.OutputTokenCount >= 0 ? item.OutputTokenCount : null,
                        item.CachedInputTokenCount >= 0 ? item.CachedInputTokenCount : null,
                        item.CacheWriteInputTokenCount >= 0 ? item.CacheWriteInputTokenCount : null);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new(Interruption(monitor), text.ToString());
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("Group agent call failed. ErrorType={ErrorType}", exception.GetType().Name);
            return new(Unsuccessful(linked.Token, monitor, cancellationToken), text.ToString());
        }
        cancellationToken.ThrowIfCancellationRequested();
        return new(monitor.LeaseLost || monitor.StopRequested ? Interruption(monitor) : CallStatus.Failed, text.ToString());
    }

    private async Task<TracedTurn?> PrepareTracedTurnAsync(AgentGroupRunEntity run, AgentGroupConversationEntity conversation,
        AgentGroupMemberEntity actor, AgentDeploymentModelEntity model, AgentChatProviderRequest request,
        CancellationToken cancellationToken)
    {
        var selected = AgentCommandService.SelectedFunctions(actor.Agent).Where(GroupFunctions.Contains).ToArray();
        var setup = Sessions.AgentSessionSetupJson.Read(actor.Agent.SessionSetup);
        // Connectors (Phase 18) run in groups too ("Each person" plugins do not, P20-D3); memory is personal and never used in
        // a shared conversation. Plugin skills join the agent's.
        var plugins = connectorResolver is not null && setup?.ConnectorList is { Count: > 0 } connectorIds
            ? await connectorResolver.ResolvePluginsAsync(run.TenantId, connectorIds, cancellationToken)
            : AgentPluginSet.Empty;
        var connectors = plugins.Servers.Count > 0 ? plugins.Servers : null;
        var skills = Plugins.AgentPluginSkills.Merge(setup?.Skills, plugins.Skills);
        if (selected.Length == 0 && skills is not { Count: > 0 } && connectors is not { Count: > 0 }) return null;
        var runId = Guid.CreateVersion7();
        var citations = new OntologyCitationScope();
        var pack = await ontologyContext.GetAsync(actor.Agent, cancellationToken);
        // Functions read with the visibility of the person who started the group run.
        var staged = selected.Contains(OntologyFunctionApiNames.FilesAnalyze) && groupFiles is not null
            ? await groupFiles.StageAsync(run.TenantId, run.GroupId, conversation.Id, cancellationToken)
            : [];
        var context = new OntologyFunctionContext(run.TenantId, run.UserId, actor.AgentId, conversation.Id, runId, citations,
            staged, pack?.Scope, new OntologyActionProposals(), Skills: skills, Connectors: connectors);
        var tools = await functions.GetAvailableToolsAsync(context, selected, cancellationToken);
        if (tools.Count == 0) return null;
        var recorder = new AgentRunRecorder(runId, run.TenantId, null, actor.AgentId, run.UserId, model.AiModelDeploymentId,
            AgentRunInstructions.PolicyVersion(actor.Agent.Instructions),
            Activity.Current?.TraceId.ToString() ?? runId.ToString("N"), pack?.VersionIds, conversation.Id);
        var first = request with
        {
            Instructions = AgentRunInstructions.Compose(request.Instructions, tools,
                tools.Any(tool => tool.ApiName == OntologyFunctionApiNames.FilesAnalyze) ? staged.Select(file => file.FileName).ToArray() : null,
                ontologyContext: pack?.Text, connectors: connectors),
            CodeInterpreterFileIds = tools.Any(tool => tool.ApiName == OntologyFunctionApiNames.FilesAnalyze)
                ? staged.Select(file => file.ProviderFileId).ToArray() : null,
            IncludeReasoningSummary = AiModelCapabilities.SupportsReasoningSummary(model.AiModelDeployment)
        };
        return new TracedTurn(recorder, new AgentRunLoopRequest(first, tools, context,
            token => principals.CanContinueAsync(run.TenantId, run.UserId, [actor.AgentId], token)), citations);
    }

    // The run loop counterpart of CallAsync: same inactivity, stop and lease handling, plus the trace.
    private async Task<CallResult> RunTracedAsync(TracedTurn turn, Action<string> onText, IAgentGroupRunMonitor monitor,
        CancellationToken cancellationToken)
    {
        using var inactivity = new CancellationTokenSource(InactivityTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, monitor.Interrupted, inactivity.Token);
        var text = new StringBuilder();
        string? conversationId = null;
        try
        {
            await foreach (var item in runLoop.RunAsync(turn.Request, linked.Token).WithCancellation(linked.Token))
            {
                inactivity.CancelAfter(InactivityTimeout);
                switch (item)
                {
                    case AgentRunStarted started:
                        conversationId = started.ProviderConversationId;
                        break;
                    case AgentRunReasoningDelta reasoning:
                        turn.Recorder.AppendReasoning(reasoning.Text);
                        break;
                    case AgentRunTextDelta delta:
                        turn.Recorder.EndReasoning();
                        turn.Recorder.MarkFirstOutput();
                        text.Append(delta.Text);
                        onText(Tail(text));
                        break;
                    case AgentRunToolStarted started:
                        turn.Recorder.StartTool(started);
                        break;
                    case AgentRunToolCompleted completed:
                        turn.Recorder.CompleteTool(completed);
                        break;
                    case AgentRunCompleted done:
                        turn.Completed = done;
                        return new(CallStatus.Completed, text.ToString(), conversationId,
                            done.InputTokens >= 0 ? done.InputTokens : null, done.OutputTokens >= 0 ? done.OutputTokens : null,
                            done.CachedInputTokens >= 0 ? done.CachedInputTokens : null,
                            done.CacheWriteInputTokens >= 0 ? done.CacheWriteInputTokens : null);
                    case AgentRunFailed failed:
                        turn.Recorder.Fail(failed);
                        return new(failed.ErrorCode == AgentRunErrorCodes.AccessRevoked
                            ? CallStatus.AccessRevoked
                            : Unsuccessful(linked.Token, monitor, cancellationToken), text.ToString());
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new(Interruption(monitor), text.ToString());
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("Group agent run failed. ErrorType={ErrorType}", exception.GetType().Name);
            return new(Unsuccessful(linked.Token, monitor, cancellationToken), text.ToString());
        }
        cancellationToken.ThrowIfCancellationRequested();
        return new(monitor.LeaseLost || monitor.StopRequested ? Interruption(monitor) : CallStatus.Failed, text.ToString());
    }

    /// <summary>
    /// Providers can surface cancellation as an error item or a wrapped exception (Azure.Identity wraps it in
    /// CredentialUnavailableException), so a failure after the call was interrupted is classified as that interruption.
    /// </summary>
    private static CallStatus Unsuccessful(CancellationToken linked, IAgentGroupRunMonitor monitor,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return linked.IsCancellationRequested ? Interruption(monitor) : CallStatus.Failed;
    }

    private static CallStatus Interruption(IAgentGroupRunMonitor monitor) =>
        monitor.LeaseLost ? CallStatus.LeaseLost : monitor.StopRequested ? CallStatus.Stopped : CallStatus.TimedOut;

    private static AgentChatProviderRequest Request(AgentDeploymentModelEntity model,
        string? providerConversationId, string instructions, string message,
        IReadOnlyList<ChatAttachmentContent>? attachments = null) =>
        new(model.AiModelDeployment.DeploymentName,
            message,
            providerConversationId,
            instructions,
            // Knowledge is read only through knowledge.search (traced, permission-checked), never through the provider's
            // hosted File Search, for the coordinator and every member alike (2026-11-19 audit).
            null,
            AiModelCapabilities.SupportsTemperature(model.AiModelDeployment) ? model.Temperature : null,
            model.MaxTokens,
            attachments is { Count: > 0 } ? attachments : null,
            ReasoningEffort: AiModelCapabilities.ReasoningEffort(model.AiModelDeployment));

    /// <summary>
    /// The newest files (up to the per-message limit) from user messages this agent's provider conversation has not
    /// seen yet. An unreadable file is skipped; the transcript still names it.
    /// </summary>
    private async Task<IReadOnlyList<ChatAttachmentContent>> ReadUnseenFilesAsync(AgentGroupRunEntity run,
        IReadOnlyList<AgentGroupMessageEntity> ascending, long lastSeen, CancellationToken cancellationToken)
    {
        var unseen = ascending
            .Where(message => message.Sender == AgentGroupMessageSender.User && message.Sequence > lastSeen)
            .SelectMany(message => message.Attachments
                .Where(file => file.DeletedAt == null && file.File.ETag != null &&
                    ChatAttachmentRules.IsInlineReadable(file.ContentType))
                .OrderBy(file => file.CreatedAt).ThenBy(file => file.Id))
            .TakeLast(ChatAttachmentRules.MaxPerMessage)
            .ToArray();
        var files = new List<ChatAttachmentContent>(unseen.Length);
        foreach (var file in unseen)
        {
            try
            {
                files.Add(new(await attachmentStorage.ReadAsync(file.File.BlobName, file.File.ETag!, file.SizeBytes, cancellationToken),
                    file.FileName, file.ContentType));
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning("Group chat attachment could not be read. RunId={RunId} AttachmentId={AttachmentId} " +
                    "ErrorType={ErrorType}", run.Id, file.Id, error.GetType().Name);
            }
        }
        return files;
    }

    /// <summary>Usage belongs to the step's first message, or only to the run when the coordinator stayed silent.</summary>
    private async Task RecordUsageAsync(AgentGroupRunEntity run, Guid agentId, AgentGroupMessageEntity? message, Guid modelId,
        AiUsagePrice? price, long? inputTokens, long? outputTokens, long cachedInputTokens, long cacheWriteTokens, DateTime now,
        CancellationToken cancellationToken)
    {
        if (message is not null)
        {
            message.AiModelDeploymentId = modelId;
            message.InputTokenCount = inputTokens;
            message.OutputTokenCount = outputTokens;
        }
        var hasUsage = inputTokens.HasValue && outputTokens.HasValue;
        await groups.AddUsageAsync(new AiUsageRecordEntity
        {
            TenantId = run.TenantId,
            UserId = run.UserId,
            AgentId = agentId,
            GroupMessageId = message?.Id,
            GroupRunId = run.Id,
            AiModelDeploymentId = modelId,
            Provider = AgentProviderNames.MicrosoftFoundry,
            InputTokenCount = inputTokens,
            OutputTokenCount = outputTokens,
            CreatedAt = message?.CreatedAt ?? now,
            CostStatus = !hasUsage ? AiUsageCostStatus.UsageUnavailable :
                price is null ? AiUsageCostStatus.Unpriced : AiUsageCostStatus.Estimated,
            EstimatedCostUsd = hasUsage && price is not null
                ? price.Estimate(inputTokens!.Value, outputTokens!.Value, cachedInputTokens, cacheWriteTokens) : null,
            PricingVersion = price?.Version,
            InputUsdPerMillionTokens = price?.InputUsdPerMillionTokens,
            OutputUsdPerMillionTokens = price?.OutputUsdPerMillionTokens,
            CachedInputTokenCount = hasUsage ? Math.Min(cachedInputTokens, inputTokens!.Value) : null,
            CachedInputUsdPerMillionTokens = price?.CachedInputUsdPerMillionTokens,
            CacheWriteTokenCount = hasUsage ? Math.Min(cacheWriteTokens, inputTokens!.Value - Math.Min(cachedInputTokens, inputTokens!.Value)) : null,
            CacheWriteUsdPerMillionTokens = price?.CacheWriteUsdPerMillionTokens
        }, cancellationToken);
    }

    private static string? RejectedAction(AgentGroupAction? action, IReadOnlySet<Guid> declined,
        IReadOnlyDictionary<Guid, string> names, bool canWait) => action switch
        {
            { Kind: AgentGroupActionKind.Assign, MemberId: Guid memberId } when declined.Contains(memberId) =>
                $"{names[memberId]} already said they cannot do this in the current request, so do not assign it to " +
                $"{names[memberId]} again. Choose another member whose profile fits, or finish and tell the user honestly " +
                "what this group cannot do.",
            { Kind: AgentGroupActionKind.Wait } when !canWait =>
                "Nobody has replied to the user's latest message yet, so you cannot wait. Answer it yourself, assign it, " +
                "open a discussion or ask the user.",
            _ => null
        };

    internal static void ReturnToCoordinator(AgentGroupRunEntity run)
    {
        run.Step = AgentGroupRunStep.Coordinator;
        run.NextAgentId = null;
        run.NextTask = null;
        run.TargetAgentId = null;
        run.DiscussionAgentIds = [];
    }

    /// <summary>
    /// The colleague this member's reply hands the word to with an @mention, while the request still has handoffs left.
    /// Members who declined in this run are not asked again.
    /// </summary>
    private static Guid? Handoff(AgentGroupRunEntity run, IReadOnlyList<AgentGroupMessageEntity> ascending,
        AgentGroupEntity group, IReadOnlyList<AgentGroupMemberEntity> members, Guid actorId, string text)
    {
        var lastUserSequence = ascending.LastOrDefault(message => message.Sender == AgentGroupMessageSender.User)?.Sequence ?? 0;
        var handoffs = ascending.Count(message => message.RunId == run.Id && message.Sequence > lastUserSequence &&
            message.Sender == AgentGroupMessageSender.Agent && message.Kind == AgentGroupMessageKind.Message &&
            message.TargetAgentId is not null);
        if (handoffs >= AgentGroupPrompts.MaxHandoffsPerRequest) return null;
        var colleague = AgentGroupPrompts.AddressedColleague(text, members, actorId, group.CoordinatorAgentId);
        if (colleague is not Guid id) return null;
        var declined = ascending.Any(message => message.RunId == run.Id && message.Sequence > lastUserSequence &&
            message.Kind == AgentGroupMessageKind.Declined && message.AgentId == id);
        var usable = members.FirstOrDefault(candidate => candidate.AgentId == id) is { } addressed &&
            AgentGroupMapping.IsUsable(addressed.Agent);
        return usable && !declined ? id : null;
    }

    /// <summary>
    /// <see cref="AgentGroupRunEntity.DiscussionAgentIds"/> is the queue of members still to speak, headed by the
    /// current speaker. The speaker leaves the queue (older runs kept the whole list, so everything up to the speaker
    /// goes); a colleague the speaker addressed moves to the front. An empty queue returns the word to the lead.
    /// </summary>
    private static void AdvanceAfterMember(AgentGroupRunEntity run, Guid actorId, Guid? colleague = null)
    {
        var queue = run.DiscussionAgentIds.ToList();
        var position = queue.IndexOf(actorId);
        if (position >= 0) queue.RemoveRange(0, position + 1);
        if (colleague is Guid next)
        {
            queue.Remove(next);
            queue.Insert(0, next);
            // The colleague answers a member, not the user's direct mention, so the lead closes the exchange.
            run.TargetAgentId = null;
        }
        if (queue.Count == 0)
        {
            ReturnToCoordinator(run);
            return;
        }
        run.NextAgentId = queue[0];
        run.DiscussionAgentIds = queue;
    }

    private static IEnumerable<Guid> UpcomingSpeakers(AgentGroupRunEntity run, Guid actorId)
    {
        var position = run.DiscussionAgentIds.IndexOf(actorId);
        return position < 0 ? [] : run.DiscussionAgentIds.Skip(position + 1);
    }

    private static AgentGroupMessageEntity AgentMessage(AgentGroupRunEntity run, AgentGroupMemberEntity actor,
        AgentGroupMessageKind kind, string content, DateTime now, Guid? targetAgentId) => new()
        {
            TenantId = run.TenantId,
            ConversationId = run.ConversationId,
            Sender = AgentGroupMessageSender.Agent,
            AgentId = actor.AgentId,
            AgentName = actor.Agent.Name,
            Kind = kind,
            TargetAgentId = targetAgentId,
            RunId = run.Id,
            Content = content,
            CreatedAt = now
        };

    private static AgentGroupMessageEntity SystemMessage(AgentGroupRunEntity run, AgentGroupMessageKind kind, string content,
        DateTime now, AgentGroupMemberEntity? actor) => new()
        {
            TenantId = run.TenantId,
            ConversationId = run.ConversationId,
            Sender = AgentGroupMessageSender.System,
            AgentId = actor?.AgentId,
            AgentName = actor?.Agent.Name,
            Kind = kind,
            RunId = run.Id,
            Content = content,
            CreatedAt = now
        };

    private static string Tail(StringBuilder text) => text.Length <= AgentGroupMapping.PartialContentLimit
        ? text.ToString()
        : text.ToString(text.Length - AgentGroupMapping.PartialContentLimit, AgentGroupMapping.PartialContentLimit);

    private static long? Sum(long? first, long? second) => first.HasValue && second.HasValue ? first + second : null;
}
