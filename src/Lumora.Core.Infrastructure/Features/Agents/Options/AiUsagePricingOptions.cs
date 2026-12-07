namespace Lumora.Core.Infrastructure.Features.Agents.Options;

public sealed class AiUsagePricingOptions
{
    public Dictionary<Guid, AiModelPriceOptions> Models { get; init; } = [];
}

public sealed class AiModelPriceOptions
{
    public string Version { get; init; } = string.Empty;
    public decimal? InputUsdPerMillionTokens { get; init; }
    public decimal? OutputUsdPerMillionTokens { get; init; }
}
