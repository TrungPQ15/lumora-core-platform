namespace Lumora.Core.Application.Features.Agents.Interfaces;

/// <summary>A model-suggested conversation title and the tokens spent on it.</summary>
public sealed record SuggestedConversationTitle(string? Title, long? InputTokenCount, long? OutputTokenCount);

public interface IAgentChatTitleService
{
    /// <summary>Asks the model for a short title for a new conversation. Never throws; returns null when the call failed.</summary>
    Task<SuggestedConversationTitle?> SuggestAsync(string modelDeploymentName, string message, CancellationToken cancellationToken);
}
