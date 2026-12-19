using System.Reflection;
using System.Runtime.CompilerServices;
using Lumora.AI.Platform.Abstractions.Chat;
using Lumora.AI.Platform.Abstractions.Results;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Runtime;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Application.Features.Agents.Usage;
using Lumora.Core.Application.Features.Billing.Interfaces;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Features.Agents.Options;
using Lumora.Core.Infrastructure.Features.Agents.Services;
using Microsoft.Extensions.Options;
using Xunit;

namespace Lumora.Core.Tests;

/// <summary>Voice runs the Lumora agent itself on the catalog's voice model (docs/voice-chat-plan.md).</summary>
public sealed class VoiceChatTests
{
    [Fact]
    public async Task Voice_sends_the_agent_definition_and_only_the_functions_a_conversation_can_use()
    {
        var fixture = new VoiceChatFixture([]);
        fixture.Agent.Instructions = "You answer questions about the shop.";

        var start = await fixture.StartAsync("vi");

        Assert.True(start.IsSuccess);
        var request = fixture.Runtime.Request!;
        Assert.Equal("voice-model", request.Model);
        Assert.Equal("vi-VN", request.Language);
        Assert.StartsWith("You answer questions about the shop.", request.Instructions);
        Assert.EndsWith(AgentVoiceChatService.VoiceInstructions, request.Instructions);
        // actions.propose and files.analyze are selected but need the text chat.
        Assert.Equal([OntologyFunctionApiNames.KnowledgeSearch], fixture.SelectedFunctions);
        var tool = Assert.Single(request.Tools!);
        Assert.Equal("knowledge_search", tool.Name);
        Assert.Equal("medium", request.ReasoningEffort);
        Assert.Null(request.Voice);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("fr")]
    public async Task Unknown_languages_leave_recognition_to_detect_the_language(string? language)
    {
        var fixture = new VoiceChatFixture([]);

        await fixture.StartAsync(language);

        Assert.Null(fixture.Runtime.Request!.Language);
    }

    [Fact]
    public async Task Voice_is_unavailable_without_an_enabled_voice_model()
    {
        var fixture = new VoiceChatFixture([]);
        fixture.Models.Clear();

        var start = await fixture.StartAsync("en");

        Assert.Equal(AgentChatErrors.VoiceUnavailable, start.Error);
        Assert.Null(fixture.Runtime.Request);
        Assert.False(await fixture.Service.IsAvailableAsync(fixture.Agent.TenantId, fixture.Agent.Id, default));
    }

    [Fact]
    public async Task The_default_voice_model_is_used_and_deleted_models_are_skipped()
    {
        var fixture = new VoiceChatFixture([]);
        var deleted = VoiceChatFixture.Model("deleted-model");
        deleted.IsDefault = true;
        deleted.DeletedAt = DateTime.UtcNow;
        var preferred = VoiceChatFixture.Model("preferred-model");
        preferred.IsDefault = true;
        fixture.Models.InsertRange(0, [deleted, preferred]);

        Assert.True(await fixture.Service.IsAvailableAsync(fixture.Agent.TenantId, fixture.Agent.Id, default));
        await fixture.StartAsync("en");

        Assert.Equal("preferred-model", fixture.Runtime.Request!.Model);
    }

    [Fact]
    public async Task Archived_and_unknown_agents_are_refused()
    {
        var fixture = new VoiceChatFixture([]);
        fixture.Agent.Status = AgentStatus.Archived;

        Assert.Equal(AgentChatErrors.AgentNotReady, (await fixture.StartAsync("en")).Error);
        Assert.False(await fixture.Service.IsAvailableAsync(fixture.Agent.TenantId, fixture.Agent.Id, default));
        Assert.Equal(AgentErrors.NotFound,
            (await fixture.Service.StartAsync(fixture.Agent.TenantId, fixture.UserId, Guid.NewGuid(), "en", default)).Error);
        Assert.Null(fixture.Runtime.Request);
    }

