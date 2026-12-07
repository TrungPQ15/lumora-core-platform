using Lumora.AI.Platform.Abstractions.Chat;
using Lumora.Core.Application.Common;

namespace Lumora.Core.Application.Features.Agents.Contracts;

public enum AgentVoiceChatEventType
{
    ConversationStarted,
    SessionReady,
    OutputAudioDelta,
    SpeechStarted,
    UserTranscript,
    AssistantTranscript,
    ResponseFinished,
    Error
}

public sealed record AgentVoiceChatEvent(
    AgentVoiceChatEventType Type,
    Guid? SessionId = null,
    ReadOnlyMemory<byte> Audio = default,
    string? Text = null,
    string? ItemId = null,
    int? ContentIndex = null,
    AiRealtimeVoiceResponseStatus? ResponseStatus = null,
    string? ErrorCode = null);

public interface IAgentVoiceChatService
{
    Task<Result<IAgentVoiceChatSession>> StartAsync(
        Guid tenantId,
        Guid userId,
        Guid agentId,
        CancellationToken cancellationToken);
}

public interface IAgentVoiceChatSession : IAsyncDisposable
{
    Task SendAudioAsync(ReadOnlyMemory<byte> pcm16Audio, CancellationToken cancellationToken);
    IAsyncEnumerable<AgentVoiceChatEvent> ReadEventsAsync(CancellationToken cancellationToken);
    Task CancelResponseAsync(CancellationToken cancellationToken);
    Task TruncateOutputAudioAsync(string itemId, int contentIndex, int audioEndMilliseconds,
        CancellationToken cancellationToken);
}