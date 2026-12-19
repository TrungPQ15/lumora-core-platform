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
    Error,
    /// <summary>The agent is looking something up; Text is the function's API name (for example knowledge.search).</summary>
    ToolStarted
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
    /// <summary>
    /// Starts a voice conversation with the agent itself: its instructions, knowledge and functions, spoken by the voice
    /// model of the model catalog. <paramref name="language"/> is the person's app language (vi, en, ja, ko or zh); null
    /// lets speech recognition detect it.
    /// </summary>
    Task<Result<IAgentVoiceChatSession>> StartAsync(
        Guid tenantId,
        Guid userId,
        Guid agentId,
        string? language,
        CancellationToken cancellationToken);

    /// <summary>Whether the agent can talk: a voice model is enabled and the agent needs no session inputs.</summary>
    Task<bool> IsAvailableAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken);
}

public sealed record AgentVoiceAvailabilityResponse(bool Available);

public interface IAgentVoiceChatSession : IAsyncDisposable
{
    Task SendAudioAsync(ReadOnlyMemory<byte> pcm16Audio, CancellationToken cancellationToken);
    IAsyncEnumerable<AgentVoiceChatEvent> ReadEventsAsync(CancellationToken cancellationToken);
    Task CancelResponseAsync(CancellationToken cancellationToken);
    Task TruncateOutputAudioAsync(string itemId, int contentIndex, int audioEndMilliseconds,
        CancellationToken cancellationToken);
}