using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;

namespace Lumora.Core.Application.Features.Billing.Errors;

public static class SubscriptionTierErrors
{
    public const string UsageLimitReachedCode = "USAGE_LIMIT_REACHED";

    public static readonly AppError CardPaymentsDisabled = new(
        "BILLING_CARD_DISABLED", "Card payments are turned off in this workspace. Choose another way to pay.",
        ErrorType.Conflict);
    public static readonly AppError InvalidTier = new(
        ErrorCode.INVALID_SUBSCRIPTION_PLAN, "Choose Pro, Max or Ultra.", ErrorType.Validation);
    public static readonly AppError NoActiveSubscription = new(
        "BILLING_NO_ACTIVE_PLAN", "There is no paid plan to change. Choose a plan instead.", ErrorType.Conflict);
    public static readonly AppError NoChange = new(
        "BILLING_PLAN_UNCHANGED", "This is already your plan.", ErrorType.Validation);
    public static readonly AppError PeriodChangeNotSupported = new(
        "BILLING_PERIOD_CHANGE_UNSUPPORTED",
        "A lower plan keeps your billing period. To pay for a shorter period, cancel and subscribe again when this one ends.",
        ErrorType.Conflict);
    public static readonly AppError ChangeNeedsTransfer = new(
        "BILLING_CHANGE_NEEDS_TRANSFER", "This plan was paid by bank transfer. Pay the upgrade by bank transfer.",
        ErrorType.Conflict);
    public static readonly AppError ChangePaymentFailed = new(
        "BILLING_CHANGE_PAYMENT_FAILED", "The card was not charged, so your plan was not changed. Update the card and try again.",
        ErrorType.Conflict);
    public static readonly AppError GrantBlockedByStripe = new(
        "BILLING_GRANT_STRIPE_ACTIVE",
        "This account pays through a live Stripe subscription. Cancel it in Stripe before setting the plan by hand.",
        ErrorType.Conflict);
    public static readonly AppError GrantAccessDenied = new(
        "SUBSCRIPTION_TIER_GRANT_ACCESS_DENIED", "You do not have permission to set plans by hand.", ErrorType.Forbidden);
    public static readonly AppError GrantNotMember = new(
        "BILLING_GRANT_NOT_MEMBER", "This account is not a member of the current tenant, so it has no plan here.",
        ErrorType.Validation);
    public static readonly AppError UsageLimitReached = new(
        UsageLimitReachedCode, "You have reached your chat limit. It resets soon, or upgrade for more.",
        ErrorType.TooManyRequests);
}
