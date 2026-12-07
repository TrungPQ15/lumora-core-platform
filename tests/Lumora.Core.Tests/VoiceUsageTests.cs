using System.Reflection;
using System.Runtime.CompilerServices;
using Lumora.AI.Platform.Abstractions.Chat;
using Lumora.AI.Platform.Abstractions.Results;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Commands;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Application.Features.Agents.Usage;
using Lumora.Core.Application.Features.Billing.Contracts;
using Lumora.Core.Application.Features.Billing.Errors;
using Lumora.Core.Application.Features.Billing.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Features.Agents.Services;
using Lumora.Core.Infrastructure.Features.Agents.Options;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Lumora.Core.Tests;

/// <summary>Voice and product features count against the plan's limits (docs/billing-tiers-usage-limits-plan.md).</summary>
public sealed class VoiceUsageTests
{
    private static readonly AiRealtimeVoiceUsage OneResponse = new(
        InputTextTokens: 1_000, InputAudioTokens: 2_000, CachedInputTextTokens: 500, CachedInputAudioTokens: 1_000,
        OutputTextTokens: 300, OutputAudioTokens: 4_000);

    [Fact]
    public void Voice_tokens_are_priced_by_kind_and_unpriced_without_audio_prices()
    {
        var price = new AiUsagePrice("v", InputUsdPerMillionTokens: 4m, OutputUsdPerMillionTokens: 16m,
            CachedInputUsdPerMillionTokens: 0.4m, AudioInputUsdPerMillionTokens: 32m, AudioOutputUsdPerMillionTokens: 64m);

        // 500 text × $4 + 1,000 audio × $32 + 1,500 cached × $0.40 + 300 text out × $16 + 4,000 audio out × $64
        Assert.Equal(0.2954m, price.EstimateVoice(1_000, 2_000, 500, 1_000, 300, 4_000));
        Assert.Null((price with { AudioOutputUsdPerMillionTokens = null }).EstimateVoice(0, 0, 0, 0, 0, 10));
        Assert.Equal(0.000016m, (price with { AudioInputUsdPerMillionTokens = null }).EstimateVoice(0, 0, 0, 0, 1, 0));
    }

    [Fact]
    public void A_voice_agent_prices_its_own_conversations_once_every_required_price_is_set()
    {
        var binding = new AgentProviderBindingEntity
        {
            InteractionMode = AgentInteractionMode.Voice,
            VoiceTextInputUsdPerMillionTokens = 4m,
            VoiceTextOutputUsdPerMillionTokens = 16m,
            VoiceAudioInputUsdPerMillionTokens = 32m,
            VoiceAudioOutputUsdPerMillionTokens = 64m
        };

        var price = AgentVoicePrices.Of(binding)!.ToUsagePrice()!;

        Assert.Equal("voice:4/-/16/a32:64", price.Version);
        Assert.Equal(64m, price.AudioOutputUsdPerMillionTokens);
        Assert.Null((AgentVoicePrices.Of(binding)! with { AudioInput = null }).ToUsagePrice());
        Assert.Null(AgentVoicePrices.Of(new AgentProviderBindingEntity { InteractionMode = AgentInteractionMode.Text }));
    }

    [Fact]
    public void Voice_prices_are_checked_and_only_voice_settings_take_them()
    {
        var validator = new Lumora.Core.Application.Features.Agents.Validators.ProvisionAgentCommandValidator();
        ProvisionAgentCommand Voice(AgentVoicePrices? prices) => new(Guid.NewGuid(), Guid.NewGuid(),
            InteractionMode: AgentInteractionMode.Voice, ProviderAgentName: "agent-voice", VoicePrices: prices);

        Assert.True(validator.Validate(Voice(new(4m, 0.4m, 16m, 32m, 64m))).IsValid);
        Assert.True(validator.Validate(Voice(null)).IsValid, "a voice agent may be saved before its prices are known");
        Assert.False(validator.Validate(Voice(new(4m, null, 16m, -1m, 64m))).IsValid);
        Assert.False(validator.Validate(Voice(new(4m, 5m, 16m, 32m, 64m))).IsValid, "cached above text input");
        Assert.False(validator.Validate(new ProvisionAgentCommand(Guid.NewGuid(), Guid.NewGuid(),
            InteractionMode: AgentInteractionMode.Text, VoicePrices: new(4m, null, 16m, 32m, 64m))).IsValid);
    }

