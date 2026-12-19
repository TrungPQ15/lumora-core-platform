using System.Runtime.CompilerServices;
using Lumora.AI.Platform.Abstractions.Chat;
using Lumora.AI.Platform.Abstractions.Tools;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Runtime;
using Lumora.Core.Application.Features.Agents.Usage;
using Lumora.Core.Application.Features.Billing.Interfaces;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Agents.Services;

/// <summary>
/// Voice conversations with the agent itself (2026-12-19). The agent's own definition (instructions, ontology context,
/// memory, skills and the LumoraOntology functions that suit a conversation) is sent when the voice session starts, and
/// Core runs the function calls exactly as in text chat. The voice model is the default enabled RealtimeAudio model of
/// the model catalog, so no separate voice agent is set up anywhere.
/// </summary>
public sealed class AgentVoiceChatService(
    IAgentRepository agents,
    IAiModelDeploymentRepository deployments,
    IAgentChatSessionRepository sessions,
    IUnitOfWork unitOfWork,
    IAiRealtimeVoiceRuntime runtime,
    IOntologyFunctionRegistry functions,
    IAgentOntologyContextProvider ontologyContext,
    IAiUsagePricing usagePricing,
    IUsageLimitService? usageLimits = null,
    IAiFeatureUsageRecorder? usageRecorder = null,
    Sessions.IAgentSessionPreparer? sessionPreparer = null,
    IAgentVersionRepository? versions = null,
    IAgentMemoryRepository? memories = null) : IAgentVoiceChatService
{
    /// <summary>Sent as the error code when the plan's usage limit ends a voice conversation.</summary>
    public const string UsageLimitReachedCode = "USAGE_LIMIT_REACHED";

    /// <summary>Function results longer than this are cut: a spoken answer needs far less.</summary>
    public const int MaxFunctionOutputChars = 20_000;

    private const string ShortenedMarker = "\n[result shortened]";

    /// <summary>
    /// Functions that read or remember and answer at once. Those that create files, propose actions, pause for a form,
    /// end with typed output or call connectors (which may wait for approval) need the text chat.
    /// </summary>
    public static readonly IReadOnlySet<string> VoiceFunctions = new HashSet<string>(StringComparer.Ordinal)
    {
        OntologyFunctionApiNames.KnowledgeSearch,
        OntologyFunctionApiNames.ObjectsQuery,
        OntologyFunctionApiNames.MemoryUpdate,
        OntologyFunctionApiNames.SkillsLoad,
        OntologyFunctionApiNames.SkillsReadFile
    };

    /// <summary>How the agent talks: added after its own instructions.</summary>
    public const string VoiceInstructions =
        "## Voice conversation\n" +
        "You are talking with the person by voice, in real time. Reply in the language they speak. Keep answers short, " +
        "one to three sentences, unless they ask for more. Never read out source labels such as [S1] or [M1], links, " +
        "file paths or markup. Before you call a function, say a few words such as \"let me check\" so they know you " +
        "are looking it up. If they ask for something you cannot do in a voice conversation, such as creating a file " +
        "or changing data, say briefly that they can ask for it in the text chat.";

    // App languages and the locale speech recognition and the voice use for them.
    private static readonly Dictionary<string, string> Locales = new(StringComparer.OrdinalIgnoreCase)
    {
        ["vi"] = "vi-VN",
        ["en"] = "en-US",
        ["ja"] = "ja-JP",
        ["ko"] = "ko-KR",
        ["zh"] = "zh-CN"
    };

    public async Task<bool> IsAvailableAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty) return false;
        var agent = await agents.GetByIdForTenantAsync(agentId, tenantId, cancellationToken);
        if (agent is null || agent.Status == AgentStatus.Archived) return false;
        agent = await LatestVersionAsync(tenantId, agent, cancellationToken);
        return await VoiceModelAsync(cancellationToken) is not null && NeedsNoInputs(agent);
    }

    public async Task<Result<IAgentVoiceChatSession>> StartAsync(
        Guid tenantId,
        Guid userId,
        Guid agentId,
        string? language,
        CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty)
            return Result<IAgentVoiceChatSession>.Failure(AgentErrors.TenantContextRequired);
        if (userId == Guid.Empty)
            return Result<IAgentVoiceChatSession>.Failure(AgentErrors.UserContextRequired);

        var agent = await agents.GetByIdForTenantAsync(agentId, tenantId, cancellationToken);
        if (agent is null)
            return Result<IAgentVoiceChatSession>.Failure(AgentErrors.NotFound);
        if (agent.Status == AgentStatus.Archived)
            return Result<IAgentVoiceChatSession>.Failure(AgentChatErrors.AgentNotReady);

        // A new conversation runs the latest published version, as a new text chat does.
        var version = versions is null ? null : await versions.GetLatestAsync(tenantId, agentId, cancellationToken);
        if (version is not null) agent = Sessions.AgentVersions.Apply(agent, version);

        var model = await VoiceModelAsync(cancellationToken);
        if (model is null || !NeedsNoInputs(agent))
            return Result<IAgentVoiceChatSession>.Failure(AgentChatErrors.VoiceUnavailable);

        // Voice spends the same plan allowance as chat; a used-up session or week refuses the call before it starts.
        if (usageLimits is not null &&
            await usageLimits.TryStartAsync(userId, tenantId, cancellationToken) is { IsSuccess: false } refused)
            return Result<IAgentVoiceChatSession>.Failure(refused.Error!);

        var sessionId = Guid.CreateVersion7();
        var setup = Sessions.AgentSessionSetupJson.Read(agent.SessionSetup);
        var citations = new OntologyCitationScope();
        var pack = await ontologyContext.GetAsync(agent, cancellationToken);
        var preparation = sessionPreparer is null
            ? Sessions.AgentSessionPreparation.None with { Instructions = agent.Instructions }
            : await sessionPreparer.PrepareAsync(setup, sessionPreparer.CheckInputs(setup, null).Value!, agent.Instructions,
                pack?.Scope, userId, citations, cancellationToken);
        var selected = AgentCommandService.SelectedFunctions(agent).Where(VoiceFunctions.Contains).ToArray();
        var memory = memories is not null && selected.Contains(OntologyFunctionApiNames.MemoryUpdate)
            ? new AgentMemoryScope(await memories.ListAsync(tenantId, userId, agentId, cancellationToken))
            : null;
        var context = new OntologyFunctionContext(
            tenantId, userId, agentId, sessionId, Guid.CreateVersion7(), citations, [], pack?.Scope,
            Skills: setup?.Skills,
            Memory: memory,
            ObjectSets: preparation.Variables.Where(variable => variable.Error is null && variable.ObjectType is not null)
                .Select(variable => new OntologyObjectSet(variable.Name, variable.ObjectType!,
                    variable.Objects.Select(row => row.PrimaryKey).ToArray())).ToArray());
        var tools = await functions.GetAvailableToolsAsync(context, selected, cancellationToken);
        var instructions = AgentRunInstructions.Compose(preparation.Instructions, tools,
            ontologyContext: pack?.Text,
            sessionContext: preparation.SessionSection,
            memories: memory?.Entries.Select(entry => (entry.Label, entry.Content)).ToArray());
        var locale = language is not null && Locales.TryGetValue(language.Trim(), out var known) ? known : null;

        var providerResult = await runtime.StartSessionAsync(new AiRealtimeVoiceSessionRequest(
            model.DeploymentName,
            string.IsNullOrWhiteSpace(instructions) ? VoiceInstructions : $"{instructions.TrimEnd()}\n\n{VoiceInstructions}",
            locale,
            Tools: tools.Select(tool => new AiToolDefinition(tool.ToolName, AiToolType.Function, tool.Description,
                tool.ParameterSchema)).ToArray(),
            ReasoningEffort: AiModelCapabilities.ReasoningEffort(model)), cancellationToken);
        if (!providerResult.IsSuccess || providerResult.Value is null)
            return Result<IAgentVoiceChatSession>.Failure(AgentChatErrors.ProviderUnavailable);

        return Result<IAgentVoiceChatSession>.Success(new VoiceChatSession(
            providerResult.Value, new(sessionId, tenantId, userId, agentId, version?.Id, model, usagePricing.GetPrice(model),
                context, tools.Select(tool => tool.ToolName).ToHashSet(StringComparer.Ordinal)),
            sessions, unitOfWork, functions, usageLimits, usageRecorder));
    }

    // The default enabled voice model of the catalog, else the first enabled one.
    private async Task<AiModelDeploymentEntity?> VoiceModelAsync(CancellationToken cancellationToken) =>
        (await deployments.ListByTypeAsync(AiModelType.RealtimeAudio, enabledOnly: true, cancellationToken))
        .Where(deployment => deployment.DeletedAt is null)
        .OrderByDescending(deployment => deployment.IsDefault)
        .ThenBy(deployment => deployment.CreatedAt)
        .FirstOrDefault();

    private async Task<AgentEntity> LatestVersionAsync(Guid tenantId, AgentEntity agent, CancellationToken cancellationToken) =>
        versions is not null && await versions.GetLatestAsync(tenantId, agent.Id, cancellationToken) is { } version
            ? Sessions.AgentVersions.Apply(agent, version)
            : agent;

    // A voice conversation cannot fill in the agent's required session inputs first.
    private bool NeedsNoInputs(AgentEntity agent) =>
        sessionPreparer is null ||
        sessionPreparer.CheckInputs(Sessions.AgentSessionSetupJson.Read(agent.SessionSetup), null).IsSuccess;

    private sealed record VoiceRun(
        Guid SessionId,
        Guid TenantId,
        Guid UserId,
        Guid AgentId,
        Guid? AgentVersionId,
        AiModelDeploymentEntity Model,
        AiUsagePrice? Price,
        OntologyFunctionContext FunctionContext,
        IReadOnlySet<string> OfferedTools);

    private sealed class VoiceChatSession(
        IAiRealtimeVoiceSession provider,
        VoiceRun run,
        IAgentChatSessionRepository sessions,
        IUnitOfWork unitOfWork,
        IOntologyFunctionRegistry functions,
        IUsageLimitService? usageLimits,
        IAiFeatureUsageRecorder? usageRecorder) : IAgentVoiceChatSession
    {
        private AgentChatSessionEntity? persistedSession;
        private string pendingAssistantTranscript = string.Empty;
        private bool readinessEmitted;
        // Function calls of the response in progress were answered; it ends with a new response that uses them.
        private bool answeredCalls;
        private int disposed;

        public Task SendAudioAsync(ReadOnlyMemory<byte> pcm16Audio, CancellationToken cancellationToken) =>
            provider.SendAudioAsync(pcm16Audio, cancellationToken);

        public Task CancelResponseAsync(CancellationToken cancellationToken) =>
            provider.CancelResponseAsync(cancellationToken);

        public Task TruncateOutputAudioAsync(string itemId, int contentIndex, int audioEndMilliseconds,
            CancellationToken cancellationToken) =>
            provider.TruncateOutputAudioAsync(itemId, contentIndex, audioEndMilliseconds, cancellationToken);

        public async IAsyncEnumerable<AgentVoiceChatEvent> ReadEventsAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await foreach (var providerEvent in provider.ReadEventsAsync(cancellationToken))
            {
                switch (providerEvent.Type)
                {
                    case AiRealtimeVoiceEventType.ConversationStarted:
                        break;
                    case AiRealtimeVoiceEventType.SessionReady:
                        if (readinessEmitted)
                            break;
                        if (string.IsNullOrWhiteSpace(providerEvent.ProviderConversationId))
                        {
                            yield return new(AgentVoiceChatEventType.Error, ErrorCode: "ProviderUnavailable");
                            yield break;
                        }
                        await PersistConversationAsync(providerEvent.ProviderConversationId, cancellationToken);
                        readinessEmitted = true;
                        yield return new(AgentVoiceChatEventType.ConversationStarted, persistedSession!.Id);
                        yield return new(AgentVoiceChatEventType.SessionReady, persistedSession.Id);
                        break;
                    case AiRealtimeVoiceEventType.UserTranscript:
                        if (!string.IsNullOrWhiteSpace(providerEvent.Text) && persistedSession is not null)
                        {
                            await PersistTranscriptAsync(AgentChatMessageRole.User, providerEvent.Text.Trim(), cancellationToken);
                            yield return Map(providerEvent, persistedSession.Id);
                        }
                        break;
                    case AiRealtimeVoiceEventType.AssistantTranscript:
                        pendingAssistantTranscript = providerEvent.Text?.Trim() ?? string.Empty;
                        if (persistedSession is not null)
                            yield return Map(providerEvent, persistedSession.Id);
                        break;
                    case AiRealtimeVoiceEventType.FunctionCall:
                        if (persistedSession is null || string.IsNullOrWhiteSpace(providerEvent.ItemId))
                            break;
                        var call = functions.Describe(providerEvent.FunctionName ?? "", providerEvent.Text ?? "{}");
                        yield return new(AgentVoiceChatEventType.ToolStarted, persistedSession.Id, Text: call.ApiName);
                        await AnswerCallAsync(providerEvent, cancellationToken);
                        break;
                    case AiRealtimeVoiceEventType.ResponseFinished:
                        if (providerEvent.ResponseStatus == AiRealtimeVoiceResponseStatus.Completed &&
                            !string.IsNullOrWhiteSpace(pendingAssistantTranscript) && persistedSession is not null)
                            await PersistTranscriptAsync(AgentChatMessageRole.Assistant,
                                pendingAssistantTranscript, cancellationToken);
                        pendingAssistantTranscript = string.Empty;
                        if (persistedSession is not null)
                            yield return Map(providerEvent, persistedSession.Id);
                        // The finished response is paid for; once that uses up the allowance the conversation ends
                        // (the response already played to the end).
                        if (await RecordUsageAsync(providerEvent.Usage, cancellationToken))
                        {
                            yield return new(AgentVoiceChatEventType.Error, persistedSession?.Id,
                                ErrorCode: UsageLimitReachedCode);
                            yield break;
                        }
                        // A response that called functions ends there; the agent answers from their results. When the
                        // person interrupted it instead, their new words start the next response.
                        if (answeredCalls && providerEvent.ResponseStatus == AiRealtimeVoiceResponseStatus.Completed)
                            await provider.StartResponseAsync(cancellationToken);
                        answeredCalls = false;
                        break;
                    case AiRealtimeVoiceEventType.ResponseRejected:
                        break;
                    default:
                        yield return Map(providerEvent, persistedSession?.Id);
                        break;
                }
            }
        }

        // Runs the call like text chat does (only the functions offered to this session) and gives the result back.
        private async Task AnswerCallAsync(AiRealtimeVoiceEvent call, CancellationToken cancellationToken)
        {
            var name = call.FunctionName ?? "";
            var invocation = run.OfferedTools.Contains(name)
                ? await functions.InvokeAsync(run.FunctionContext, name, call.Text ?? "{}", cancellationToken)
                : new OntologyFunctionInvocation(name, "", OntologyFunctionResult.Failure(
                    OntologyFunctionErrorCodes.UnknownFunction, $"The function '{name}' is not available."));
            // memory.update stages its changes; they are saved with the conversation.
            await unitOfWork.SaveChangesAsync(cancellationToken);
            var output = invocation.Result.ModelContent;
            if (output.Length > MaxFunctionOutputChars)
                output = string.Concat(output.AsSpan(0, MaxFunctionOutputChars - ShortenedMarker.Length), ShortenedMarker);
            await provider.SendFunctionResultAsync(call.ItemId!, output, cancellationToken);
            answeredCalls = true;
        }

        /// <summary>Records the response's cost; true when the plan's allowance is now used up.</summary>
        private async Task<bool> RecordUsageAsync(AiRealtimeVoiceUsage? usage, CancellationToken cancellationToken)
        {
            if (usage is not null && usageRecorder is not null && persistedSession is not null)
                await usageRecorder.RecordVoiceAsync(
                    new AiFeatureUsageSource(run.TenantId, run.UserId, run.AgentId, AiFeatureUsageKeys.AgentVoice,
                        persistedSession.Id),
                    run.Model.DeploymentName, run.Price, usage, cancellationToken);
            return usageLimits is not null &&
                   (await usageLimits.GetAsync(run.UserId, run.TenantId, cancellationToken)).LimitReached;
        }

        private async Task PersistConversationAsync(string providerSessionId, CancellationToken cancellationToken)
        {
            var now = DateTime.UtcNow;
            persistedSession = new AgentChatSessionEntity
            {
                Id = run.SessionId,
                TenantId = run.TenantId,
                UserId = run.UserId,
                AgentId = run.AgentId,
                // Nothing is kept at the provider; a later text turn creates the provider conversation.
                ProviderConversationId = AgentVoiceConversations.Marker(providerSessionId),
                ProviderAgentName = $"lumora:{run.AgentId:N}",
                AgentVersionId = run.AgentVersionId,
                AiModelDeploymentId = run.Model.Id,
                Status = AgentChatSessionStatus.Active,
                StorageMode = AgentChatStorageMode.AppAndProvider,
                CreatedAt = now,
                UpdatedAt = now
            };
            await sessions.AddAsync(persistedSession, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        private async Task PersistTranscriptAsync(
            AgentChatMessageRole role,
            string content,
            CancellationToken cancellationToken)
        {
            var session = persistedSession!;
            var now = DateTime.UtcNow;
            session.MessageCount++;
            session.UpdatedAt = now;
            session.LastMessagePreview = content[..Math.Min(200, content.Length)];
            if (role == AgentChatMessageRole.User && session.Title.Length == 0)
                session.Title = ConversationTitles.Fallback(content);
            session.Messages.Add(new AgentChatMessageEntity
            {
                TenantId = run.TenantId,
                SessionId = session.Id,
                Role = role,
                Content = content,
                Format = AgentChatMessageFormat.PlainText,
                StorageMode = AgentChatStorageMode.AppAndProvider,
                Sequence = session.MessageCount,
                AiModelDeploymentId = run.Model.Id,
                CreatedAt = now
            });
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        private static AgentVoiceChatEvent Map(AiRealtimeVoiceEvent item, Guid? sessionId) => new(
            item.Type switch
            {
                AiRealtimeVoiceEventType.ConversationStarted => AgentVoiceChatEventType.ConversationStarted,
                AiRealtimeVoiceEventType.SessionReady => AgentVoiceChatEventType.SessionReady,
                AiRealtimeVoiceEventType.OutputAudioDelta => AgentVoiceChatEventType.OutputAudioDelta,
                AiRealtimeVoiceEventType.SpeechStarted => AgentVoiceChatEventType.SpeechStarted,
                AiRealtimeVoiceEventType.UserTranscript => AgentVoiceChatEventType.UserTranscript,
                AiRealtimeVoiceEventType.AssistantTranscript => AgentVoiceChatEventType.AssistantTranscript,
                AiRealtimeVoiceEventType.ResponseFinished => AgentVoiceChatEventType.ResponseFinished,
                _ => AgentVoiceChatEventType.Error
            },
            sessionId,
            item.Audio,
            item.Text,
            item.ItemId,
            item.ContentIndex,
            item.ResponseStatus,
            item.ErrorCode);

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
                await provider.DisposeAsync();
        }
    }
}
