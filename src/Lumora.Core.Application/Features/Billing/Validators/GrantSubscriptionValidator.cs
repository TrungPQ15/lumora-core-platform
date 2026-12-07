using Lumora.Core.Application.Common;
using FluentValidation;
using Lumora.Core.Application.Features.Billing.Contracts;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Billing.Validators;

public sealed class GrantSubscriptionValidator : AbstractValidator<GrantSubscriptionRequest>
{
    public const int MaximumReasonLength = 500;
    public const int MaximumYearsAhead = 5;

    public GrantSubscriptionValidator(TimeProvider timeProvider)
    {
        RuleFor(value => value).Must(value => value.UserId is not null || !string.IsNullOrWhiteSpace(value.Email))
            .WithMessage("Choose the account by user id or email.")
            .WithErrorCode("BILLING_GRANT_ACCOUNT_REQUIRED");
        RuleFor(value => value.Email).MaximumLength(254);
        RuleFor(value => value.Tier).IsInEnum();
        RuleFor(value => value.Plan).IsInEnum().When(value => value.Plan is not null);
        RuleFor(value => value.ExpiresAt).NotNull().When(value => value.Tier != SubscriptionTier.Free)
            .WithMessage("Choose the date the plan is paid until.")
            .WithErrorCode("BILLING_GRANT_EXPIRY_REQUIRED");
        RuleFor(value => value.ExpiresAt)
            .Must(date => date is null || (date.Value.ToUniversalTime() > timeProvider.GetUtcNow().UtcDateTime &&
                date.Value.ToUniversalTime() <= timeProvider.GetUtcNow().UtcDateTime.AddYears(MaximumYearsAhead)))
            .WithMessage($"The paid-until date must be in the future and within {MaximumYearsAhead} years.")
            .WithErrorCode("BILLING_GRANT_EXPIRY_INVALID")
            .WithValues(("years", MaximumYearsAhead))
            .When(value => value.Tier != SubscriptionTier.Free);
        RuleFor(value => value.AmountReceived)
            .Must(amount => amount is null || (amount >= 0 && amount <= 1_000_000_000m && decimal.Round(amount.Value, 2) == amount))
            .WithMessage("The amount received must be zero or more, with at most two decimals.")
            .WithErrorCode("BILLING_GRANT_AMOUNT_INVALID");
        RuleFor(value => value.Currency)
            .Must(currency => currency is null || currency.Trim().ToUpperInvariant() is "USD" or "VND")
            .WithMessage("Use USD or VND.")
            .WithErrorCode("BILLING_GRANT_CURRENCY_INVALID");
        RuleFor(value => value.Reason).NotEmpty().MinimumLength(3).MaximumLength(MaximumReasonLength)
            .Must(reason => reason is null || !reason.Contains('\0'))
            .WithMessage($"Write why the plan is set by hand (3–{MaximumReasonLength} characters).")
            .WithErrorCode("BILLING_GRANT_REASON_INVALID")
            .WithValues(("max", MaximumReasonLength));
    }
}
