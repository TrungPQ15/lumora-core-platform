using Lumora.Core.Application.Common;
using FluentValidation;
using Lumora.Core.Application.Constants;
using Lumora.Core.Application.Features.Billing.Contracts;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Features.Billing;

namespace Lumora.Core.Application.Features.Billing.Validators;

public sealed class UpdateBillingSettingsValidator : AbstractValidator<UpdateBillingSettingsRequest>
{
    public UpdateBillingSettingsValidator()
    {
        RuleFor(value => value.Plans).NotNull()
            .Must(plans => plans is not null && plans.Count == 3 &&
                plans.Select(plan => plan.Plan).Distinct().Count() == 3 &&
                plans.All(plan => SubscriptionPlans.IsSupported(plan.Plan)))
            .WithMessage("Provide each of the three plans exactly once.")
            .WithErrorCode("BILLING_PLANS_INCOMPLETE")
            .Must(plans => plans is null || plans.Any(plan => plan.IsEnabled))
            .WithMessage("Keep at least one plan enabled.")
            .WithErrorCode("BILLING_PLAN_ONE_ENABLED");
        RuleFor(value => value.Tiers).NotNull()
            .Must(tiers => tiers is not null && tiers.Count == 3 &&
                tiers.Select(tier => tier.Tier).Distinct().Count() == 3 &&
                tiers.All(tier => BillingPricingRules.IsPaid(tier.Tier)))
            .WithMessage("Provide Pro, Max and Ultra exactly once.")
            .WithErrorCode("BILLING_TIERS_INCOMPLETE")
            .Must(tiers => tiers is null || tiers.Any(tier => tier.IsEnabled))
            .WithMessage("Keep at least one paid plan on sale.")
            .WithErrorCode("BILLING_TIER_ONE_ON_SALE");
        RuleForEach(value => value.Tiers).ChildRules(tier => tier.RuleFor(value => value.MonthlyPrice)
            .Must(BillingPricingRules.IsValidPrice)
            .WithMessage($"Monthly prices must be between {BillingPricingRules.MinimumPrice} and " +
                $"{BillingPricingRules.MaximumPrice} USD with at most two decimals.")
            .WithErrorCode("BILLING_MONTHLY_PRICE_INVALID")
            .WithValues(("min", BillingPricingRules.MinimumPrice), ("max", BillingPricingRules.MaximumPrice)));
        RuleFor(value => value.SixMonthsDiscountPercent)
            .InclusiveBetween(0, BillingPricingRules.MaximumPeriodDiscountPercent);
        RuleFor(value => value.OneYearDiscountPercent)
            .InclusiveBetween(0, BillingPricingRules.MaximumPeriodDiscountPercent);
        RuleFor(value => value).Must(PeriodPricesFit)
            .WithMessage($"Every price for 6 or 12 months must stay at or below {BillingPricingRules.MaximumPrice} USD.")
            .WithErrorCode("BILLING_LONG_PRICE_TOO_HIGH")
            .WithValues(("max", BillingPricingRules.MaximumPrice))
            .When(value => value.Tiers is { Count: 3 });
        RuleFor(value => value.Limits).NotNull().WithMessage("Provide the usage limits.")
            .WithErrorCode("BILLING_LIMITS_REQUIRED");
        RuleFor(value => value.Limits!).ChildRules(limits =>
        {
            limits.RuleFor(value => value.SessionWindowHours).InclusiveBetween(
                BillingPricingRules.MinimumSessionWindowHours, BillingPricingRules.MaximumSessionWindowHours);
            limits.RuleFor(value => value.ProSessionBudgetUsd).Must(IsValidBudget)
                .WithMessage(BudgetMessage)
            .WithErrorCode("BILLING_BUDGET_INVALID");
            limits.RuleFor(value => value.ProWeeklyBudgetUsd).Must(IsValidBudget)
                .WithMessage(BudgetMessage)
            .WithErrorCode("BILLING_BUDGET_INVALID");
            limits.RuleFor(value => value.ProWeeklyBudgetUsd)
                .Must((value, weekly) => weekly >= value.ProSessionBudgetUsd)
                .WithMessage("The weekly allowance must be at least the session allowance.")
            .WithErrorCode("BILLING_WEEKLY_BELOW_SESSION");
            limits.RuleFor(value => value.Allowances).NotNull()
                .Must(HasEachTierOnce)
                .WithMessage("Provide the multipliers of Free, Max and Ultra exactly once; Pro, when sent, stays 1.")
            .WithErrorCode("BILLING_MULTIPLIERS_INCOMPLETE");
            limits.RuleForEach(value => value.Allowances).ChildRules(allowance =>
            {
                allowance.RuleFor(value => value.SessionMultiplier).Must(IsValidMultiplier)
                    .WithMessage(MultiplierMessage)
            .WithErrorCode("BILLING_MULTIPLIER_INVALID")
            .WithValues(("min", BillingPricingRules.MinimumMultiplier), ("max", BillingPricingRules.MaximumMultiplier));
                allowance.RuleFor(value => value.WeeklyMultiplier).Must(IsValidMultiplier)
                    .WithMessage(MultiplierMessage)
            .WithErrorCode("BILLING_MULTIPLIER_INVALID")
            .WithValues(("min", BillingPricingRules.MinimumMultiplier), ("max", BillingPricingRules.MaximumMultiplier));
            }).When(value => value.Allowances is not null);
        }).When(value => value.Limits is not null);
        RuleFor(value => value.Tax).NotNull().WithMessage("Provide the tax settings.")
            .WithErrorCode("BILLING_TAX_REQUIRED");
        RuleFor(value => value.Tax!.TransferVatPercent)
            .Must(percent => percent >= 0 && percent <= BillingPricingRules.MaximumTransferVatPercent &&
                decimal.Round(percent, 2) == percent)
            .WithMessage($"VAT must be between 0 and {BillingPricingRules.MaximumTransferVatPercent}%.")
            .WithErrorCode("BILLING_VAT_INVALID")
            .WithValues(("max", BillingPricingRules.MaximumTransferVatPercent))
            .When(value => value.Tax is not null);
        RuleFor(value => value.TrialDays)
            .InclusiveBetween(BillingPricingRules.MinimumTrialDays, BillingPricingRules.MaximumTrialDays);
        RuleFor(value => value.Version).InclusiveBetween(1, int.MaxValue - 1);
        RuleFor(value => value.VndPerUsd)
            .Must(rate => rate is null || BillingPricingRules.IsValidVndPerUsd(rate.Value))
            .WithMessage($"The VND rate must be between {BillingPricingRules.MinimumVndPerUsd} and " +
                $"{BillingPricingRules.MaximumVndPerUsd} with at most two decimals.")
            .WithErrorCode("BILLING_VND_RATE_INVALID")
            .WithValues(("min", BillingPricingRules.MinimumVndPerUsd), ("max", BillingPricingRules.MaximumVndPerUsd));
    }