    [Fact]
    public async Task Recorder_saves_a_feature_usage_record_with_audio_tokens_and_cost()
    {
        var fixture = new RecorderFixture();
        var source = new AiFeatureUsageSource(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "language.speaking", Guid.NewGuid());

        await fixture.Recorder.RecordVoiceAsync(source, "voice-model",
            new AgentVoicePrices(4m, 0.4m, 16m, 32m, 64m).ToUsagePrice(), OneResponse, default);

        var record = Assert.Single(fixture.Saved);
        Assert.Equal("language.speaking", record.FeatureKey);
        Assert.Equal(source.ReferenceId, record.FeatureReferenceId);
        Assert.Null(record.MessageId);
        Assert.Equal(fixture.Deployment.Id, record.AiModelDeploymentId);
        Assert.Equal(3_000, record.InputTokenCount);
        Assert.Equal(4_300, record.OutputTokenCount);
        Assert.Equal(2_000, record.AudioInputTokenCount);
        Assert.Equal(4_000, record.AudioOutputTokenCount);
        Assert.Equal(AiUsageCostStatus.Estimated, record.CostStatus);
        Assert.Equal(0.2954m, record.EstimatedCostUsd);
    }

    [Fact]
    public async Task Recorder_prices_text_calls_and_skips_models_missing_from_the_catalog()
    {
        var fixture = new RecorderFixture();
        var source = new AiFeatureUsageSource(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "language.writing", Guid.NewGuid());

        await fixture.Recorder.RecordTextAsync(source, "voice-model", 1_000, 500, 200, null, default);
        await fixture.Recorder.RecordTextAsync(source, "unknown-model", 1_000, 500, null, null, default);

        var record = Assert.Single(fixture.Saved);
        // 800 × $4 + 200 × $0.40 + 500 × $16
        Assert.Equal(0.01128m, record.EstimatedCostUsd);
        Assert.Null(record.AudioInputTokenCount);
    }

    [Fact]
    public async Task Voice_chat_is_refused_before_it_starts_when_the_allowance_is_used_up()
    {
        var fixture = new VoiceFixture([]) { Limits = { Allowed = false } };

        var result = await fixture.Service.StartAsync(fixture.Agent.TenantId, fixture.UserId, fixture.Agent.Id, default);

        Assert.Equal(SubscriptionTierErrors.UsageLimitReached, result.Error);
        Assert.False(fixture.ProviderStarted);
    }

    [Fact]
    public async Task Voice_chat_records_each_response_and_ends_after_the_one_that_uses_up_the_allowance()
    {
        var fixture = new VoiceFixture([
            new(AiRealtimeVoiceEventType.SessionReady, ProviderConversationId: "conversation-1"),
            new(AiRealtimeVoiceEventType.AssistantTranscript, Text: "First answer"),
            new(AiRealtimeVoiceEventType.ResponseFinished, ResponseStatus: AiRealtimeVoiceResponseStatus.Completed,
                Usage: OneResponse),
            new(AiRealtimeVoiceEventType.AssistantTranscript, Text: "Second answer"),
            new(AiRealtimeVoiceEventType.ResponseFinished, ResponseStatus: AiRealtimeVoiceResponseStatus.Completed,
                Usage: OneResponse),
            new(AiRealtimeVoiceEventType.AssistantTranscript, Text: "Never heard")
        ]);
        fixture.Limits.ReachedAfterRecords = 2;

        var start = await fixture.Service.StartAsync(fixture.Agent.TenantId, fixture.UserId, fixture.Agent.Id, default);
        await using var session = start.Value!;
        var events = new List<AgentVoiceChatEvent>();
        await foreach (var item in session.ReadEventsAsync(default)) events.Add(item);

        Assert.Equal(2, fixture.Recorded.Count);
        Assert.All(fixture.Recorded, source => Assert.Equal(AiFeatureUsageKeys.AgentVoice, source.FeatureKey));
        Assert.Equal(2, events.Count(item => item.Type == AgentVoiceChatEventType.ResponseFinished));
        var last = events[^1];
        Assert.Equal(AgentVoiceChatEventType.Error, last.Type);
        Assert.Equal(AgentVoiceChatService.UsageLimitReachedCode, last.ErrorCode);
        Assert.DoesNotContain(events, item => item.Text == "Never heard");
    }

    private sealed class RecorderFixture
    {
        public AiModelDeploymentEntity Deployment { get; } = new()
        {
            DeploymentName = "voice-model",
            InputUsdPerMillionTokens = 4m,
            OutputUsdPerMillionTokens = 16m,
            CachedInputUsdPerMillionTokens = 0.4m
        };
        public List<AiUsageRecordEntity> Saved { get; } = [];
        public AiFeatureUsageRecorder Recorder { get; }

        public RecorderFixture() => Recorder = new AiFeatureUsageRecorder(
            Stub<IAiModelDeploymentRepository>((method, args) => method.Name switch
            {
                nameof(IAiModelDeploymentRepository.GetByDeploymentNameAsync) => Task.FromResult(
                    (string)args![0]! == Deployment.DeploymentName ? Deployment : null),
                nameof(IAiModelDeploymentRepository.AddUsageRecordAsync) => Add((AiUsageRecordEntity)args![0]!),
                _ => throw new NotSupportedException(method.Name)
            }),
            new AiUsagePricing(new Snapshot(new AiUsagePricingOptions())),
            TimeProvider.System,
            NullLogger<AiFeatureUsageRecorder>.Instance);

