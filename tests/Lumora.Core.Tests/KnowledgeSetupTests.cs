using Lumora.Core.Infrastructure.Persistence;
using System.Reflection;
using System.Runtime.CompilerServices;
using Lumora.AI.Platform.Abstractions.Chat;
using Lumora.AI.Platform.Abstractions.Providers;
using Lumora.AI.Platform.Abstractions.Results;
using Lumora.AI.Platform.Foundry;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Commands;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Runtime;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Application.Features.Agents.Validators;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Features.Agents.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class KnowledgeSetupTests
{
    [Fact]
    public async Task Knowledge_store_provisioning_creates_vector_store_and_maps_project_metadata()
    {
        var agentId = Guid.NewGuid();
        using var cancellationSource = new CancellationTokenSource();
        var fileSearchClient = Stub<IFoundryFileSearchClient>((method, args) =>
        {
            Assert.Equal("CreateVectorStoreAsync", method.Name);
            Assert.Equal($"lumora-agent-{agentId:N}", args![0]);
            Assert.Equal(cancellationSource.Token, args[1]);
            return Task.FromResult(AiResult<string>.Success("vs-knowledge"));
        });
        var service = new MicrosoftFoundryKnowledgeStoreProvisioningService(fileSearchClient);

        var result = await service.ProvisionKnowledgeStoreAsync(new(
            agentId, AgentProviderNames.MicrosoftFoundry), cancellationSource.Token);

        Assert.True(result.IsSuccess);
        Assert.Equal(AgentProviderNames.MicrosoftFoundry, result.Value!.Provider);
        Assert.Equal("vs-knowledge", result.Value.ProviderVectorStoreId);
    }

    [Fact]
    public async Task Chat_without_knowledge_reaches_the_provider_and_persists_messages()
    {
        var agent = new AgentEntity { Id = Guid.NewGuid(), TenantId = Guid.NewGuid() };
        var deployment = new AiModelDeploymentEntity
        {
            Type = AiModelType.Chat,
            DeploymentName = "test-model"
        };
        agent.DeploymentModels.Add(new AgentDeploymentModelEntity
        {
            TenantId = agent.TenantId,
            AgentId = agent.Id,
            AiModelDeploymentId = deployment.Id,
            AiModelDeployment = deployment,
            IsDefault = true
        });
        var binding = new AgentProviderBindingEntity
        {
            ProviderAgentName = "agent",
            ProviderAgentVersion = "1",
            ProviderVectorStoreId = null
        };
        AgentChatSessionEntity? savedSession = null;
        // The JSON route runs the same model loop as streaming; a reply without tool calls is one model call.
        var provider = Stub<IAgentChatProviderService>((method, _) => method.Name switch
        {
            "StreamMessageAsync" => ProviderReply(),
            _ => throw new NotSupportedException(method.Name)
        });
        var runtimeOptions = Options.Create(new AgentRuntimeOptions());
        var functions = new OntologyFunctionRegistry([], runtimeOptions, NullLogger<OntologyFunctionRegistry>.Instance);
        var service = new AgentChatCommandService(
            Stub<IAgentRepository>((method, _) => method.Name switch
            {
                "GetByIdForTenantAsync" => Task.FromResult<AgentEntity?>(agent),
                _ => throw new NotSupportedException(method.Name)
            }),
            Stub<IAgentChatSessionRepository>((method, args) =>
            {
                if (method.Name == "AddUsageAsync") return Task.CompletedTask;
                Assert.Equal("AddAsync", method.Name);
                savedSession = Assert.IsType<AgentChatSessionEntity>(args![0]);
                return Task.CompletedTask;
            }),
            Stub<IAgentRunRepository>((method, _) => method.Name == "AddAsync"
                ? Task.CompletedTask
                : throw new NotSupportedException(method.Name)),
            new AgentRunLoop(provider, functions, runtimeOptions),
            functions,
            Stub<IUnitOfWork>((method, _) => method.Name switch
            {
                "SaveChangesAsync" => Task.FromResult(1),
                _ => throw new NotSupportedException(method.Name)
            }),
            new SendAgentChatMessageCommandValidator(),
            Stub<IAgentChatAttachmentService>((method, _) => method.Name == "PrepareAsync"
                ? Task.FromResult(Result<IReadOnlyList<PreparedChatAttachment>>.Success([]))
                : throw new NotSupportedException(method.Name)),
            Stub<IAiUsagePricing>((_, _) => null),
            Stub<IAgentChatTitleService>((_, _) => Task.FromResult<SuggestedConversationTitle?>(null)),
            Stub<IChatFileStagingService>((_, _) => Task.FromResult<IReadOnlyList<OntologyStagedFile>>([])),
            Stub<IAgentOntologyContextProvider>((_, _) => Task.FromResult<AgentOntologyContext?>(null)),
            Stub<Lumora.Core.Application.Features.Ontology.Actions.IOntologyActionService>((method, _) => throw new NotSupportedException(method.Name)),
            Stub<IChatGeneratedFileService>((_, _) => Task.FromResult<IReadOnlyList<AgentChatAttachmentEntity>>([])),
            NullLogger<AgentChatCommandService>.Instance);

        var result = await service.SendMessageAsync(
            new(agent.Id, agent.TenantId, Guid.NewGuid(), null, "hello"), default);

        Assert.True(result.IsSuccess);
        Assert.NotNull(savedSession);
        Assert.Equal(2, savedSession.Messages.Count);
        Assert.Null(binding.ProviderVectorStoreId);
    }

    [Theory]
    [InlineData(false, false, false, false, false)]
    [InlineData(true, false, false, false, false)]
    [InlineData(false, true, false, false, false)]
    [InlineData(false, false, true, false, false)]
    [InlineData(false, false, false, true, false)]
    [InlineData(false, false, false, false, true)]
    public async Task Knowledge_provisioning_preserves_and_configures_voice_agent_bindings(
        bool existingStore, bool providerFailure, bool missingBinding, bool voiceConfigured,
        bool preserveExistingVoice)
    {
        var events = new List<string>();
        var agent = KnowledgeAgent(AgentStatus.Draft);
        var binding = missingBinding ? null : new AgentProviderBindingEntity
        {
            AgentId = agent.Id,
            TenantId = agent.TenantId,
            Provider = AgentProviderNames.MicrosoftFoundry,
            ModelDeploymentName = "model",
            ProviderVectorStoreId = existingStore ? "vs-existing" : null,
            InteractionMode = preserveExistingVoice ? AgentInteractionMode.Voice : AgentInteractionMode.Text,
            ProviderAgentName = preserveExistingVoice ? "existing-voice" : null,
            ProviderAgentVersion = preserveExistingVoice ? "2" : null,
            IsActive = true,
            Status = AgentProviderBindingStatus.Ready
        };
        AgentProviderBindingEntity? added = null;
        var service = new AgentProviderBindingCommandService(
            Stub<IAgentRepository>((method, _) => method.Name switch
            {
                "GetByIdForTenantAsync" => Task.FromResult<AgentEntity?>(agent),
                "Update" => null,
                _ => throw new NotSupportedException(method.Name)
            }),
            Stub<IAgentProviderBindingRepository>((method, args) =>
            {
                events.Add(method.Name);
                switch (method.Name)
                {
                    case "GetActiveForUpdateAsync":
                        return Task.FromResult(binding);
                    case "AddAsync":
                        added = Assert.IsType<AgentProviderBindingEntity>(args![0]);
                        return Task.CompletedTask;
                    case "Update":
                        return null;
                    default:
                        throw new NotSupportedException(method.Name);
                }
            }),
            Stub<IAgentKnowledgeStoreProvisioningService>((method, args) =>
            {
                Assert.Equal("ProvisionKnowledgeStoreAsync", method.Name);
                var request = Assert.IsType<AgentKnowledgeStoreProvisioningRequest>(args![0]);
                Assert.Equal(agent.Id, request.AgentId);
                events.Add("CreateVectorStore");
                return Task.FromResult(providerFailure
                    ? Result<AgentKnowledgeStoreProvisioningResult>.Failure(AgentProviderProvisioningErrors.ProvisioningFailed)
                    : Result<AgentKnowledgeStoreProvisioningResult>.Success(new(
                        AgentProviderNames.MicrosoftFoundry, "vs-new")));
            }),
            Stub<IAuditLogWriter>((method, _) => method.Name == "WriteAsync"
                ? Task.CompletedTask
                : throw new NotSupportedException(method.Name)),
            Stub<IUnitOfWork>((method, _) =>
            {
                events.Add(method.Name);
                return method.Name switch
                {
                    "BeginTransactionAsync" => Task.FromResult<IUnitOfWorkTransaction>(new Transaction(events)),
                    "SaveChangesAsync" => Task.FromResult(1),
                    _ => throw new NotSupportedException(method.Name)
                };
            }),
            new ProvisionAgentCommandValidator());

        var result = await service.ProvisionAsync(
            new(agent.Id, agent.TenantId, EnableFileSearch: true,
                InteractionMode: voiceConfigured ? AgentInteractionMode.Voice : null,
                ProviderAgentName: voiceConfigured ? "lumora-voice" : null,
                ProviderAgentVersion: voiceConfigured ? "3" : null), default);

        var persisted = binding ?? added;
        Assert.Equal(!providerFailure, result.IsSuccess);
        Assert.Equal(existingStore ? 0 : 1, events.Count(item => item == "CreateVectorStore"));
        if (!existingStore)
            Assert.True(events.IndexOf("GetActiveForUpdateAsync") < events.IndexOf("CreateVectorStore"));
        if (providerFailure)
        {
            Assert.DoesNotContain("Commit", events);
            Assert.Null(added);
            Assert.Null(binding!.ProviderVectorStoreId);
            Assert.Equal(AgentStatus.Draft, agent.Status);
            return;
        }

        Assert.NotNull(persisted);
        Assert.Equal(existingStore ? "vs-existing" : "vs-new", persisted.ProviderVectorStoreId);
        Assert.Equal(voiceConfigured ? "lumora-voice" : preserveExistingVoice ? "existing-voice" : null,
            persisted.ProviderAgentName);
        Assert.Equal(voiceConfigured ? "3" : preserveExistingVoice ? "2" : null,
            persisted.ProviderAgentVersion);
        Assert.Equal(voiceConfigured || preserveExistingVoice ? AgentInteractionMode.Voice : AgentInteractionMode.Text,
            persisted.InteractionMode);
        Assert.Equal("model", persisted.ModelDeploymentName);
        Assert.Equal(AgentProviderBindingStatus.Ready, persisted.Status);
        Assert.Equal(AgentStatus.Ready, agent.Status);
        Assert.Contains("Commit", events);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Upload_sets_up_knowledge_before_storing_and_queueing(bool providerFailure)
    {
        var events = new List<string>();
        var agent = KnowledgeAgent(AgentStatus.Ready);
        var service = new AgentKnowledgeFileCommandService(
            Stub<IAgentRepository>((method, _) => method.Name switch
            {
                "GetByIdForTenantAsync" => Task.FromResult<AgentEntity?>(agent),
                _ => throw new NotSupportedException(method.Name)
            }),
            Stub<IAgentProviderBindingCommandService>((method, args) =>
            {
                Assert.Equal("ProvisionAsync", method.Name);
                var command = Assert.IsType<ProvisionAgentCommand>(args![0]);
                Assert.True(command.EnableFileSearch);
                Assert.Equal(agent.Id, command.AgentId);
                events.Add("Provision");
                return Task.FromResult(providerFailure
                    ? Result<AgentProviderBindingResponse>.Failure(AgentProviderProvisioningErrors.ProvisioningFailed)
                    : Result<AgentProviderBindingResponse>.Success(new(
                        Guid.NewGuid(), agent.Id, AgentProviderNames.MicrosoftFoundry, null, null, null, null,
                        null, null, "vs-new", "model", AgentRuntimeType.Prompt, AgentInteractionMode.Text,
                        AgentProviderBindingStatus.Ready, true)));
            }),
            Stub<ITenantUserRepository>((method, _) => method.Name switch
            {
                "IsActiveMemberAsync" => Task.FromResult(true),
                _ => throw new NotSupportedException(method.Name)
            }),
            Stub<IAgentKnowledgeFileRepository>((method, _) => method.Name switch
            {
                "AddAsync" => Task.CompletedTask,
                _ => throw new NotSupportedException(method.Name)
            }),
            Stub<IIngestionJobRepository>((method, _) => method.Name switch
            {
                "AddAsync" => Task.CompletedTask,
                _ => throw new NotSupportedException(method.Name)
            }),
            Stub<IQueueMessagePublisher>((method, _) =>
            {
                Assert.Equal("PublishAsync", method.Name);
                events.Add("Publish");
                return Task.CompletedTask;
            }),
            Stub<IUnitOfWork>((method, _) => method.Name switch
            {
                "SaveChangesAsync" => Task.FromResult(1),
                _ => throw new NotSupportedException(method.Name)
            }),
            new UploadAgentKnowledgeFileCommandValidator(),
            Stub<Lumora.Core.Application.Features.Files.IFileService>((method, _) =>
            {
                Assert.Equal("StoreAsync", method.Name);
                events.Add("Blob");
                return Task.FromResult(new FileEntity { TenantId = agent.TenantId, BlobContainer = "private", BlobName = "test", SizeBytes = 1 });
            }),
            Stub<IAgentChatAttachmentRepository>((method, _) => throw new NotSupportedException(method.Name)));
        using var content = new MemoryStream([1]);
        var result = await service.UploadAsync(new(
            agent.TenantId, agent.Id, Guid.NewGuid(), "test.txt", "text/plain", 1, content, null), default);

        Assert.Equal(!providerFailure, result.IsSuccess);
        Assert.Equal(providerFailure ? ["Provision"] : ["Provision", "Blob", "Publish"], events);
    }

    [Fact]
    public async Task Voice_chat_rejects_text_bindings_without_opening_a_provider_session()
    {
        var agent = KnowledgeAgent(AgentStatus.Ready);
        var runtime = new VoiceRuntimeStub(new VoiceSessionStub([]));
        var service = new AgentVoiceChatService(
            Stub<IAgentRepository>((method, _) => method.Name == "GetByIdForTenantAsync"
                ? Task.FromResult<AgentEntity?>(agent)
                : throw new NotSupportedException(method.Name)),
            Stub<IAgentProviderBindingRepository>((method, _) => method.Name == "GetActiveByAgentForTenantAsync"
                ? Task.FromResult<AgentProviderBindingEntity?>(new()
                {
                    TenantId = agent.TenantId,
                    AgentId = agent.Id,
                    Provider = AgentProviderNames.MicrosoftFoundry,
                    InteractionMode = AgentInteractionMode.Text,
                    Status = AgentProviderBindingStatus.Ready,
                    IsActive = true
                })
                : throw new NotSupportedException(method.Name)),
            Stub<IAgentChatSessionRepository>((method, _) => throw new NotSupportedException(method.Name)),
            Stub<IUnitOfWork>((method, _) => throw new NotSupportedException(method.Name)),
            runtime);

        var result = await service.StartAsync(agent.TenantId, Guid.NewGuid(), agent.Id, default);

        Assert.False(result.IsSuccess);
        Assert.Equal(AgentChatErrors.UnsupportedAgentMode, result.Error);
        Assert.Null(runtime.Request);
    }

    [Fact]
    public async Task Voice_chat_pins_agent_version_and_persists_only_completed_voice_transcripts()
    {
        var agent = KnowledgeAgent(AgentStatus.Ready);
        var providerSession = new VoiceSessionStub([
            new(AiRealtimeVoiceEventType.SessionReady,
                ProviderConversationId: "conversation-from-foundry"),
            new(AiRealtimeVoiceEventType.ConversationStarted,
                ProviderConversationId: "conversation-from-foundry"),
            new(AiRealtimeVoiceEventType.UserTranscript, Text: "Hi"),
            new(AiRealtimeVoiceEventType.AssistantTranscript, Text: "Hello"),
            new(AiRealtimeVoiceEventType.ResponseFinished,
                ResponseStatus: AiRealtimeVoiceResponseStatus.Completed),
            new(AiRealtimeVoiceEventType.AssistantTranscript, Text: "Unfinished"),
            new(AiRealtimeVoiceEventType.ResponseFinished,
                ResponseStatus: AiRealtimeVoiceResponseStatus.Incomplete)
        ]);
        var runtime = new VoiceRuntimeStub(providerSession);
        AgentChatSessionEntity? persistedSession = null;
        var sessionSaveCompleted = false;
        var voiceBinding = new AgentProviderBindingEntity
        {
            TenantId = agent.TenantId,
            AgentId = agent.Id,
            Provider = AgentProviderNames.MicrosoftFoundry,
            ProviderAgentName = "lumora-voice",
            ProviderAgentVersion = "7",
            InteractionMode = AgentInteractionMode.Voice,
            Status = AgentProviderBindingStatus.Ready,
            IsActive = true
        };
        var service = new AgentVoiceChatService(
            Stub<IAgentRepository>((method, _) => method.Name == "GetByIdForTenantAsync"
                ? Task.FromResult<AgentEntity?>(agent)
                : throw new NotSupportedException(method.Name)),
            Stub<IAgentProviderBindingRepository>((method, _) => method.Name == "GetActiveByAgentForTenantAsync"
                ? Task.FromResult<AgentProviderBindingEntity?>(voiceBinding)
                : throw new NotSupportedException(method.Name)),
            Stub<IAgentChatSessionRepository>((method, args) => method.Name == "AddAsync"
                ? SetSession(args!, session => persistedSession = session)
                : throw new NotSupportedException(method.Name)),
            Stub<IUnitOfWork>((method, _) =>
            {
                if (method.Name != "SaveChangesAsync")
                    throw new NotSupportedException(method.Name);
                sessionSaveCompleted = true;
                return Task.FromResult(1);
            }),
            runtime);

        var start = await service.StartAsync(agent.TenantId, Guid.NewGuid(), agent.Id, default);
        Assert.True(start.IsSuccess);
        await using var voiceSession = start.Value!;
        var receivedEvents = new List<AgentVoiceChatEvent>();
        await foreach (var item in voiceSession.ReadEventsAsync(default))
        {
            if (item.Type == AgentVoiceChatEventType.SessionReady)
                Assert.True(sessionSaveCompleted);
            receivedEvents.Add(item);
        }

        Assert.Equal("lumora-voice", runtime.Request!.VoiceAgentName);
        Assert.Equal("7", runtime.Request.VoiceAgentVersion);
        Assert.NotNull(persistedSession);
        Assert.Equal("conversation-from-foundry", persistedSession.ProviderConversationId);
        Assert.Equal(["Hi", "Hello"], persistedSession.Messages.Select(message => message.Content));
        Assert.Equal([AgentChatMessageRole.User, AgentChatMessageRole.Assistant],
            persistedSession.Messages.Select(message => message.Role));
        Assert.Equal(
            [AgentVoiceChatEventType.ConversationStarted, AgentVoiceChatEventType.SessionReady],
            receivedEvents.Take(2).Select(item => item.Type));
        Assert.Equal([AgentVoiceChatService.VoiceLimitsInstruction], providerSession.Instructions);
        Assert.Contains(receivedEvents, item => item.Type == AgentVoiceChatEventType.ConversationStarted &&
            item.SessionId == persistedSession.Id);
    }

    private static Task SetSession(object?[] args, Action<AgentChatSessionEntity> set)
    {
        set(Assert.IsType<AgentChatSessionEntity>(args[0]));
        return Task.CompletedTask;
    }

    private sealed class VoiceRuntimeStub(IAiRealtimeVoiceSession session) : IAiRealtimeVoiceRuntime
    {
        public AiRealtimeVoiceSessionRequest? Request { get; private set; }

        public Task<AiResult<IAiRealtimeVoiceSession>> StartSessionAsync(
            AiRealtimeVoiceSessionRequest request,
            CancellationToken cancellationToken)
        {
            Request = request;
            return Task.FromResult(AiResult<IAiRealtimeVoiceSession>.Success(session));
        }
    }

    private sealed class VoiceSessionStub(IReadOnlyList<AiRealtimeVoiceEvent> events) : IAiRealtimeVoiceSession
    {
        public Task SendAudioAsync(ReadOnlyMemory<byte> pcm16Audio, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task CancelResponseAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public List<string> Instructions { get; } = [];
        public Task AddSystemInstructionsAsync(string instructions, CancellationToken cancellationToken)
        {
            Instructions.Add(instructions);
            return Task.CompletedTask;
        }
        public Task StartResponseAsync(CancellationToken cancellationToken) => Task.CompletedTask;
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

    // Phase 11: an admin disabling the agent's default model must not block adding knowledge while another of
    // the agent's chat models is enabled; with no usable model the setup still fails.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Knowledge_setup_uses_another_enabled_model_when_the_default_is_disabled(bool otherEnabled)
    {
        var agent = KnowledgeAgent(AgentStatus.Draft);
        agent.DeploymentModels.Single().AiModelDeployment.IsEnabled = false;
        var other = new AiModelDeploymentEntity
        {
            Type = AiModelType.Chat,
            DeploymentName = "luna",
            IsEnabled = otherEnabled,
            IsVisibleToAdmins = true
        };
        agent.DeploymentModels.Add(new AgentDeploymentModelEntity
        {
            TenantId = agent.TenantId,
            AgentId = agent.Id,
            AiModelDeploymentId = other.Id,
            AiModelDeployment = other,
            IsDefault = false,
            IsEnabled = true
        });
        AgentProviderBindingEntity? added = null;
        var service = new AgentProviderBindingCommandService(
            Stub<IAgentRepository>((method, _) => method.Name switch
            {
                "GetByIdForTenantAsync" => Task.FromResult<AgentEntity?>(agent),
                "Update" => null,
                _ => throw new NotSupportedException(method.Name)
            }),
            Stub<IAgentProviderBindingRepository>((method, args) => method.Name switch
            {
                "GetActiveForUpdateAsync" => Task.FromResult<AgentProviderBindingEntity?>(null),
                "AddAsync" => Task.FromResult<AgentProviderBindingEntity?>(added = Assert.IsType<AgentProviderBindingEntity>(args![0])),
                "Update" => null,
                _ => throw new NotSupportedException(method.Name)
            }),
            Stub<IAgentKnowledgeStoreProvisioningService>((_, _) => Task.FromResult(
                Result<AgentKnowledgeStoreProvisioningResult>.Success(new(AgentProviderNames.MicrosoftFoundry, "vs-new")))),
            Stub<IAuditLogWriter>((_, _) => Task.CompletedTask),
            Stub<IUnitOfWork>((method, _) => method.Name switch
            {
                "BeginTransactionAsync" => Task.FromResult<IUnitOfWorkTransaction>(new Transaction([])),
                "SaveChangesAsync" => Task.FromResult(1),
                _ => throw new NotSupportedException(method.Name)
            }),
            new ProvisionAgentCommandValidator());

        var result = await service.ProvisionAsync(new(agent.Id, agent.TenantId, EnableFileSearch: true), default);

        if (!otherEnabled)
        {
            Assert.Equal(AgentErrors.ModelDeploymentDisabled, result.Error);
            return;
        }
        Assert.True(result.IsSuccess);
        Assert.Equal("luna", added!.ModelDeploymentName);
        Assert.Equal("vs-new", added.ProviderVectorStoreId);
    }

    private static AgentEntity KnowledgeAgent(AgentStatus status)
    {
        var agent = new AgentEntity
        {
            Id = Guid.NewGuid(),
            TenantId = Guid.NewGuid(),
            Name = "Test",
            Instructions = "Instructions",
            Status = status
        };
        var deployment = new AiModelDeploymentEntity
        {
            Type = AiModelType.Chat,
            DeploymentName = "model",
            IsEnabled = true,
            IsVisibleToAdmins = true
        };
        agent.DeploymentModels.Add(new AgentDeploymentModelEntity
        {
            TenantId = agent.TenantId,
            AgentId = agent.Id,
            AiModelDeploymentId = deployment.Id,
            AiModelDeployment = deployment,
            IsDefault = true,
            IsEnabled = true
        });
        return agent;
    }

    private static T Stub<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var stub = DispatchProxy.Create<T, MethodStub>();
        ((MethodStub)(object)stub).Handler = handler;
        return stub;
    }

    public class MethodStub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler { get; set; } =
            (_, _) => throw new InvalidOperationException("No test handler configured.");

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            Handler(targetMethod ?? throw new InvalidOperationException("No method supplied."), args);
    }

    private sealed class Transaction(List<string> events) : IUnitOfWorkTransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken = default)
        {
            events.Add("Commit");
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static async IAsyncEnumerable<AgentChatProviderStreamEvent> ProviderReply()
    {
        await Task.Yield();
        yield return new(ProviderConversationId: "conversation", IsStarted: true);
        yield return new(Text: "response", ProviderConversationId: "conversation");
        yield return new(ProviderConversationId: "conversation", IsCompleted: true);
    }
}
