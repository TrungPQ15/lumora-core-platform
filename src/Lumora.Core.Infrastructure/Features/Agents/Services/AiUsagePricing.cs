using System.Globalization;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Features.Agents.Options;
using Microsoft.Extensions.Options;

namespace Lumora.Core.Infrastructure.Features.Agents.Services;

/// <summary>
/// Prices set on the deployment in the model catalog win; configured prices (by deployment id) remain the fallback
/// for deployments that have none.
/// </summary>
public sealed class AiUsagePricing(IOptionsSnapshot<AiUsagePricingOptions> options) : IAiUsagePricing
{
    public AiUsagePrice? GetPrice(AiModelDeploymentEntity deployment)
    {
        if (deployment is { InputUsdPerMillionTokens: decimal input, OutputUsdPerMillionTokens: decimal output })
            return new(CatalogVersion(input, deployment.CachedInputUsdPerMillionTokens, output, deployment.CacheWriteUsdPerMillionTokens),
                input, output, deployment.CachedInputUsdPerMillionTokens, deployment.CacheWriteUsdPerMillionTokens);
        return options.Value.Models.TryGetValue(deployment.Id, out var price)
            ? new(price.Version, price.InputUsdPerMillionTokens!.Value, price.OutputUsdPerMillionTokens!.Value)
            : null;
    }

    // The prices themselves identify the version, so usage keeps pointing at the prices it was estimated with.
    // A cache-write price is appended only when set, so versions of prices without one stay as they were.
    private static string CatalogVersion(decimal input, decimal? cached, decimal output, decimal? written) =>
        string.Create(CultureInfo.InvariantCulture, $"catalog:{input:0.########}/{cached?.ToString("0.########", CultureInfo.InvariantCulture) ?? "-"}/{output:0.########}") +
        (written is { } price ? string.Create(CultureInfo.InvariantCulture, $"/w{price:0.########}") : "");
}
