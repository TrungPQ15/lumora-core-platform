namespace Lumora.Core.Domain.Enums;

/// <summary>
/// What an account can use. Free needs no subscription; Pro, Max and Ultra are paid for one billing period
/// (<see cref="SubscriptionPlan"/>) at a time and differ in their chat usage limits.
/// </summary>
public enum SubscriptionTier
{
    Free,
    Pro,
    Max,
    Ultra
}
