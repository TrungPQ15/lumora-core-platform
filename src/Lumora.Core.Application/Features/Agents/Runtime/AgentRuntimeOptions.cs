using System.ComponentModel.DataAnnotations;

namespace Lumora.Core.Application.Features.Agents.Runtime;

// Limits for one agent run (a user message and every model call and tool step it causes).
public sealed class AgentRuntimeOptions
{
    // Model calls per run, including the final answer.
    [Range(1, 20)]
    public int MaxModelCalls { get; set; } = 6;

    // P10-D1: the wait before retrying a model call that failed before the provider started it.
    public TimeSpan ModelRetryDelay { get; set; } = TimeSpan.FromSeconds(1);

    [Range(1, 300)]
    public int FunctionTimeoutSeconds { get; set; } = 30;

    // Characters of one function result returned to the model.
    [Range(1_000, 100_000)]
    public int MaxFunctionOutputChars { get; set; } = 12_000;

    [Range(1, 50)]
    public int KnowledgeSearchMaxResults { get; set; } = 8;

    public TimeSpan FunctionTimeout => TimeSpan.FromSeconds(FunctionTimeoutSeconds);
}
