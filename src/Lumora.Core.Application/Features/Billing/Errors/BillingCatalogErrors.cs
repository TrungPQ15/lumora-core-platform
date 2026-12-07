using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;

namespace Lumora.Core.Application.Features.Billing.Errors;

public static class BillingCatalogErrors
{
    public static readonly AppError AccessDenied = new(
        "BILLING_CATALOG_ACCESS_DENIED", "An active membership of the current workspace is required.", ErrorType.Forbidden);
    public static readonly AppError VersionConflict = new("BILLING_CATALOG_VERSION_CONFLICT",
        "The pricing changed; reload it and retry with its current version.", ErrorType.Conflict);
    public static readonly AppError PromotionNotFound = new(
        "BILLING_CATALOG_PROMOTION_NOT_FOUND", "The promotion was not found.", ErrorType.NotFound);
    public static readonly AppError CodeTaken = new(
        "BILLING_COUPON_CODE_TAKEN", "Another promotion already uses this code.", ErrorType.Conflict);
    public static readonly AppError PromotionInUse = new("BILLING_PROMOTION_IN_USE",
        "This promotion has been used at checkout; deactivate it instead of deleting it.", ErrorType.Conflict);
    public static readonly AppError PlanUnavailable = new(
        "BILLING_PLAN_UNAVAILABLE", "This plan is not offered right now.", ErrorType.Conflict);
    public static readonly AppError TenantSettingsNotCustomized = new("BILLING_TENANT_SETTINGS_MISSING",
        "This tenant uses the platform's billing settings. Customise them for this tenant first.", ErrorType.Conflict);
    public static readonly AppError CouponRejected = new(
        "BILLING_COUPON_REJECTED", "The coupon cannot be used for this plan. Check it or remove it.",
        ErrorType.Validation);
}