    [Fact]
    public async Task A_provider_failure_is_reported_without_details()
    {
        var fixture = new VoiceChatFixture([]);
        fixture.Runtime.Failure = "ProviderUnavailable";

        var start = await fixture.StartAsync("en");

        Assert.Equal(AgentChatErrors.ProviderUnavailable, start.Error);
    }

    [Fact]
    public async Task The_conversation_is_saved_as_voice_only_and_keeps_completed_transcripts()
    {
        var fixture = new VoiceChatFixture([
            new(AiRealtimeVoiceEventType.ConversationStarted, ProviderConversationId: "sess_1"),
            new(AiRealtimeVoiceEventType.SessionReady, ProviderConversationId: "sess_1"),
            new(AiRealtimeVoiceEventType.UserTranscript, Text: " Hi "),
            new(AiRealtimeVoiceEventType.AssistantTranscript, Text: "Hello"),
            new(AiRealtimeVoiceEventType.ResponseFinished, ResponseStatus: AiRealtimeVoiceResponseStatus.Completed),
            new(AiRealtimeVoiceEventType.AssistantTranscript, Text: "Unfinished"),
            new(AiRealtimeVoiceEventType.ResponseFinished, ResponseStatus: AiRealtimeVoiceResponseStatus.Cancelled)
        ]);

        var events = await fixture.RunAsync();

        var session = fixture.Saved!;
        Assert.Equal(AgentVoiceConversations.Marker("sess_1"), session.ProviderConversationId);
        Assert.True(AgentVoiceConversations.IsVoiceOnly(session.ProviderConversationId));
        Assert.Equal($"lumora:{fixture.Agent.Id:N}", session.ProviderAgentName);
        Assert.Equal(fixture.Models[0].Id, session.AiModelDeploymentId);
        Assert.Equal(["Hi", "Hello"], session.Messages.Select(message => message.Content));
        Assert.Equal([AgentChatMessageRole.User, AgentChatMessageRole.Assistant],
            session.Messages.Select(message => message.Role));
        Assert.Equal("Hi", session.Title);
        Assert.Equal([AgentVoiceChatEventType.ConversationStarted, AgentVoiceChatEventType.SessionReady],
            events.Take(2).Select(item => item.Type));
        Assert.Single(events, item => item.Type == AgentVoiceChatEventType.ConversationStarted);
        Assert.All(events, item => Assert.Equal(session.Id, item.SessionId));
    }

    [Fact]
    public async Task Function_calls_run_in_core_and_the_agent_answers_from_their_results()
    {
        var fixture = new VoiceChatFixture([
            new(AiRealtimeVoiceEventType.SessionReady, ProviderConversationId: "sess_1"),
            new(AiRealtimeVoiceEventType.UserTranscript, Text: "What is the return policy?"),
            new(AiRealtimeVoiceEventType.FunctionCall, ItemId: "call_1", FunctionName: "knowledge_search",
                Text: """{"query":"return policy"}"""),
            new(AiRealtimeVoiceEventType.ResponseFinished, ResponseStatus: AiRealtimeVoiceResponseStatus.Completed),
            new(AiRealtimeVoiceEventType.AssistantTranscript, Text: "You can return items within 30 days."),
            new(AiRealtimeVoiceEventType.ResponseFinished, ResponseStatus: AiRealtimeVoiceResponseStatus.Completed)
        ]);

        var events = await fixture.RunAsync();

        var invocation = Assert.Single(fixture.Invocations);
        Assert.Equal(("knowledge_search", """{"query":"return policy"}"""), invocation);
        Assert.Equal([("call_1", "Result of knowledge_search")], fixture.Provider.FunctionResults);
        // Only the response that called the function is followed by a new one.
        Assert.Equal(1, fixture.Provider.ResponsesStarted);
        var started = Assert.Single(events, item => item.Type == AgentVoiceChatEventType.ToolStarted);
        Assert.Equal(OntologyFunctionApiNames.KnowledgeSearch, started.Text);
        Assert.Equal(["What is the return policy?", "You can return items within 30 days."],
            fixture.Saved!.Messages.Select(message => message.Content));
    }

