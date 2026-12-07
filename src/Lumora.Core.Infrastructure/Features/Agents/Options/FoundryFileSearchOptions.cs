using System.ComponentModel.DataAnnotations;

namespace Lumora.Core.Infrastructure.Features.Agents.Options;

public sealed class FoundryFileSearchOptions
{
    [Range(1, 60)]
    public int PollIntervalSeconds { get; set; } = 3;

    [Range(30, 3600)]
    public int PollTimeoutSeconds { get; set; } = 600;
}