        private Task Add(AiUsageRecordEntity record)
        {
            Saved.Add(record);
            return Task.CompletedTask;
        }
    }

    private sealed class VoiceFixture
    {
        public Guid UserId { get; } = Guid.NewGuid();
        public AgentEntity Agent { get; } = new() { Id = Guid.NewGuid(), TenantId = Guid.NewGuid(), Name = "Voice", Status = AgentStatus.Ready };
        public SwitchableLimits Limits { get; } = new();
        public List<AiFeatureUsageSource> Recorded { get; } = [];
        public bool ProviderStarted { get; private set; }
        public AgentVoiceChatService Service { get; }

        public VoiceFixture(IReadOnlyList<AiRealtimeVoiceEvent> events)
        {
            var binding = new AgentProviderBindingEntity
            {
                TenantId = Agent.TenantId,
                AgentId = Agent.Id,
                Provider = AgentProviderNames.MicrosoftFoundry,
                ProviderAgentName = "voice",
                InteractionMode = AgentInteractionMode.Voice,
                Status = AgentProviderBindingStatus.Ready,
                IsActive = true,
                ModelDeploymentName = "voice-model",
                VoiceTextInputUsdPerMillionTokens = 4m,
                VoiceTextOutputUsdPerMillionTokens = 16m,
                VoiceAudioInputUsdPerMillionTokens = 32m,
                VoiceAudioOutputUsdPerMillionTokens = 64m
            };
            Limits.Recorded = Recorded;
            Service = new AgentVoiceChatService(
                Stub<IAgentRepository>((_, _) => Task.FromResult<AgentEntity?>(Agent)),
                Stub<IAgentProviderBindingRepository>((_, _) => Task.FromResult<AgentProviderBindingEntity?>(binding)),
                Stub<IAgentChatSessionRepository>((_, _) => Task.CompletedTask),
                Stub<IUnitOfWork>((_, _) => Task.FromResult(1)),
                new Runtime(() => ProviderStarted = true, new Provider(events)),
                Limits,
                Stub<IAiFeatureUsageRecorder>((method, args) =>
                {
                    Assert.Equal(nameof(IAiFeatureUsageRecorder.RecordVoiceAsync), method.Name);
                    Assert.Equal("voice-model", args![1]);
                    Assert.Equal("voice:4/-/16/a32:64", ((AiUsagePrice)args[2]!).Version);
                    Recorded.Add((AiFeatureUsageSource)args[0]!);
                    return Task.CompletedTask;
                }));
        }
    }

    private sealed class SwitchableLimits : IUsageLimitService
    {
        public bool Allowed { get; set; } = true;
        public int ReachedAfterRecords { get; set; } = int.MaxValue;
        public List<AiFeatureUsageSource> Recorded { get; set; } = [];

        public Task<Result> TryStartAsync(Guid userId, Guid? tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(Allowed ? Result.Success() : Result.Failure(SubscriptionTierErrors.UsageLimitReached));

        public Task<UsageResponse> GetAsync(Guid userId, Guid? tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(new UsageResponse(SubscriptionTier.Pro, Recorded.Count >= ReachedAfterRecords, null,
                new UsageWindowResponse(0, null), new UsageWindowResponse(0, null)));
    }

    private sealed class Runtime(Action started, IAiRealtimeVoiceSession session) : IAiRealtimeVoiceRuntime
    {
        public Task<AiResult<IAiRealtimeVoiceSession>> StartSessionAsync(AiRealtimeVoiceSessionRequest request,
            CancellationToken cancellationToken)
        {
            started();
            return Task.FromResult(AiResult<IAiRealtimeVoiceSession>.Success(session));
        }
    }

    private sealed class Provider(IReadOnlyList<AiRealtimeVoiceEvent> events) : IAiRealtimeVoiceSession
    {
        public Task SendAudioAsync(ReadOnlyMemory<byte> pcm16Audio, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task CancelResponseAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task AddSystemInstructionsAsync(string instructions, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StartResponseAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task TruncateOutputAudioAsync(string itemId, int contentIndex, int audioEndMilliseconds,
            CancellationToken cancellationToken) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public async IAsyncEnumerable<AiRealtimeVoiceEvent> ReadEventsAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            foreach (var item in events)
            {
                yield return item;
                await Task.Yield();
            }
        }
    }

    private sealed class Snapshot(AiUsagePricingOptions value) : IOptionsSnapshot<AiUsagePricingOptions>
    {
        public AiUsagePricingOptions Value => value;
        public AiUsagePricingOptions Get(string? name) => value;
    }

    private static T Stub<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var stub = DispatchProxy.Create<T, MethodStub>();
        ((MethodStub)(object)stub).Handler = handler;
        return stub;
    }

    public class MethodStub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler { get; set; } = null!;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod!, args);
    }
}