    [Fact]
    public async Task Functions_not_offered_to_the_conversation_are_refused_and_long_results_are_cut()
    {
        var fixture = new VoiceChatFixture([
            new(AiRealtimeVoiceEventType.SessionReady, ProviderConversationId: "sess_1"),
            new(AiRealtimeVoiceEventType.FunctionCall, ItemId: "call_1", FunctionName: "actions_propose", Text: "{}"),
            new(AiRealtimeVoiceEventType.FunctionCall, ItemId: "call_2", FunctionName: "knowledge_search", Text: "{}"),
            new(AiRealtimeVoiceEventType.ResponseFinished, ResponseStatus: AiRealtimeVoiceResponseStatus.Cancelled)
        ]);
        fixture.FunctionOutput = new string('x', AgentVoiceChatService.MaxFunctionOutputChars + 500);

        await fixture.RunAsync();

        Assert.Equal(["knowledge_search"], fixture.Invocations.Select(call => call.Name));
        Assert.Equal(["call_1", "call_2"], fixture.Provider.FunctionResults.Select(result => result.CallId));
        Assert.Contains("not available", fixture.Provider.FunctionResults[0].Output);
        Assert.Equal(AgentVoiceChatService.MaxFunctionOutputChars, fixture.Provider.FunctionResults[1].Output.Length);
        Assert.EndsWith("[result shortened]", fixture.Provider.FunctionResults[1].Output);
        // The person interrupted the response: their new words start the next one.
        Assert.Equal(0, fixture.Provider.ResponsesStarted);
    }

    [Fact]
    public async Task Events_before_the_session_is_ready_are_not_kept()
    {
        var fixture = new VoiceChatFixture([
            new(AiRealtimeVoiceEventType.UserTranscript, Text: "Too early"),
            new(AiRealtimeVoiceEventType.FunctionCall, ItemId: "call_1", FunctionName: "knowledge_search", Text: "{}"),
            new(AiRealtimeVoiceEventType.SessionReady)
        ]);

        var events = await fixture.RunAsync();

        Assert.Null(fixture.Saved);
        Assert.Empty(fixture.Invocations);
        var error = Assert.Single(events);
        Assert.Equal(AgentVoiceChatEventType.Error, error.Type);
    }

    [Fact]
    public void Voice_history_keeps_the_spoken_messages_in_order()
    {
        var messages = new List<AgentChatMessageEntity>
        {
            new() { Role = AgentChatMessageRole.Assistant, Content = "Hello", Sequence = 2 },
            new() { Role = AgentChatMessageRole.User, Content = "Hi", Sequence = 1 },
            new() { Role = AgentChatMessageRole.User, Kind = AgentChatMessageKind.Event, Content = "ignored", Sequence = 3 },
            new() { Role = AgentChatMessageRole.User, Content = "  ", Sequence = 4 },
            new() { Role = AgentChatMessageRole.User, Content = new string('y', 40_000), Sequence = 5 }
        };

        var history = AgentVoiceConversations.History(messages);

        Assert.Equal([AiConversationRole.User, AiConversationRole.Assistant, AiConversationRole.User],
            history.Select(message => message.Role));
        Assert.Equal(["Hi", "Hello"], history.Take(2).Select(message => message.Text));
        Assert.True(history[2].Text.Length <= 32_000);
        Assert.False(AgentVoiceConversations.IsVoiceOnly("conv_123"));
        Assert.False(AgentVoiceConversations.IsVoiceOnly(null));
    }

    [Fact]
    public async Task Deleting_a_voice_conversation_calls_no_provider()
    {
        var cleanup = new MicrosoftFoundryProviderResourceCleanupService(
            VoiceChatFixture.Stub<IAgentChatRuntime>((method, _) => throw new NotSupportedException(method.Name)),
            VoiceChatFixture.Stub<Lumora.AI.Platform.Abstractions.Providers.IFoundryFileSearchClient>(
                (method, _) => throw new NotSupportedException(method.Name)));

        Assert.True(await cleanup.DeleteConversationAsync(AgentVoiceConversations.Marker("sess_1"), default));
    }
}

