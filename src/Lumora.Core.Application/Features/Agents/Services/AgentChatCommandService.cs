using System.Text.Json;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Commands;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Runtime;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using FluentValidation;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Agents.Services;

// Owns sessions, messages, usage and when the run trace is saved. The model and tool loop itself lives
// in AgentRunLoop; the trace entities are built by AgentRunRecorder.
public sealed class AgentChatCommandService(
    IAgentRepository agentRepository,
    IAgentChatSessionRepository sessionRepository,
    IAgentRunRepository runRepository,
    AgentRunLoop runLoop,
    IOntologyFunctionRegistry functions,
    IUnitOfWork unitOfWork,
    IValidator<SendAgentChatMessageCommand> validator,
    IAgentChatAttachmentService attachmentService,
    IAiUsagePricing usagePricing,
    IAgentChatTitleService titleService,
    IChatFileStagingService fileStaging,
    IAgentOntologyContextProvider ontologyContext,
    Lumora.Core.Application.Features.Ontology.Actions.IOntologyActionService ontologyActions,
    IChatGeneratedFileService generatedFiles,
    ILogger<AgentChatCommandService> logger,
    Billing.Interfaces.IUsageLimitService? usageLimits = null,
    Sessions.IAgentSessionPreparer? sessionPreparer = null,
    IAgentSessionEventRepository? sessionEvents = null,
    IAgentVersionRepository? versions = null,
    IAgentConnectorResolver? connectorResolver = null,
    IAgentMemoryRepository? memories = null,
    Plugins.IAgentPersonalPluginService? personalPlugins = null) : IAgentChatCommandService
{
    // The title call starts with the reply and is usually done first; a slow one only costs the AI title.
    private static readonly TimeSpan TitleWait = TimeSpan.FromSeconds(5);

    public async Task<Result<IAsyncEnumerable<AgentChatStreamEvent>>> StreamMessageAsync(
        SendAgentChatMessageCommand command,
        CancellationToken cancellationToken)
    {
        var prepared = await PrepareAsync(command, includeMessages: false, cancellationToken);
        if (!prepared.IsSuccess)
            return Result<IAsyncEnumerable<AgentChatStreamEvent>>.Failure(prepared.Error!);
        return Result<IAsyncEnumerable<AgentChatStreamEvent>>.Success(StreamRunAsync(prepared.Value!, cancellationToken));
    }

    public async Task<Result<AgentChatResponse>> SendMessageAsync(
        SendAgentChatMessageCommand command,
        CancellationToken cancellationToken)
    {
        var preparedResult = await PrepareAsync(command, includeMessages: true, cancellationToken);
        if (!preparedResult.IsSuccess) return Result<AgentChatResponse>.Failure(preparedResult.Error!);
        var prepared = preparedResult.Value!;

        // The JSON route persists nothing unless the whole run succeeds.
        var text = new StringBuilder();
        string? conversationId = null;
        AgentRunCompleted? completed = null;
        AgentRunPaused? paused = null;
        await foreach (var item in runLoop.RunAsync(prepared.LoopRequest, cancellationToken))
        {
            switch (item)
            {
                case AgentRunStarted started:
                    conversationId = started.ProviderConversationId;
                    break;
                case AgentRunReasoningDelta reasoning:
                    prepared.Recorder.AppendReasoning(reasoning.Text);
                    break;
                case AgentRunTextDelta delta:
                    prepared.Recorder.EndReasoning();
                    prepared.Recorder.MarkFirstOutput();
                    text.Append(delta.Text);
                    break;
                case AgentRunToolStarted toolStarted:
                    prepared.Recorder.StartTool(toolStarted);
                    break;
                case AgentRunToolCompleted toolCompleted:
                    prepared.Recorder.CompleteTool(toolCompleted);
                    break;
                case AgentRunCompleted done:
                    completed = done;
                    break;
                case AgentRunPaused pause:
                    paused = pause;
                    completed = Completion(pause);
                    break;
                case AgentRunFailed:
                    return Result<AgentChatResponse>.Failure(AgentChatErrors.ProviderUnavailable);
            }
        }

        var replyText = ReplyText(text.ToString(), paused, completed?.Output);
        if (completed is null || conversationId is null || replyText.Length == 0)
            return Result<AgentChatResponse>.Failure(AgentChatErrors.ProviderUnavailable);

        var now = DateTime.UtcNow;
        var session = prepared.Session ?? NewSession(prepared, conversationId, now);
        if (prepared.Session is not null) session.UpdatedAt = now;
        if (AgentVoiceConversations.IsVoiceOnly(session.ProviderConversationId)) session.ProviderConversationId = conversationId;
        var log = sessionEvents is null ? null : new Sessions.AgentSessionEventLog(sessionEvents);
        var userMessage = AddMessage(session, prepared.ModelId, AgentChatMessageRole.User, prepared.StoredMessage, now, prepared.MessageKind);
        userMessage.Metadata = AgentChatMessagePlugins.Write(prepared.Command.PickedPlugins?.Select(plugin => plugin.Name).ToArray());
        AssociateAttachments(session, userMessage, prepared.Attachments);
        await RecordPersonTurnAsync(log, session, prepared, userMessage, cancellationToken);
        var title = await WaitForTitleAsync(prepared.TitleTask, cancellationToken);
        if (title?.Title is { } suggested) session.Title = suggested;
        var assistantMessage = AddMessage(session, prepared.ModelId, AgentChatMessageRole.Assistant,
            replyText, now.AddTicks(1), paused is null ? AgentChatMessageKind.Message : PauseKind(paused));
        await FinishTurnAsync(log, session, prepared, assistantMessage, completed, paused, cancellationToken);
        await generatedFiles.DeliverAsync(session, assistantMessage, completed.GeneratedFiles, completed.CodeContainers, cancellationToken);
        await RecordUsageAsync(session, assistantMessage, prepared.ModelId,
            AddTitleTokens(completed.InputTokens, title?.InputTokenCount),
            AddTitleTokens(completed.OutputTokens, title?.OutputTokenCount), completed.CachedInputTokens,
            completed.CacheWriteInputTokens, prepared.Price, cancellationToken);

        var run = prepared.Recorder.Run;
        run.UserMessageId = userMessage.Id;
        prepared.Recorder.Complete(assistantMessage.Id, completed, prepared.Citations.Citations);
        if (prepared.Session is null) await sessionRepository.AddAsync(session, cancellationToken);
        await runRepository.AddAsync(run, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        var citations = AgentRunMapper.Citations(prepared.Citations.Citations);
        return Result<AgentChatResponse>.Success(new AgentChatResponse(
            session.Id,
            session.Messages
                .OrderBy(chatMessage => chatMessage.CreatedAt)
                .Select(chatMessage => new AgentChatMessageResponse(
                    chatMessage.Id,
                    chatMessage.Role,
                    chatMessage.Content,
                    chatMessage.CreatedAt,
                    chatMessage.AiModelDeploymentId,
                    chatMessage.Attachments.Where(x => x.DeletedAt == null).Select(AgentChatAttachmentService.Response).ToArray(),
                    chatMessage.Id == assistantMessage.Id ? AgentRunMapper.Summary(run) : null,
                    chatMessage.Id == assistantMessage.Id ? citations : null,
                    Kind: chatMessage.Kind,
                    Plugins: AgentChatMessagePlugins.Read(chatMessage.Metadata)))
                .ToArray(),
            session.UpdatedAt));
    }

    private async IAsyncEnumerable<AgentChatStreamEvent> StreamRunAsync(
        PreparedRun prepared,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var recorder = prepared.Recorder;
        var run = recorder.Run;
        var assistantText = new StringBuilder();
        var session = prepared.Session;
        var started = false;
        var log = sessionEvents is null ? null : new Sessions.AgentSessionEventLog(sessionEvents);
        try
        {
            await foreach (var item in runLoop.RunAsync(prepared.LoopRequest, cancellationToken))
            {
                switch (item)
                {
                    case AgentRunStarted startedEvent:
                        {
                            var now = DateTime.UtcNow;
                            if (session is null)
                            {
                                session = NewSession(prepared, startedEvent.ProviderConversationId, now);
                                await sessionRepository.AddAsync(session, cancellationToken);
                            }
                            else
                            {
                                session.UpdatedAt = now;
                                // The first text turn after a voice conversation created its provider conversation.
                                if (AgentVoiceConversations.IsVoiceOnly(session.ProviderConversationId))
                                    session.ProviderConversationId = startedEvent.ProviderConversationId;
                            }

                            var userMessage = AddMessage(session, prepared.ModelId, AgentChatMessageRole.User, prepared.StoredMessage, now,
                                prepared.MessageKind);
                            userMessage.Metadata = AgentChatMessagePlugins.Write(prepared.Command.PickedPlugins?.Select(plugin => plugin.Name).ToArray());
                            AssociateAttachments(session, userMessage, prepared.Attachments);
                            await RecordPersonTurnAsync(log, session, prepared, userMessage, cancellationToken);
                            run.UserMessageId = userMessage.Id;
                            await runRepository.AddAsync(run, cancellationToken);
                            await unitOfWork.SaveChangesAsync(cancellationToken);
                            started = true;
                            yield return new AgentChatStreamEvent(
                                AgentChatStreamEventType.Started,
                                SessionId: session.Id,
                                CreatedAt: userMessage.CreatedAt,
                                UserMessageId: userMessage.Id,
                                RunId: run.Id);
                            break;
                        }
                    case AgentRunReasoningDelta reasoning:
                        {
                            var step = recorder.AppendReasoning(reasoning.Text);
                            yield return new AgentChatStreamEvent(
                                AgentChatStreamEventType.Reasoning, Text: reasoning.Text, RunId: run.Id, StepId: step.Id);
                            break;
                        }
                    case AgentRunTextDelta delta:
                        if (recorder.EndReasoning()) await unitOfWork.SaveChangesAsync(cancellationToken);
                        recorder.MarkFirstOutput();
                        assistantText.Append(delta.Text);
                        yield return new AgentChatStreamEvent(AgentChatStreamEventType.Delta, Text: delta.Text);
                        break;
                    case AgentRunToolStarted toolStarted:
                        {
                            var step = recorder.StartTool(toolStarted);
                            await unitOfWork.SaveChangesAsync(cancellationToken);
                            yield return new AgentChatStreamEvent(
                                AgentChatStreamEventType.ToolCallStarted, RunId: run.Id, StepId: step.Id,
                                FunctionName: step.Name, InputSummary: step.InputSummary);
                            break;
                        }
                    case AgentRunToolCompleted toolCompleted:
                        {
                            var step = recorder.CompleteTool(toolCompleted);
                            await unitOfWork.SaveChangesAsync(cancellationToken);
                            yield return new AgentChatStreamEvent(
                                AgentChatStreamEventType.ToolCallCompleted, RunId: run.Id, StepId: step.Id,
                                FunctionName: step.Name, InputSummary: step.InputSummary, StepStatus: step.Status,
                                DurationMs: AgentRunMapper.DurationMs(step), ErrorCode: step.ErrorCode);
                            foreach (var proposal in prepared.LoopRequest.FunctionContext.Proposals?.TakeNew() ?? [])
                                yield return new AgentChatStreamEvent(AgentChatStreamEventType.ActionProposed, RunId: run.Id, ActionProposal: proposal);
                            break;
                        }
                    case AgentRunPaused paused:
                        {
                            // The agent asked the person a question, or a connector call waits for them: show it and wait.
                            var question = PauseText(paused);
                            yield return new AgentChatStreamEvent(AgentChatStreamEventType.Delta,
                                Text: assistantText.Length == 0 ? question : $"\n\n{question}");
                            var completion = Completion(paused);
                            var assistantMessage = AddMessage(session!, prepared.ModelId, AgentChatMessageRole.Assistant,
                                ReplyText(assistantText.ToString(), paused, null), DateTime.UtcNow, PauseKind(paused));
                            await RecordUsageAsync(session!, assistantMessage, prepared.ModelId, completion.InputTokens, completion.OutputTokens,
                                completion.CachedInputTokens, completion.CacheWriteInputTokens, prepared.Price, cancellationToken);
                            recorder.Complete(assistantMessage.Id, completion, prepared.Citations.Citations);
                            await FinishTurnAsync(log, session!, prepared, assistantMessage, completion, paused, cancellationToken);
                            await unitOfWork.SaveChangesAsync(cancellationToken);
                            yield return new AgentChatStreamEvent(
                                AgentChatStreamEventType.Completed,
                                AssistantMessageId: assistantMessage.Id,
                                CreatedAt: assistantMessage.CreatedAt,
                                RunId: run.Id,
                                Citations: AgentRunMapper.Citations(prepared.Citations.Citations),
                                ThinkingMs: AgentRunMapper.ThinkingMs(run),
                                SessionState: session!.State,
                                MessageKind: PauseKind(paused),
                                Question: paused.AsksQuestion ? new AgentPendingQuestionResponse(paused.Question, paused.Questions) : null,
                                Approvals: paused.Approvals);
                            yield break;
                        }
                    case AgentRunCompleted completed:
                        {
                            if (completed.Output is { } output && assistantText.Length == 0)
                            {
                                var rendered = OutputText(output);
                                assistantText.Append(rendered);
                                yield return new AgentChatStreamEvent(AgentChatStreamEventType.Delta, Text: rendered);
                            }
                            if (assistantText.Length == 0)
                            {
                                recorder.Close(AgentRunStatus.Failed, AgentRunErrorCodes.ProviderUnavailable);
                                await unitOfWork.SaveChangesAsync(CancellationToken.None);
                                throw new InvalidOperationException("The chat provider completed without assistant text.");
                            }

                            var title = await WaitForTitleAsync(prepared.TitleTask, cancellationToken);
                            if (title?.Title is { } suggested) session!.Title = suggested;
                            var assistantMessage = AddMessage(session!, prepared.ModelId, AgentChatMessageRole.Assistant,
                                assistantText.ToString(), DateTime.UtcNow);
                            var delivered = await generatedFiles.DeliverAsync(
                                session!, assistantMessage, completed.GeneratedFiles, completed.CodeContainers, cancellationToken);
                            await RecordUsageAsync(session!, assistantMessage, prepared.ModelId,
                                AddTitleTokens(completed.InputTokens, title?.InputTokenCount),
                                AddTitleTokens(completed.OutputTokens, title?.OutputTokenCount), completed.CachedInputTokens,
                                completed.CacheWriteInputTokens, prepared.Price, cancellationToken);
                            recorder.Complete(assistantMessage.Id, completed, prepared.Citations.Citations);
                            await FinishTurnAsync(log, session!, prepared, assistantMessage, completed, null, cancellationToken);
                            await unitOfWork.SaveChangesAsync(cancellationToken);
                            yield return new AgentChatStreamEvent(
                                AgentChatStreamEventType.Completed,
                                AssistantMessageId: assistantMessage.Id,
                                CreatedAt: assistantMessage.CreatedAt,
                                RunId: run.Id,
                                Citations: AgentRunMapper.Citations(prepared.Citations.Citations),
                                ThinkingMs: AgentRunMapper.ThinkingMs(run),
                                Attachments: delivered.Count == 0 ? null : delivered.Select(AgentChatAttachmentService.Response).ToArray(),
                                SessionState: session!.State,
                                MessageKind: AgentChatMessageKind.Message,
                                Output: completed.Output);
                            yield break;
                        }
                    case AgentRunFailed failed:
                        if (started)
                        {
                            recorder.Fail(failed);
                            await unitOfWork.SaveChangesAsync(CancellationToken.None);
                        }
                        throw new AgentReplyFailedException(failed.ErrorCode);
                }
            }

            throw new InvalidOperationException("The chat provider ended the stream before completion.");
        }
        finally
        {
            // Stop, disconnect or an unexpected error: never leave a persisted run marked Running.
            if (started && run.Status == AgentRunStatus.Running)
                await CloseUnfinishedRunAsync(recorder, cancellationToken.IsCancellationRequested
                    ? AgentRunStatus.Cancelled
                    : AgentRunStatus.Failed);
            if (started && run.Status != AgentRunStatus.Completed)
                await CancelProposalsAsync(run, prepared.LoopRequest.FunctionContext.Proposals);
        }
    }

    // A failed or stopped reply is not kept, so its proposals would wait unseen until they expire.
    private async Task CancelProposalsAsync(AgentRunEntity run, Lumora.Core.Application.Features.Ontology.Functions.OntologyActionProposals? proposals)
    {
        if (proposals is null || proposals.Items.Count == 0) return;
        try
        {
            await ontologyActions.CancelProposalsOfFailedReplyAsync(run.TenantId, proposals.Items.Select(item => item.Id).ToArray(),
                CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                "Operation {Operation} failed. RunId={RunId}, ErrorType={ErrorType}", "CancelProposals", run.Id, exception.GetType().Name);
        }
    }

    private async Task CloseUnfinishedRunAsync(AgentRunRecorder recorder, AgentRunStatus status)
    {
        recorder.Close(status, status == AgentRunStatus.Cancelled ? null : AgentRunErrorCodes.ProviderUnavailable);
        try
        {
            await unitOfWork.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception,
                "Operation {Operation} failed. RunId={RunId}, SessionId={SessionId}, ErrorType={ErrorType}",
                "CloseAgentRun", recorder.Run.Id, recorder.Run.SessionId, exception.GetType().Name);
        }
    }

    private async Task<Result<PreparedRun>> PrepareAsync(
        SendAgentChatMessageCommand command, bool includeMessages, CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(command, cancellationToken);
        if (!validation.IsValid)
            return Result<PreparedRun>.Failure(AgentValidation.Error(validation));

        var agent = await agentRepository.GetByIdForTenantAsync(command.AgentId, command.TenantId, cancellationToken);
        if (agent is null)
            return Result<PreparedRun>.Failure(AgentErrors.NotFound);
        if (agent.Status == AgentStatus.Archived)
            return Result<PreparedRun>.Failure(AgentErrors.InvalidState);

        var model = AgentChatModels.Select(agent, command.AiModelDeploymentId);
        if (model is null)
            return Result<PreparedRun>.Failure(AgentChatErrors.ModelUnavailable);

        AgentChatSessionEntity? session = null;
        if (command.SessionId is Guid sessionId)
        {
            session = await sessionRepository.GetByIdForTenantUserAndAgentAsync(
                sessionId, command.TenantId, command.UserId, command.AgentId, cancellationToken, includeMessages);
            if (session is null)
                return Result<PreparedRun>.Failure(AgentChatErrors.SessionNotFound);
            if (session.Status != AgentChatSessionStatus.Active || session.StorageMode != AgentChatStorageMode.AppAndProvider)
                return Result<PreparedRun>.Failure(AgentChatErrors.SessionReadOnly);
            if (session.State == AgentSessionState.Completed)
                return Result<PreparedRun>.Failure(AgentChatErrors.SessionCompleted);
        }

        // Phase 16: a session runs the agent version it pinned; a new one pins the latest published version. An agent that
        // was never published runs as it is configured now.
        var version = versions is null ? null
            : session?.AgentVersionId is Guid pinned ? await versions.GetAsync(command.TenantId, pinned, cancellationToken)
            : session is null ? await versions.GetLatestAsync(command.TenantId, command.AgentId, cancellationToken) : null;
        if (version is not null) agent = Sessions.AgentVersions.Apply(agent, version);

        // Phase 16: a session waiting for the person's answer resumes the paused model turn with this message as the
        // answer; a continuation after a proposal decision sends the outcome as an event message.
        var pending = session?.State == AgentSessionState.WaitingForInput ? PendingCall.Read(session.PendingCall) : null;
        if (pending is not null && command.SessionEvent is not null)
            return Result<PreparedRun>.Failure(AgentChatErrors.EventWhileWaiting);
        if (pending is not null && (command.AttachmentIds is { Count: > 0 } || command.ContinueAfterProposalId is not null))
            return Result<PreparedRun>.Failure(AgentChatErrors.AnswerWithoutFiles);
        // Phase 19: a turn waiting for connector call decisions needs one decision per call, and decisions need such a turn.
        if (pending?.Approvals is { Count: > 0 } waiting)
        {
            if (command.Approvals is not { } given || given.Count != waiting.Count ||
                waiting.Any(call => given.All(decision => decision.RequestId != call.Id)))
                return Result<PreparedRun>.Failure(AgentChatErrors.ApprovalsRequired);
        }
        else if (command.Approvals is { Count: > 0 })
        {
            return Result<PreparedRun>.Failure(AgentChatErrors.NoApprovalWaiting);
        }
        string? eventText = null;
        string? eventDisplay = null;
        if (command.SessionEvent is { } automationEvent)
        {
            if (session is null) return Result<PreparedRun>.Failure(AgentChatErrors.SessionNotFound);
            eventDisplay = $"Event: {automationEvent.Trim()}";
            eventText = $"[Event from an automation, not a message from the person] {automationEvent.Trim()}\n" +
                "Continue the task if this changes anything; otherwise say briefly that nothing changes.";
        }
        if (command.ContinueAfterProposalId is Guid proposalId)
        {
            var decided = session is null ? null : (await ontologyActions.ListForSessionAsync(
                command.TenantId, command.UserId, session.Id, cancellationToken)).FirstOrDefault(item => item.Id == proposalId);
            if (decided is null || decided.Status == Lumora.Core.Domain.Enums.OntologyActionProposalStatus.Pending)
                return Result<PreparedRun>.Failure(AgentChatErrors.ProposalNotDecided);
            eventDisplay = $"{decided.Status}: {decided.Summary}";
            eventText = $"[Event, not a message from the person] The proposal \"{decided.Summary}\" is now {decided.Status}" +
                (decided.FailureMessage is { } reason ? $" ({reason})" : "") +
                ". Tell the person the outcome in one or two sentences and continue the task if anything is left.";
        }

        // Session inputs (Phase 16): a new session must give the agent's required inputs; an existing one reuses its own
        // values (sessions from before the agent had inputs are not asked for them).
        var setup = Sessions.AgentSessionSetupJson.Read(agent.SessionSetup);
        var inputs = sessionPreparer?.CheckInputs(setup,
            session is null ? command.Inputs : Sessions.AgentSessionSetupJson.ReadValues(session.Inputs), enforceRequired: session is null);
        if (inputs is { IsSuccess: false })
            return Result<PreparedRun>.Failure(inputs.Error!);

        // Last check before any work is staged: the account's plan limits (per account, across tenants).
        if (usageLimits is not null &&
            await usageLimits.TryStartAsync(command.UserId, command.TenantId, cancellationToken) is { IsSuccess: false } limited)
            return Result<PreparedRun>.Failure(limited.Error!);

        var attachments = await attachmentService.PrepareAsync(command, cancellationToken);
        if (!attachments.IsSuccess)
            return Result<PreparedRun>.Failure(attachments.Error!);

        var message = eventText ?? command.Message.Trim();
        var runId = Guid.CreateVersion7();
        var targetSessionId = session?.Id ?? Guid.CreateVersion7();
        var citations = new OntologyCitationScope();
        var selected = AgentCommandService.SelectedFunctions(agent);
        var staged = selected.Contains(OntologyFunctionApiNames.FilesAnalyze)
            ? await fileStaging.StageAsync(new(command.TenantId, command.UserId, command.AgentId, session?.Id,
                attachments.Value!), cancellationToken)
            : [];
        var pack = await ontologyContext.GetAsync(agent, cancellationToken);
        // Variables run before the model call, with the person's permissions; their objects share the run's citations.
        var preparation = sessionPreparer is null
            ? Sessions.AgentSessionPreparation.None with { Instructions = agent.Instructions }
            : await sessionPreparer.PrepareAsync(setup, inputs!.Value!, agent.Instructions, pack?.Scope, command.UserId,
                citations, cancellationToken);
        var proposals = new OntologyActionProposals();
        // Direct chat can pause for the person's answer and end with the agent's typed output (Phase 16).
        var signals = new OntologySessionSignals(setup?.OutputSchema());
        // Phase 18: the agent's connectors (with their tokens) and, when it uses memory, what it remembers about this person.
        // Direct chat has a person, so connector calls may wait for them (Phase 19).
        // The agent's own plugins, less those the person turned off, plus their own where the agent accepts them. A call
        // waiting for a decision keeps its plugin, so the decision can be delivered.
        IReadOnlyList<Guid> connectorIds = personalPlugins is not null
            ? await personalPlugins.ForTurnAsync(command.TenantId, command.UserId, setup,
                pending?.Approvals?.Select(call => call.ServerLabel).ToArray(), cancellationToken)
            : setup?.ConnectorList ?? [];
        var plugins = connectorResolver is not null && connectorIds.Count > 0
            ? await connectorResolver.ResolvePluginsAsync(command.TenantId, connectorIds, cancellationToken, command.UserId)
            : AgentPluginSet.Empty;
        var connectors = plugins.Servers.Count > 0 ? plugins.Servers : null;
        // "Always allow" decisions are remembered for the person (saved with the reply) and apply from this turn on.
        if (connectorResolver is not null && pending?.Approvals is { Count: > 0 } decidedCalls && command.Approvals is { } decisions)
            foreach (var decision in decisions.Where(item => item.Approved && item.Remember))
                if (decidedCalls.FirstOrDefault(call => call.Id == decision.RequestId) is { } call &&
                    connectors?.FirstOrDefault(server => server.Label == call.ServerLabel)?.ConnectorId is Guid connectorId)
                    await connectorResolver.RememberAsync(command.TenantId, command.UserId, connectorId, call.ToolName, cancellationToken);
        var memory = memories is not null && selected.Contains(OntologyFunctionApiNames.MemoryUpdate)
            ? new AgentMemoryScope(await memories.ListAsync(command.TenantId, command.UserId, command.AgentId, cancellationToken))
            : null;
        // Direct chat delivers the files the code interpreter writes (ChatGeneratedFileService), so it may create them.
        var context = new OntologyFunctionContext(
            command.TenantId, command.UserId, command.AgentId, targetSessionId, runId, citations, staged, pack?.Scope, proposals,
            CanCreateFiles: true,
            Signals: signals,
            Skills: Plugins.AgentPluginSkills.Merge(setup?.Skills, plugins.Skills),
            Connectors: connectors,
            Memory: memory,
            ObjectSets: preparation.Variables.Where(variable => variable.Error is null && variable.ObjectType is not null)
                .Select(variable => new OntologyObjectSet(variable.Name, variable.ObjectType!,
                    variable.Objects.Select(row => row.PrimaryKey).ToArray())).ToArray());
        var tools = await functions.GetAvailableToolsAsync(context, selected, cancellationToken);
        var recorder = new AgentRunRecorder(runId, command.TenantId, targetSessionId, command.AgentId, command.UserId,
            model.AiModelDeploymentId, AgentRunInstructions.PolicyVersion(agent.Instructions),
            Activity.Current?.TraceId.ToString() ?? runId.ToString("N"), pack?.VersionIds);
        var packText = pack?.Text;
        if (pack is not null && session is not null && tools.Any(tool => tool.ApiName == OntologyFunctionApiNames.ActionsPropose))
            packText = AppendProposalOutcomes(packText, await ontologyActions.ListForSessionAsync(
                command.TenantId, command.UserId, session.Id, cancellationToken));
        var firstTurn = CreateProviderRequest(agent, model, session, message, attachments.Value!, tools, staged, packText, preparation,
            connectors, memory?.Entries.Select(entry => (entry.Label, entry.Content)).ToArray(), plugins.NotConnected.Select(item => item.Name).ToArray(),
            command.PickedPlugins);
        // A conversation that began by voice has no provider conversation: the first text turn creates one that starts
        // with the transcript, so the agent knows what was said (2026-12-19).
        if (session is not null && AgentVoiceConversations.IsVoiceOnly(session.ProviderConversationId))
        {
            var withMessages = includeMessages ? session : await sessionRepository.GetByIdForTenantUserAndAgentAsync(
                session.Id, command.TenantId, command.UserId, command.AgentId, cancellationToken, includeMessages: true);
            firstTurn = firstTurn with
            {
                ProviderConversationId = null,
                History = AgentVoiceConversations.History(withMessages?.Messages ?? [])
            };
        }
        // The answer goes back as the paused call's result, with the results of the turn's other calls.
        if (pending is not null)
            firstTurn = firstTurn with
            {
                Message = "",
                Attachments = null,
                ToolResults = pending.CallId.Length == 0
                    ? [.. pending.Results]
                    : [.. pending.Results, new AgentChatToolResult(pending.CallId,
                        command.Answers is { Count: > 0 } answers
                            ? JsonSerializer.Serialize(new { answers })
                            : JsonSerializer.Serialize(new { answer = command.Message.Trim() }))],
                McpApprovals = pending.Approvals is { Count: > 0 }
                    ? [.. pending.AutoApprovals ?? [], .. command.Approvals!.Select(decision => decision with { Remember = false })]
                    : null
            };
        var titleTask = session is null
            ? titleService.SuggestAsync(model.AiModelDeployment.DeploymentName, message, cancellationToken)
            : null;

        return Result<PreparedRun>.Success(new PreparedRun(
            command, targetSessionId, session, message, model.AiModelDeploymentId, attachments.Value!,
            usagePricing.GetPrice(model.AiModelDeployment), titleTask,
            new AgentRunLoopRequest(firstTurn, tools, context), recorder, citations, preparation.Inputs,
            pending is not null, eventDisplay ?? command.Message.Trim(),
            eventText is not null ? AgentChatMessageKind.Event : AgentChatMessageKind.Message, version?.Id));
    }

    // The agent definition is owned by Lumora and sent with every turn, so any assigned model can serve it.
    // Knowledge and files are reached only through the LumoraOntology functions the agent selected:
    // knowledge.search instead of the hosted File Search tool, and files.analyze (the provider code
    // interpreter) over the staged thread files, or with none to create files. Files the model cannot read inline
    // are never inlined.
    private static AgentChatProviderRequest CreateProviderRequest(
        AgentEntity agent,
        AgentDeploymentModelEntity model,
        AgentChatSessionEntity? session,
        string message,
        IReadOnlyList<PreparedChatAttachment> attachments,
        IReadOnlyList<OntologyFunctionTool> tools,
        IReadOnlyList<OntologyStagedFile> staged,
        string? ontologyContext,
        Sessions.AgentSessionPreparation preparation,
        IReadOnlyList<AgentChatMcpServer>? connectors = null,
        IReadOnlyList<(string Label, string Content)>? memories = null,
        IReadOnlyList<string>? pluginsToConnect = null,
        IReadOnlyList<AgentPickedPlugin>? pickedPlugins = null)
    {
        var analyzes = tools.Any(tool => tool.ApiName == OntologyFunctionApiNames.FilesAnalyze);
        // Files the model can neither read inline nor open in the sandbox (staging failed or no file analysis). The
        // sandbox may run without them to create files, so being on is not enough to treat a file as readable.
        var stagedIds = analyzes ? staged.Select(file => file.AttachmentId).ToHashSet() : [];
        var unreadable = attachments
            .Where(item => !ChatAttachmentRules.IsInlineReadable(item.Content.ContentType) && !stagedIds.Contains(item.Attachment.Id))
            .Select(item => item.Content.FileName)
            .ToArray();
        return new(model.AiModelDeployment.DeploymentName,
            AgentRunInstructions.WithPickedPlugins(message, pickedPlugins),
            session?.ProviderConversationId,
            AgentRunInstructions.Compose(preparation.Instructions, tools,
                analyzes ? staged.Select(file => file.FileName).ToArray() : [],
                unreadable,
                ontologyContext,
                canCreateFiles: analyzes,
                sessionContext: preparation.SessionSection,
                connectors: connectors,
                memories: memories,
                pluginsToConnect: pluginsToConnect,
                pickedPlugins: pickedPlugins),
            null,
            AiModelCapabilities.SupportsTemperature(model.AiModelDeployment) ? model.Temperature : null,
            model.MaxTokens,
            attachments.Where(item => ChatAttachmentRules.IsInlineReadable(item.Content.ContentType))
                .Select(x => x.Content).ToArray(),
            IncludeReasoningSummary: AiModelCapabilities.SupportsReasoningSummary(model.AiModelDeployment),
            CodeInterpreterFileIds: analyzes ? staged.Select(file => file.ProviderFileId).ToArray() : null,
            ReasoningEffort: AiModelCapabilities.ReasoningEffort(model.AiModelDeployment));
    }

    // Later replies know what happened to earlier proposals in this conversation, so the agent does not propose the
    // same change twice or claim a rejected one went through.
    private static string? AppendProposalOutcomes(
        string? packText, IReadOnlyList<Lumora.Core.Application.Features.Ontology.Actions.ActionProposalResponse> proposals)
    {
        if (proposals.Count == 0) return packText;
        var text = new StringBuilder(packText).AppendLine().AppendLine()
            .AppendLine("### Action proposals in this conversation (newest first; statuses are current)");
        foreach (var proposal in proposals.Take(10))
            text.Append("- ").Append(proposal.Summary).Append(": ").Append(proposal.Status)
                .Append(proposal.FailureMessage is { } reason ? $" ({reason})" : "").AppendLine();
        return text.ToString().TrimEnd();
    }

    // Phase 16: a paused run is recorded like a completed one (usage, trace); the session then waits.
    private static AgentRunCompleted Completion(AgentRunPaused paused) =>
        new(paused.InputTokens, paused.OutputTokens, paused.ModelCalls, CachedInputTokens: paused.CachedInputTokens,
            CacheWriteInputTokens: paused.CacheWriteInputTokens);

    // The question only: its options travel as data (stream completion, session's pending question) for the choice UI.
    // A readable copy of the form for history and other clients; the chat shows the form itself while the session waits.
    private static string ClarificationText(AgentRunPaused paused)
    {
        var lines = paused.Questions.Select((question, index) => $"{index + 1}. {question.Question}" +
            (question.Options is { Count: > 0 } options ? $" ({string.Join(" / ", options)})" : ""));
        return paused.Questions.Count == 1 && paused.Question == paused.Questions[0].Question
            ? lines.Single()[3..]
            : $"{paused.Question}\n\n{string.Join("\n", lines)}";
    }

    private static string OutputText(JsonElement output) =>
        "**Result**\n\n" + string.Join("\n", output.EnumerateObject().Select(property =>
            $"- **{property.Name}**: {(property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : property.Value.GetRawText())}"));

    // Phase 19: a readable note of the connector calls waiting; the chat shows the approval card itself.
    private static string ApprovalText(AgentRunPaused paused) =>
        "Waiting for your approval to use: " + string.Join(", ", (paused.Approvals ?? []).Select(item => $"{item.ServerLabel}.{item.ToolName}")) + ".";

    private static string PauseText(AgentRunPaused paused) =>
        paused.AsksQuestion
            ? paused.Approvals is { Count: > 0 } ? $"{ClarificationText(paused)}\n\n{ApprovalText(paused)}" : ClarificationText(paused)
            : ApprovalText(paused);

    private static AgentChatMessageKind PauseKind(AgentRunPaused paused) =>
        paused.AsksQuestion ? AgentChatMessageKind.Clarification : AgentChatMessageKind.Approval;

    private static string ReplyText(string text, AgentRunPaused? paused, JsonElement? output)
    {
        if (paused is not null) return text.Length == 0 ? PauseText(paused) : $"{text}\n\n{PauseText(paused)}";
        return text.Length == 0 && output is { } value ? OutputText(value) : text;
    }

    // The person's turn in the session log: a message, an answer to the agent's question, or a proposal decision.
    private static async Task RecordPersonTurnAsync(Sessions.AgentSessionEventLog? log, AgentChatSessionEntity session,
        PreparedRun prepared, AgentChatMessageEntity message, CancellationToken cancellationToken)
    {
        if (log is null) return;
        var isNew = prepared.Session is null;
        // An automation runs as its principal; the log names the automation as the actor.
        var actor = session.Origin == AgentSessionOrigin.Automation ? Sessions.AgentSessionActors.Automation : Sessions.AgentSessionActors.Person;
        if (isNew)
            await log.AppendAsync(session.TenantId, session.Id, true, Sessions.AgentSessionEventTypes.SessionStarted,
                actor, session.UserId, null,
                new { origin = session.Origin.ToString(), inputs = prepared.SessionInputs, agentVersionId = session.AgentVersionId },
                cancellationToken);
        var type = prepared.Resumes && prepared.Command.Approvals is { Count: > 0 } ? Sessions.AgentSessionEventTypes.ApprovalDecided
            : prepared.Resumes ? Sessions.AgentSessionEventTypes.ClarificationAnswered
            : prepared.Command.SessionEvent is not null ? Sessions.AgentSessionEventTypes.EventReceived
            : prepared.MessageKind == AgentChatMessageKind.Event ? Sessions.AgentSessionEventTypes.ProposalDecided
            : Sessions.AgentSessionEventTypes.UserMessage;
        await log.AppendAsync(session.TenantId, session.Id, isNew, type, actor, session.UserId,
            prepared.Recorder.Run.Id, new { messageId = message.Id, proposalId = prepared.Command.ContinueAfterProposalId },
            cancellationToken);
    }

    // Applies the reply's outcome to the session: waiting for an answer, back to idle, or completed with its output.
    private static async Task FinishTurnAsync(Sessions.AgentSessionEventLog? log, AgentChatSessionEntity session, PreparedRun prepared,
        AgentChatMessageEntity reply, AgentRunCompleted completed, AgentRunPaused? paused, CancellationToken cancellationToken)
    {
        var runId = prepared.Recorder.Run.Id;
        if (paused is not null)
        {
            session.State = AgentSessionState.WaitingForInput;
            session.PendingCall = new PendingCall(paused.CallId, paused.Question, paused.OtherResults, paused.Questions,
                paused.Approvals, paused.AutoApprovals).Write();
        }
        else
        {
            session.PendingCall = null;
            session.State = completed.Output is null ? AgentSessionState.Idle : AgentSessionState.Completed;
            if (completed.Output is { } output) session.Output = JsonDocument.Parse(output.GetRawText());
        }
        if (log is null) return;
        var isNew = prepared.Session is null;
        if (paused is { AsksQuestion: true })
            await log.AppendAsync(session.TenantId, session.Id, isNew, Sessions.AgentSessionEventTypes.ClarificationAsked,
                Sessions.AgentSessionActors.Agent, null, runId, new { messageId = reply.Id, question = paused.Question, questions = paused.Questions },
                cancellationToken);
        if (paused?.Approvals is { Count: > 0 } approvals)
            await log.AppendAsync(session.TenantId, session.Id, isNew, Sessions.AgentSessionEventTypes.ApprovalRequested,
                Sessions.AgentSessionActors.Agent, null, runId,
                new { messageId = reply.Id, calls = approvals.Select(item => new { item.ServerLabel, item.ToolName }) }, cancellationToken);
        if (paused is null)
            await log.AppendAsync(session.TenantId, session.Id, isNew, Sessions.AgentSessionEventTypes.AssistantMessage,
                Sessions.AgentSessionActors.Agent, null, runId, new { messageId = reply.Id }, cancellationToken);
        if (completed.Output is { } returned)
            await log.AppendAsync(session.TenantId, session.Id, isNew, Sessions.AgentSessionEventTypes.OutputReturned,
                Sessions.AgentSessionActors.Agent, null, runId, new { output = returned }, cancellationToken);
    }

    private static AgentChatSessionEntity NewSession(PreparedRun prepared, string providerConversationId, DateTime now) =>
        new()
        {
            Id = prepared.SessionId,
            TenantId = prepared.Command.TenantId,
            AgentId = prepared.Command.AgentId,
            UserId = prepared.Command.UserId,
            ProviderConversationId = providerConversationId,
            ProviderAgentName = $"lumora:{prepared.Command.AgentId:N}",
            Inputs = Sessions.AgentSessionSetupJson.WriteValues(prepared.SessionInputs),
            AgentVersionId = prepared.AgentVersionId,
            Origin = prepared.Command.Origin,
            CreatedAt = now,
            UpdatedAt = now
        };

    private static AgentChatMessageEntity AddMessage(
        AgentChatSessionEntity session, Guid modelId, AgentChatMessageRole role, string content, DateTime timestamp,
        AgentChatMessageKind kind = AgentChatMessageKind.Message)
    {
        if (session.Title.Length == 0 && role == AgentChatMessageRole.User)
            session.Title = ConversationTitles.Fallback(content);
        session.MessageCount++;
        session.AiModelDeploymentId = modelId;
        session.LastMessagePreview = content[..Math.Min(200, content.Length)];
        session.UpdatedAt = timestamp;
        var message = new AgentChatMessageEntity
        {
            TenantId = session.TenantId,
            SessionId = session.Id,
            Role = role,
            Content = content,
            CreatedAt = timestamp,
            Sequence = session.MessageCount,
            AiModelDeploymentId = modelId,
            Format = role == AgentChatMessageRole.Assistant ? AgentChatMessageFormat.Markdown : AgentChatMessageFormat.PlainText,
            Kind = kind
        };
        session.Messages.Add(message);
        return message;
    }

    private static async Task<SuggestedConversationTitle?> WaitForTitleAsync(
        Task<SuggestedConversationTitle?>? titleTask, CancellationToken cancellationToken)
    {
        if (titleTask is null) return null;
        try
        {
            return await titleTask.WaitAsync(TitleWait, cancellationToken);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    // Title tokens are billed with the reply they accompany (same model); unknown reply usage stays unknown.
    private static long? AddTitleTokens(long? replyTokens, long? titleTokens) =>
        replyTokens is null ? null : replyTokens + (titleTokens ?? 0);

    private static void AssociateAttachments(AgentChatSessionEntity session, AgentChatMessageEntity message,
        IReadOnlyList<PreparedChatAttachment> attachments)
    {
        foreach (var prepared in attachments)
        {
            var item = prepared.Attachment;
            item.SessionId = session.Id;
            item.MessageId = message.Id;
            item.Status = AgentChatAttachmentStatus.Attached;
            message.Attachments.Add(item);
        }
    }

    private async Task RecordUsageAsync(AgentChatSessionEntity session, AgentChatMessageEntity message,
        Guid modelId, long? inputTokens, long? outputTokens, long? cachedInputTokens, long? cacheWriteTokens, AiUsagePrice? price,
        CancellationToken cancellationToken)
    {
        if (inputTokens < 0 || outputTokens < 0)
            throw new InvalidOperationException("The provider returned invalid token usage.");
        message.InputTokenCount = inputTokens;
        message.OutputTokenCount = outputTokens;
        var hasUsage = inputTokens.HasValue && outputTokens.HasValue;
        if (hasUsage)
        {
            session.InputTokenCount += inputTokens!.Value;
            session.OutputTokenCount += outputTokens!.Value;
        }
        await sessionRepository.AddUsageAsync(new()
        {
            TenantId = session.TenantId,
            UserId = session.UserId,
            AgentId = session.AgentId,
            SessionId = session.Id,
            MessageId = message.Id,
            Message = message,
            AiModelDeploymentId = modelId,
            Provider = AgentProviderNames.MicrosoftFoundry,
            InputTokenCount = inputTokens,
            OutputTokenCount = outputTokens,
            CreatedAt = message.CreatedAt,
            CostStatus = !hasUsage ? AiUsageCostStatus.UsageUnavailable :
                price is null ? AiUsageCostStatus.Unpriced : AiUsageCostStatus.Estimated,
            EstimatedCostUsd = hasUsage && price is not null
                ? price.Estimate(inputTokens!.Value, outputTokens!.Value, cachedInputTokens ?? 0, cacheWriteTokens ?? 0) : null,
            PricingVersion = price?.Version,
            InputUsdPerMillionTokens = price?.InputUsdPerMillionTokens,
            OutputUsdPerMillionTokens = price?.OutputUsdPerMillionTokens,
            CachedInputTokenCount = hasUsage ? cachedInputTokens : null,
            CachedInputUsdPerMillionTokens = price?.CachedInputUsdPerMillionTokens,
            CacheWriteTokenCount = hasUsage ? cacheWriteTokens : null,
            CacheWriteUsdPerMillionTokens = price?.CacheWriteUsdPerMillionTokens
        }, cancellationToken);
    }

    private sealed record PreparedRun(
        SendAgentChatMessageCommand Command,
        Guid SessionId,
        AgentChatSessionEntity? Session,
        string Message,
        Guid ModelId,
        IReadOnlyList<PreparedChatAttachment> Attachments,
        AiUsagePrice? Price,
        Task<SuggestedConversationTitle?>? TitleTask,
        AgentRunLoopRequest LoopRequest,
        AgentRunRecorder Recorder,
        OntologyCitationScope Citations,
        IReadOnlyDictionary<string, JsonElement> SessionInputs,
        // Phase 16: the message answers a paused question; the text stored and shown for the person's turn; its kind.
        bool Resumes,
        string StoredMessage,
        AgentChatMessageKind MessageKind,
        Guid? AgentVersionId);

    // The model turn a session waits on (AgentChatSessions.PendingCall).
    // CallId is empty when the turn waits only for connector call decisions (Phase 19).
    private sealed record PendingCall(string CallId, string Question, IReadOnlyList<AgentChatToolResult> Results,
        IReadOnlyList<ClarificationQuestion>? Questions = null,
        IReadOnlyList<AgentToolApprovalRequest>? Approvals = null,
        IReadOnlyList<AgentToolApprovalDecision>? AutoApprovals = null)
    {
        public static PendingCall? Read(JsonDocument? document)
        {
            try { return document?.RootElement.Deserialize<PendingCall>(Sessions.AgentSessionSetupJson.Options); }
            catch (JsonException) { return null; }
        }

        public JsonDocument Write() => JsonSerializer.SerializeToDocument(this, Sessions.AgentSessionSetupJson.Options);
    }
}

/// <summary>2026-11-27: the plugins the person picked with "@" for a message, kept in the message's metadata.</summary>
public static class AgentChatMessagePlugins
{
    public static JsonDocument? Write(IReadOnlyList<string>? names) =>
        names is { Count: > 0 } ? JsonSerializer.SerializeToDocument(new { plugins = names }) : null;

    public static IReadOnlyList<string>? Read(JsonDocument? metadata) =>
        metadata?.RootElement is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty("plugins", out var plugins) &&
            plugins.ValueKind == JsonValueKind.Array
            ? plugins.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).ToArray()
            : null;
}
