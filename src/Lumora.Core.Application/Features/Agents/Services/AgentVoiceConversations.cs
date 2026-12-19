using Lumora.AI.Platform.Abstractions.Chat;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Agents.Services;

/// <summary>
/// Conversations that began by voice (2026-12-19). A voice session keeps nothing at the provider, so its chat session
/// stores a marker instead of a provider conversation ID; the first text turn replaces it with a provider conversation
/// that starts with the voice transcript.
/// </summary>
public static class AgentVoiceConversations
{
    public const string Prefix = "voice:";

    /// <summary>How many of the latest transcript messages a text continuation starts with.</summary>
    public const int MaxHistoryMessages = 200;

    public static string Marker(string providerSessionId) => Prefix + providerSessionId;

    public static bool IsVoiceOnly(string? providerConversationId) =>
        providerConversationId?.StartsWith(Prefix, StringComparison.Ordinal) == true;

    /// <summary>The transcript as plain conversation turns, oldest first.</summary>
    public static IReadOnlyList<AiConversationMessage> History(IEnumerable<AgentChatMessageEntity> messages) =>
        messages
            .Where(message => message.Kind == AgentChatMessageKind.Message && !string.IsNullOrWhiteSpace(message.Content) &&
                              message.Role is AgentChatMessageRole.User or AgentChatMessageRole.Assistant)
            .OrderBy(message => message.Sequence)
            .TakeLast(MaxHistoryMessages)
            .Select(message => new AiConversationMessage(
                message.Role == AgentChatMessageRole.User ? AiConversationRole.User : AiConversationRole.Assistant,
                message.Content.Length <= 32_000 ? message.Content : message.Content[..32_000]))
            .ToArray();
}