/// <summary>An agent with the catalog's voice model, and fakes that record what reaches the provider.</summary>
internal sealed class VoiceChatFixture
{
    public Guid UserId { get; } = Guid.NewGuid();
    public AgentEntity Agent { get; }
    public List<AiModelDeploymentEntity> Models { get; } = [Model("voice-model")];
    public VoiceRuntime Runtime { get; }
    public VoiceProvider Provider { get; }
    public AgentVoiceChatService Service { get; }
    public AgentChatSessionEntity? Saved { get; private set; }
    public IReadOnlyCollection<string> SelectedFunctions { get; private set; } = [];
    public List<(string Name, string Arguments)> Invocations { get; } = [];
    public string? FunctionOutput { get; set; }

    public VoiceChatFixture(
        IReadOnlyList<AiRealtimeVoiceEvent> events,
        IUsageLimitService? limits = null,
        IAiFeatureUsageRecorder? recorder = null)
    {
        var agentId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        Agent = new AgentEntity
        {
            Id = agentId,
            TenantId = tenantId,
            Name = "Voice",
            Status = AgentStatus.Ready,
            OntologyFunctions =
            [
                Function(OntologyFunctionApiNames.KnowledgeSearch),
                Function(OntologyFunctionApiNames.ActionsPropose),
                Function(OntologyFunctionApiNames.FilesAnalyze)
            ]
        };
        Provider = new VoiceProvider(events);
        Runtime = new VoiceRuntime(Provider);
        Service = new AgentVoiceChatService(
            Stub<IAgentRepository>((method, args) => method.Name == nameof(IAgentRepository.GetByIdForTenantAsync)
                ? Task.FromResult((Guid)args![0]! == Agent.Id ? Agent : null)
                : throw new NotSupportedException(method.Name)),
            Stub<IAiModelDeploymentRepository>((method, args) =>
                method.Name == nameof(IAiModelDeploymentRepository.ListByTypeAsync) &&
                (AiModelType)args![0]! == AiModelType.RealtimeAudio
                    ? Task.FromResult<IReadOnlyList<AiModelDeploymentEntity>>(Models.ToArray())
                    : throw new NotSupportedException(method.Name)),
            Stub<IAgentChatSessionRepository>((method, args) =>
            {
                Assert.Equal(nameof(IAgentChatSessionRepository.AddAsync), method.Name);
                Saved = (AgentChatSessionEntity)args![0]!;
                return Task.CompletedTask;
            }),
            Stub<IUnitOfWork>((_, _) => Task.FromResult(1)),
            Runtime,
            Stub<IOntologyFunctionRegistry>((method, args) => method.Name switch
            {
                nameof(IOntologyFunctionRegistry.GetAvailableToolsAsync) => Tools((IReadOnlyCollection<string>)args![1]!),
                nameof(IOntologyFunctionRegistry.Describe) => new OntologyFunctionCallDescription(
                    ((string)args![0]!).Replace('_', '.'), "Search knowledge", ""),
                nameof(IOntologyFunctionRegistry.InvokeAsync) => Invoke((string)args![1]!, (string)args[2]!),
                _ => throw new NotSupportedException(method.Name)
            }),
            Stub<IAgentOntologyContextProvider>((_, _) => Task.FromResult<AgentOntologyContext?>(null)),
            new AiUsagePricing(new PricingSnapshot()),
            limits,
            recorder);
    }

    public Task<Lumora.Core.Application.Common.Result<IAgentVoiceChatSession>> StartAsync(string? language) =>
        Service.StartAsync(Agent.TenantId, UserId, Agent.Id, language, default);

    public async Task<List<AgentVoiceChatEvent>> RunAsync()
    {
        var start = await StartAsync("en");
        Assert.True(start.IsSuccess);
        await using var session = start.Value!;
        var events = new List<AgentVoiceChatEvent>();
        await foreach (var item in session.ReadEventsAsync(default)) events.Add(item);
        return events;
    }

