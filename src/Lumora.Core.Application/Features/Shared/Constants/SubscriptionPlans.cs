namespace Lumora.Core.Application.Constants;

public static class SubscriptionPlans
{
    public const decimal OneMonthPrice = 50m;
    public const decimal SixMonthsPrice = 300m;
    public const decimal OneYearPrice = 600m;
    public const string Currency = "USD";

    public static bool IsSupported(Domain.Enums.SubscriptionPlan plan) =>
      plan is Domain.Enums.SubscriptionPlan.OneMonth
        or Domain.Enums.SubscriptionPlan.SixMonths
        or Domain.Enums.SubscriptionPlan.OneYear;

    public static decimal GetPrice(Domain.Enums.SubscriptionPlan plan) => plan switch
    {
        Domain.Enums.SubscriptionPlan.OneMonth => OneMonthPrice,
        Domain.Enums.SubscriptionPlan.SixMonths => SixMonthsPrice,
        Domain.Enums.SubscriptionPlan.OneYear => OneYearPrice,
        _ => throw new ArgumentOutOfRangeException(nameof(plan), plan, "Unsupported subscription plan.")
    };

    public static int GetDurationInMonths(Domain.Enums.SubscriptionPlan plan) => plan switch
    {
        Domain.Enums.SubscriptionPlan.OneMonth => 1,
        Domain.Enums.SubscriptionPlan.SixMonths => 6,
        Domain.Enums.SubscriptionPlan.OneYear => 12,
        _ => throw new ArgumentOutOfRangeException(nameof(plan), plan, "Unsupported subscription plan.")
    };
}
