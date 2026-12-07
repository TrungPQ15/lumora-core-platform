namespace Lumora.Core.Domain.Enums;

/// <summary>
/// How much a reasoning model thinks before it answers, sent with every request to the deployment. Which levels a
/// model accepts depends on the model; leaving it unset keeps the provider's default.
/// </summary>
public enum AiReasoningEffort
{
    None,
    Minimal,
    Low,
    Medium,
    High,
    XHigh
}