    private static readonly string MultiplierMessage =
        $"Multipliers must be between {BillingPricingRules.MinimumMultiplier} and " +
        $"{BillingPricingRules.MaximumMultiplier} with at most two decimals.";

    private static bool IsValidMultiplier(decimal value) =>
        value >= BillingPricingRules.MinimumMultiplier && value <= BillingPricingRules.MaximumMultiplier &&
        decimal.Round(value, 2) == value;

    /// <summary>Free, Max and Ultra once each; Pro is the base, so it may be sent only as 1 × 1.</summary>
    private static bool HasEachTierOnce(IReadOnlyList<BillingTierAllowance>? allowances) =>
        allowances is not null &&
        allowances.Select(value => value.Tier).Distinct().Count() == allowances.Count &&
        new[] { SubscriptionTier.Free, SubscriptionTier.Max, SubscriptionTier.Ultra }
            .All(tier => allowances.Any(value => value.Tier == tier)) &&
        allowances.All(value => value.Tier != SubscriptionTier.Pro ||
            value is { SessionMultiplier: 1m, WeeklyMultiplier: 1m }) &&
        allowances.All(value => Enum.IsDefined(value.Tier));

    private const string BudgetMessage = "Allowances must be between 0.01 and 10000 USD with at most four decimals.";

    private static bool IsValidBudget(decimal value) =>
        value >= BillingPricingRules.MinimumBudgetUsd && value <= BillingPricingRules.MaximumBudgetUsd &&
        decimal.Round(value, 4) == value;

    private static bool PeriodPricesFit(UpdateBillingSettingsRequest request) =>
        request.Tiers!.All(tier => Enum.GetValues<SubscriptionPlan>().All(plan =>
            BillingPricingRules.PeriodPrice(tier.MonthlyPrice, plan, plan switch
            {
                SubscriptionPlan.SixMonths => request.SixMonthsDiscountPercent,
                SubscriptionPlan.OneYear => request.OneYearDiscountPercent,
                _ => 0
            }) is var price && price >= BillingPricingRules.MinimumPrice && price <= BillingPricingRules.MaximumPrice));
}

