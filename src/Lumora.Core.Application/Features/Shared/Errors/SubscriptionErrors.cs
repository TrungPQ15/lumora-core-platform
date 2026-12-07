using Lumora.Core.Application.Common;

namespace Lumora.Core.Application.Errors;

public static class SubscriptionErrors
{
    public static readonly AppError CheckoutNotConfigured = new(
        "BILLING_NOT_CONFIGURED", "Stripe test billing is not configured. Contact the administrator.", ErrorType.Conflict);
    public static readonly AppError CheckoutNotFound = new(
        "SUBSCRIPTION_CHECKOUT_NOT_FOUND", "Checkout session was not found.", ErrorType.NotFound);
    public static readonly AppError ExistingRecurringSubscription = new(
        "BILLING_SUBSCRIPTION_EXISTS", "Manage the existing subscription before starting another.", ErrorType.Conflict);
    public static readonly AppError CheckoutExpired = new(
        "BILLING_CHECKOUT_EXPIRED", "This checkout has expired. Start a new checkout.", ErrorType.Conflict);
    public static readonly AppError InvalidWebhook = new(
        "BILLING_INVALID_WEBHOOK", "The Stripe webhook signature or test event is invalid.", ErrorType.Validation);
    public static readonly AppError NoBillingAccount = new(
        "SUBSCRIPTION_NO_BILLING_ACCOUNT", "No Stripe subscription is available to manage.", ErrorType.NotFound);
    public static readonly AppError ProviderUnavailable = new(
        "BILLING_PROVIDER_UNAVAILABLE", "Stripe is unavailable right now. Try again shortly.", ErrorType.Failure);
    public static readonly AppError UserNotFound = new(
      "SUBSCRIPTION_USER_NOT_FOUND",
      "User was not found",
      ErrorType.NotFound);

    public static readonly AppError PaymentNotFound = new(
      "SUBSCRIPTION_PAYMENT_NOT_FOUND",
      "Payment was not found",
      ErrorType.NotFound);

    public static readonly AppError InvalidPlan = new(
      ErrorCode.INVALID_SUBSCRIPTION_PLAN,
      "The selected subscription plan is not supported.",
      ErrorType.Validation);

    public static readonly AppError InvalidPaymentCompletion = new(
      "SUBSCRIPTION_INVALID_PAYMENT_COMPLETION",
      "Payment completion status is required.",
      ErrorType.Validation);

    public static readonly AppError IdempotencyKeyRequired = new(
      ErrorCode.IDEMPOTENCY_KEY_REQUIRED,
      "Idempotency-Key header is required.",
      ErrorType.Validation);

    public static readonly AppError IdempotencyKeyTooLong = new(
      ErrorCode.IDEMPOTENCY_KEY_TOO_LONG,
      "Idempotency-Key is too long.",
      ErrorType.Validation);

    public static readonly AppError IdempotencyKeyReused = new(
      ErrorCode.IDEMPOTENCY_KEY_REUSED,
      "Idempotency-Key was already used with a different request.",
      ErrorType.Conflict);
}
