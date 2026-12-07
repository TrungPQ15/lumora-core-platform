using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Billing.Contracts;
using Lumora.Core.Application.Features.Billing.Errors;
using Lumora.Core.Application.Features.Billing.Interfaces;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Billing.Services;

/// <summary>
/// Every tier, Free included, spends a model-cost allowance per session (opened by the first message after the
/// previous one ended) and per week (repeating every seven days from the account's first message). The allowance is
/// Pro's times the tier's multipliers. A message that starts within the allowance may finish past it.
/// See docs/billing-tiers-usage-limits-plan.md.
/// </summary>
public sealed class UsageLimitService(
    IBillingPriceResolver priceResolver,
    ISubscriptionRepository subscriptions,
    IUsageWindowRepository windows,
    TimeProvider timeProvider) : IUsageLimitService
{
    public static readonly TimeSpan Week = TimeSpan.FromDays(7);

    public async Task<Result> TryStartAsync(Guid userId, Guid? tenantId, CancellationToken cancellationToken)
    {
        if ((await GetAsync(userId, tenantId, cancellationToken)).LimitReached)
            return Result.Failure(SubscriptionTierErrors.UsageLimitReached);

        var settings = await priceResolver.GetSettingsAsync(tenantId, cancellationToken);
        await windows.OpenWindowsAsync(userId, timeProvider.GetUtcNow().UtcDateTime,
            TimeSpan.FromHours(settings.SessionWindowHours), cancellationToken);
        return Result.Success();
    }

    public async Task<UsageResponse> GetAsync(Guid userId, Guid? tenantId, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var settings = await priceResolver.GetSettingsAsync(tenantId, cancellationToken);
        // Paid access counts only in the tenant where it was bought.
        var subscription = tenantId is Guid tenant ? await subscriptions.GetAsync(userId, tenant, cancellationToken) : null;
        var tier = subscription?.TierAt(now) ?? SubscriptionTier.Free;
        var current = await windows.GetAsync(userId, cancellationToken);

        var session = new UsageWindowResponse(0, null);
        var sessionLength = TimeSpan.FromHours(settings.SessionWindowHours);
        if (current?.SessionStartedAt is DateTime started && started + sessionLength > now)
            session = new(Percent(await windows.SumCostSinceAsync(userId, started, cancellationToken),
                settings.SessionBudgetOf(tier)), started + sessionLength);
        var weekly = new UsageWindowResponse(0, null);
        if (current?.WeeklyAnchorAt is DateTime anchor)
        {
            var weekStart = WeekStart(anchor, now);
            weekly = new(Percent(await windows.SumCostSinceAsync(userId, weekStart, cancellationToken),
                settings.WeeklyBudgetOf(tier)), weekStart + Week);
        }

        DateTime? availableAt = weekly.UsedPercent >= 100 ? weekly.ResetsAt
            : session.UsedPercent >= 100 ? session.ResetsAt
            : null;
        return new(tier, availableAt is not null, availableAt, session, weekly);
    }

    /// <summary>The start of the current week of an account whose weeks repeat from <paramref name="anchor"/>.</summary>
    public static DateTime WeekStart(DateTime anchor, DateTime now) =>
        now <= anchor ? anchor : anchor + Week * Math.Floor((now - anchor) / Week);

    public static decimal Percent(decimal used, decimal budget) =>
        budget <= 0 ? 100m : decimal.Round(used / budget * 100m, 1, MidpointRounding.AwayFromZero);
}
