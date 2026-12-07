using System.Runtime.CompilerServices;
using Lumora.AI.Platform.Abstractions.Chat;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Usage;
using Lumora.Core.Application.Features.Billing.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Agents.Services;

public sealed class AgentVoiceChatService(
    IAgentRepository agents,
    IAgentProviderBindingRepository bindings,
    IAgentChatSessionRepository sessions,
    IUnitOfWork unitOfWork,
    IAiRealtimeVoiceRuntime runtime,
    IUsageLimitService? usageLimits = null,
    IAiFeatureUsageRecorder? usageRecorder = null) : IAgentVoiceChatService
{
    /// <summary>Sent as the error code when the plan's usage limit ends a voice conversation.</summary>
    public const string UsageLimitReachedCode = "USAGE_LIMIT_REACHED";

    /// <summary>
    /// Voice conversations cannot run LumoraOntology functions (knowledge search, files, objects, actions). When the user
    /// asks for something that needs them, the agent says so and suggests the text chat.
    /// </summary>
    public const string VoiceLimitsInstruction =
        "This is a voice conversation. In voice mode you cannot search the knowledge base, read or analyse files, " +
        "look up business data, or run actions. If the user asks for something that needs any of these, say briefly, " +
        "in the user's language, that this is not available in voice mode yet and that they can switch to the text chat " +
        "for it. Do not guess or invent such information.";

    public async Task<Result<IAgentVoiceChatSession>> StartAsync(
        Guid tenantId,
        Guid userId,
        Guid agentId,
        CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty)
            return Result<IAgentVoiceChatSession>.Failure(AgentErrors.TenantContextRequired);
        if (userId == Guid.Empty)
            return Result<IAgentVoiceChatSession>.Failure(AgentErrors.UserContextRequired);

        var agent = await agents.GetByIdForTenantAsync(agentId, tenantId, cancellationToken);
        if (agent is null)
            return Result<IAgentVoiceChatSession>.Failure(AgentErrors.NotFound);
        if (agent.Status is not (AgentStatus.Ready or AgentStatus.Published))
            return Result<IAgentVoiceChatSession>.Failure(AgentChatErrors.AgentNotReady);

        var binding = await bindings.GetActiveByAgentForTenantAsync(
            agentId, tenantId, AgentProviderNames.MicrosoftFoundry, cancellationToken);
        if (binding is null || binding.Status != AgentProviderBindingStatus.Ready ||
            binding.InteractionMode != AgentInteractionMode.Voice ||
            string.IsNullOrWhiteSpace(binding.ProviderAgentName))
            return Result<IAgentVoiceChatSession>.Failure(AgentChatErrors.UnsupportedAgentMode);

        // Voice spends the same plan allowance as chat; a used-up session or week refuses the call before it starts.
        if (usageLimits is not null &&
            await usageLimits.TryStartAsync(userId, tenantId, cancellationToken) is { IsSuccess: false } refused)
            return Result<IAgentVoiceChatSession>.Failure(refused.Error!);

        var providerResult = await runtime.StartSessionAsync(
            new AiRealtimeVoiceSessionRequest(binding.ProviderAgentName, binding.ProviderAgentVersion), cancellationToken);
        if (!providerResult.IsSuccess || providerResult.Value is null)
            return Result<IAgentVoiceChatSession>.Failure(AgentChatErrors.ProviderUnavailable);

        return Result<IAgentVoiceChatSession>.Success(new VoiceChatSession(
            providerResult.Value, binding, tenantId, userId, agentId, sessions, unitOfWork, usageLimits, usageRecorder));
    }

    private sealed class VoiceChatSession(
        IAiRealtimeVoiceSession provider,
        AgentProviderBindingEntity binding,
        Guid tenantId,
        Guid userId,
        Guid agentId,
        IAgentChatSessionRepository sessions,
        IUnitOfWork unitOfWork,
        IUsageLimitService? usageLimits,
        IAiFeatureUsageRecorder? usageRecorder) : IAgentVoiceChatSession
    {
        private AgentChatSessionEntity? persistedSession;
        private string pendingAssistantTranscript = string.Empty;
        private bool readinessEmitted;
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
                    case AiRealtimeVoiceEventType.SessionReady:
                        if (persistedSession is null && string.IsNullOrWhiteSpace(providerEvent.ProviderConversationId))
                        {
                            if (providerEvent.Type == AiRealtimeVoiceEventType.SessionReady)
                                break;
                            yield return new(AgentVoiceChatEventType.Error, ErrorCode: "ProviderUnavailable");
                            yield break;
                        }
                        if (persistedSession is null)
                        {
                            await PersistConversationAsync(providerEvent.ProviderConversationId!, cancellationToken);
                            yield return new(AgentVoiceChatEventType.ConversationStarted, persistedSession!.Id);
                        }
                        else if (providerEvent.ProviderConversationId is { } providerConversationId &&
                                 !string.Equals(persistedSession.ProviderConversationId, providerConversationId,
                                     StringComparison.Ordinal))
                        {
                            yield return new(AgentVoiceChatEventType.Error, ErrorCode: "ProviderUnavailable");
                            yield break;
                        }
                        if (!readinessEmitted)
                        {
                            readinessEmitted = true;
                            // Voice runs no functions; the agent says so instead of guessing (decided 2026-11-16).
                            await provider.AddSystemInstructionsAsync(VoiceLimitsInstruction, cancellationToken);
                            yield return new(AgentVoiceChatEventType.SessionReady, persistedSession!.Id);
                        }
                        break;
                    case AiRealtimeVoiceEventType.UserTranscript:
                        if (!string.IsNullOrWhiteSpace(providerEvent.Text))
                        {
                            if (persistedSession is null)
                            {
                                yield return new(AgentVoiceChatEventType.Error, ErrorCode: "ProviderUnavailable");
                                yield break;
                            }
                            await PersistTranscriptAsync(AgentChatMessageRole.User, providerEvent.Text, cancellationToken);
                            yield return Map(providerEvent, persistedSession.Id);
                        }
                        break;
                    case AiRealtimeVoiceEventType.AssistantTranscript:
                        pendingAssistantTranscript = providerEvent.Text?.Trim() ?? string.Empty;
                        if (persistedSession is not null)
                            yield return Map(providerEvent, persistedSession.Id);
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
                        break;
                    default:
                        yield return Map(providerEvent, persistedSession?.Id);
                        break;
                }
            }
        }

        /// <summary>Records the response's cost; true when the plan's allowance is now used up.</summary>
        private async Task<bool> RecordUsageAsync(AiRealtimeVoiceUsage? usage, CancellationToken cancellationToken)
        {
            if (usage is not null && usageRecorder is not null && persistedSession is not null)
                await usageRecorder.RecordVoiceAsync(
                    new AiFeatureUsageSource(tenantId, userId, agentId, AiFeatureUsageKeys.AgentVoice, persistedSession.Id),
                    binding.ModelDeploymentName, AgentVoicePrices.Of(binding)?.ToUsagePrice(), usage, cancellationToken);
            return usageLimits is not null && (await usageLimits.GetAsync(userId, tenantId, cancellationToken)).LimitReached;
        }

        private async Task PersistConversationAsync(string providerConversationId, CancellationToken cancellationToken)
        {
            var now = DateTime.UtcNow;
            persistedSession = new AgentChatSessionEntity
            {
                TenantId = tenantId,
                UserId = userId,
                AgentId = agentId,
                ProviderConversationId = providerConversationId,
                ProviderAgentName = binding.ProviderAgentName!,
                ProviderAgentVersion = binding.ProviderAgentVersion,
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
                TenantId = tenantId,
                SessionId = session.Id,
                Role = role,
                Content = content,
                Format = AgentChatMessageFormat.PlainText,
                StorageMode = AgentChatStorageMode.AppAndProvider,
                Sequence = session.MessageCount,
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