public sealed class CreateBillingPromotionValidator : AbstractValidator<CreateBillingPromotionRequest>
{
    public CreateBillingPromotionValidator()
    {
        RuleFor(value => value.Kind).IsInEnum();
        RuleFor(value => value.Name).NotEmpty().MaximumLength(BillingPricingRules.MaximumNameLength)
            .Must(value => value is null || !value.Contains('\0'));
        RuleFor(value => value.DiscountPercent).InclusiveBetween(
            BillingPricingRules.MinimumDiscountPercent, BillingPricingRules.MaximumDiscountPercent);
        RuleFor(value => value.Plans).Must(BillingPromotionRules.HasPlans)
            .WithMessage("Choose at least one plan.")
            .WithErrorCode("BILLING_PROMOTION_PLANS_REQUIRED");
        RuleFor(value => value.EndsAt).Must((request, end) => end is null || end > request.StartsAt)
            .WithMessage("The end must be after the start.")
            .WithErrorCode("BILLING_PROMOTION_END_BEFORE_START");
        RuleFor(value => value.EndsAt).NotNull().When(value => value.Kind == BillingPromotionKind.Campaign)
            .WithMessage("A campaign needs an end date.")
            .WithErrorCode("BILLING_CAMPAIGN_END_REQUIRED");
        RuleFor(value => value.Code).Must(code => BillingPricingRules.IsValidCode(
                code is null ? null : BillingPricingRules.NormalizeCode(code)))
            .When(value => value.Kind == BillingPromotionKind.Coupon)
            .WithMessage("Coupon codes use 3–32 letters, digits, '-' or '_' and start with a letter or digit.")
            .WithErrorCode("BILLING_COUPON_CODE_INVALID");
        RuleFor(value => value.Code).Empty().When(value => value.Kind == BillingPromotionKind.Campaign)
            .WithMessage("Campaigns apply automatically and have no code.")
            .WithErrorCode("BILLING_CAMPAIGN_NO_CODE");
        RuleFor(value => value.MaxRedemptions)
            .InclusiveBetween(1, BillingPricingRules.MaximumRedemptions).When(value => value.MaxRedemptions is not null);
    }
}

public sealed class UpdateBillingPromotionValidator : AbstractValidator<UpdateBillingPromotionRequest>
{
    public UpdateBillingPromotionValidator()
    {
        RuleFor(value => value.Name).NotEmpty().MaximumLength(BillingPricingRules.MaximumNameLength)
            .Must(value => value is null || !value.Contains('\0'));
        RuleFor(value => value.Plans).Must(BillingPromotionRules.HasPlans)
            .WithMessage("Choose at least one plan.")
            .WithErrorCode("BILLING_PROMOTION_PLANS_REQUIRED");
        RuleFor(value => value.EndsAt).Must((request, end) => end is null || end > request.StartsAt)
            .WithMessage("The end must be after the start.")
            .WithErrorCode("BILLING_PROMOTION_END_BEFORE_START");
        RuleFor(value => value.MaxRedemptions)
            .InclusiveBetween(1, BillingPricingRules.MaximumRedemptions).When(value => value.MaxRedemptions is not null);
        RuleFor(value => value.Version).InclusiveBetween(1, int.MaxValue - 1);
    }
}

internal static class BillingPromotionRules
{
    public static bool HasPlans(IReadOnlyList<SubscriptionPlan>? plans) =>
        plans is { Count: > 0 } && plans.All(SubscriptionPlans.IsSupported);

    public static BillingPromotionPlans ToFlags(IReadOnlyList<SubscriptionPlan> plans) =>
        plans.Aggregate(BillingPromotionPlans.None, (flags, plan) => flags | plan switch
        {
            SubscriptionPlan.OneMonth => BillingPromotionPlans.OneMonth,
            SubscriptionPlan.SixMonths => BillingPromotionPlans.SixMonths,
            SubscriptionPlan.OneYear => BillingPromotionPlans.OneYear,
            _ => BillingPromotionPlans.None
        });

    public static IReadOnlyList<SubscriptionPlan> FromFlags(BillingPromotionPlans flags) =>
        Enum.GetValues<SubscriptionPlan>().Where(plan => flags.Applies(plan)).ToArray();
}
