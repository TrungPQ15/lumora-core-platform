namespace Lumora.Core.Domain.Enums;

/// <summary>The plans a promotion discounts.</summary>
[Flags]
public enum BillingPromotionPlans
{
    None = 0,
    OneMonth = 1,
    SixMonths = 2,
    OneYear = 4,
    All = OneMonth | SixMonths | OneYear
}