    public static AiModelDeploymentEntity Model(string name) => new()
    {
        Id = Guid.NewGuid(),
        Type = AiModelType.RealtimeAudio,
        DeploymentName = name,
        IsEnabled = true,
        ReasoningEffort = AiReasoningEffort.Medium,
        InputUsdPerMillionTokens = 4m,
        OutputUsdPerMillionTokens = 16m,
        AudioInputUsdPerMillionTokens = 32m,
        AudioOutputUsdPerMillionTokens = 64m,
        CreatedAt = DateTime.UtcNow
    };

    private AgentOntologyFunctionEntity Function(string apiName) =>
        new() { AgentId = Agent?.Id ?? Guid.Empty, FunctionApiName = apiName };

    private Task<IReadOnlyList<OntologyFunctionTool>> Tools(IReadOnlyCollection<string> selected)
    {
        SelectedFunctions = selected.ToArray();
        return Task.FromResult<IReadOnlyList<OntologyFunctionTool>>(selected
            .Select(name => new OntologyFunctionTool(name.Replace('.', '_'), name, name, $"Runs {name}.",
                """{"type":"object","properties":{}}"""))
            .ToArray());
    }

    private Task<OntologyFunctionInvocation> Invoke(string name, string arguments)
    {
        Invocations.Add((name, arguments));
        return Task.FromResult(new OntologyFunctionInvocation(name.Replace('_', '.'), "",
            OntologyFunctionResult.Success(FunctionOutput ?? $"Result of {name}")));
    }

    public static T Stub<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var stub = DispatchProxy.Create<T, VoiceMethodStub>();
        ((VoiceMethodStub)(object)stub).Handler = handler;
        return stub;
    }

    private sealed class PricingSnapshot : IOptionsSnapshot<AiUsagePricingOptions>
    {
        public AiUsagePricingOptions Value { get; } = new();
        public AiUsagePricingOptions Get(string? name) => Value;
    }

    internal sealed class VoiceRuntime(IAiRealtimeVoiceSession session) : IAiRealtimeVoiceRuntime
    {
        public AiRealtimeVoiceSessionRequest? Request { get; private set; }
        public string? Failure { get; set; }

        public Task<AiResult<IAiRealtimeVoiceSession>> StartSessionAsync(AiRealtimeVoiceSessionRequest request,
            CancellationToken cancellationToken)
        {
            Request = request;
            return Task.FromResult(Failure is null
                ? AiResult<IAiRealtimeVoiceSession>.Success(session)
                : AiResult<IAiRealtimeVoiceSession>.Failure(Failure));
        }
    }

    internal sealed class VoiceProvider(IReadOnlyList<AiRealtimeVoiceEvent> events) : IAiRealtimeVoiceSession
    {
        public List<(string CallId, string Output)> FunctionResults { get; } = [];
        public int ResponsesStarted { get; private set; }

        public Task SendAudioAsync(ReadOnlyMemory<byte> pcm16Audio, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task CancelResponseAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task AddSystemInstructionsAsync(string instructions, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task SendFunctionResultAsync(string callId, string output, CancellationToken cancellationToken)
        {
            FunctionResults.Add((callId, output));
            return Task.CompletedTask;
        }

        public Task StartResponseAsync(CancellationToken cancellationToken)
        {
            ResponsesStarted++;
            return Task.CompletedTask;
        }

        public Task TruncateOutputAudioAsync(string itemId, int contentIndex, int audioEndMilliseconds,
            CancellationToken cancellationToken) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public async IAsyncEnumerable<AiRealtimeVoiceEvent> ReadEventsAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            foreach (var item in events)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return item;
                await Task.Yield();
            }
        }
    }
}

public class VoiceMethodStub : DispatchProxy
{
    public Func<MethodInfo, object?[]?, object?> Handler { get; set; } = null!;
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod!, args);
}
