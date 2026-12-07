using FluentValidation;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Constants;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Features.Billing.Contracts;
using Lumora.Core.Application.Features.Billing.Errors;
using Lumora.Core.Application.Features.Billing.Interfaces;
using Lumora.Core.Application.Features.Billing.Options;
using Lumora.Core.Application.Features.Billing.Validators;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Features.Billing;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Options;
using ValidationResult = FluentValidation.Results.ValidationResult;

namespace Lumora.Core.Application.Features.Billing.Services;

public sealed class BillingAdminService(
    IBillingCatalogRepository repository, ITenantMembershipService membership, ICurrentUser currentUser,
    IAdminActionAuditor auditor, IValidator<UpdateBillingSettingsRequest> settingsValidator,
    IValidator<CreateBillingPromotionRequest> createValidator,
    IValidator<UpdateBillingPromotionRequest> updateValidator, TimeProvider timeProvider,
    IOptions<BankTransferOptions>? bankTransferOptions = null,
    IStripeBillingProvider? stripe = null) : IBillingAdminService
{
    private bool BankTransferConfigured => bankTransferOptions?.Value.IsConfigured == true;
    private bool CardPaymentsConfigured => stripe?.Configuration.IsConfigured == true;

    public async Task<Result<BillingSettingsResponse>> GetSettingsAsync(BillingSettingsScope scope,
        CancellationToken cancellationToken)
    {
        if (!await CanAccessAsync(cancellationToken))
            return Result<BillingSettingsResponse>.Failure(BillingCatalogErrors.AccessDenied);
        var (settings, customized) = await ReadSettingsAsync(scope, cancellationToken);
        return Result<BillingSettingsResponse>.Success(ToResponse(settings, scope, customized));
    }

    public async Task<Result<BillingSettingsResponse>> CustomizeTenantSettingsAsync(CancellationToken cancellationToken)
    {
        if (!auditor.CanAudit || !await CanAccessAsync(cancellationToken))
            return Result<BillingSettingsResponse>.Failure(BillingCatalogErrors.AccessDenied);
        var tenantId = CurrentTenantId;
        if (await repository.GetTenantSettingsAsync(tenantId, cancellationToken) is { } existing)
            return Result<BillingSettingsResponse>.Success(ToResponse(existing, BillingSettingsScope.Tenant, true));

        var own = new TenantBillingSettingsEntity
        {
            TenantId = tenantId,
            UpdatedAt = timeProvider.GetUtcNow(),
            UpdatedByUserId = currentUser.UserId
        };
        own.CopyValuesFrom(await PlatformSettingsAsync(cancellationToken));
        await repository.AddTenantSettingsAsync(own, cancellationToken);
        await auditor.RecordAsync(AuditActions.TenantBillingSettingsCreated, AuditEntityTypes.BillingSettings, tenantId,
            new { TenantId = tenantId }, cancellationToken);
        return Result<BillingSettingsResponse>.Success(ToResponse(own, BillingSettingsScope.Tenant, true));
    }

    public async Task<Result<BillingSettingsResponse>> ResetTenantSettingsAsync(CancellationToken cancellationToken)
    {
        if (!auditor.CanAudit || !await CanAccessAsync(cancellationToken))
            return Result<BillingSettingsResponse>.Failure(BillingCatalogErrors.AccessDenied);
        var tenantId = CurrentTenantId;
        if (await repository.DeleteTenantSettingsAsync(tenantId, cancellationToken))
            await auditor.RecordAsync(AuditActions.TenantBillingSettingsRemoved, AuditEntityTypes.BillingSettings, tenantId,
                new { TenantId = tenantId }, cancellationToken);
        return Result<BillingSettingsResponse>.Success(
            ToResponse(await PlatformSettingsAsync(cancellationToken), BillingSettingsScope.Tenant, false));
    }

    public async Task<Result<BillingSettingsResponse>> UpdateSettingsAsync(BillingSettingsScope scope,
        UpdateBillingSettingsRequest request, CancellationToken cancellationToken)
    {
        if (!auditor.CanAudit || !await CanAccessAsync(cancellationToken))
            return Result<BillingSettingsResponse>.Failure(BillingCatalogErrors.AccessDenied);
        var validation = await settingsValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid) return Result<BillingSettingsResponse>.Failure(Invalid(validation));

        var (settings, customized) = await ReadSettingsAsync(scope, cancellationToken);
        // Changing the inherited values from a tenant would change every tenant: customise the tenant first.
        if (scope == BillingSettingsScope.Tenant && !customized)
            return Result<BillingSettingsResponse>.Failure(BillingCatalogErrors.TenantSettingsNotCustomized);
        if (settings.Version != request.Version)
            return Result<BillingSettingsResponse>.Failure(BillingCatalogErrors.VersionConflict);
        foreach (var plan in request.Plans!)
        {
            switch (plan.Plan)
            {
                case SubscriptionPlan.OneMonth:
                    settings.OneMonthEnabled = plan.IsEnabled;
                    break;
                case SubscriptionPlan.SixMonths:
                    settings.SixMonthsEnabled = plan.IsEnabled;
                    break;
                case SubscriptionPlan.OneYear:
                    settings.OneYearEnabled = plan.IsEnabled;
                    break;
            }
        }
        foreach (var tier in request.Tiers!)
        {
            switch (tier.Tier)
            {
                case SubscriptionTier.Pro:
                    settings.ProMonthlyPrice = tier.MonthlyPrice;
                    settings.ProEnabled = tier.IsEnabled;
                    break;
                case SubscriptionTier.Max:
                    settings.MaxMonthlyPrice = tier.MonthlyPrice;
                    settings.MaxEnabled = tier.IsEnabled;
                    break;
                case SubscriptionTier.Ultra:
                    settings.UltraMonthlyPrice = tier.MonthlyPrice;
                    settings.UltraEnabled = tier.IsEnabled;
                    break;
            }
        }
        settings.SixMonthsDiscountPercent = request.SixMonthsDiscountPercent;
        settings.OneYearDiscountPercent = request.OneYearDiscountPercent;
        settings.SyncLegacyPrices();
        var limits = request.Limits!;
        settings.SessionWindowHours = limits.SessionWindowHours;
        settings.ProSessionBudgetUsd = limits.ProSessionBudgetUsd;
        settings.ProWeeklyBudgetUsd = limits.ProWeeklyBudgetUsd;
        foreach (var allowance in limits.Allowances.Where(value => value.Tier != SubscriptionTier.Pro))
            settings.SetMultipliers(allowance.Tier, allowance.SessionMultiplier, allowance.WeeklyMultiplier);
        var tax = request.Tax!;
        settings.StripeTaxEnabled = tax.StripeTaxEnabled;
        settings.TransferVatEnabled = tax.TransferVatEnabled;
        settings.TransferVatPercent = tax.TransferVatPercent;
        settings.TrialEnabled = request.TrialEnabled;
        settings.TrialDays = request.TrialDays;
        settings.BankTransferEnabled = request.BankTransferEnabled;
        if (request.CardPaymentsEnabled is bool card)
            settings.CardPaymentsEnabled = card;
        if (request.VndPerUsd is decimal rate)
            settings.VndPerUsd = rate;
        settings.UpdatedAt = timeProvider.GetUtcNow();
        settings.UpdatedByUserId = currentUser.UserId;
        if (!await repository.TryUpdateSettingsAsync(settings, request.Version, cancellationToken))
            return Result<BillingSettingsResponse>.Failure(BillingCatalogErrors.VersionConflict);
        settings.Version = request.Version + 1;
        await auditor.RecordAsync(AuditActions.BillingSettingsUpdated, AuditEntityTypes.BillingSettings,
            settings.OwnerTenantId,
            new
            {
                TenantId = settings.OwnerTenantId,
                settings.ProMonthlyPrice,
                settings.MaxMonthlyPrice,
                settings.UltraMonthlyPrice,
                settings.ProEnabled,
                settings.MaxEnabled,
                settings.UltraEnabled,
                settings.SixMonthsDiscountPercent,
                settings.OneYearDiscountPercent,
                settings.OneMonthEnabled,
                settings.SixMonthsEnabled,
                settings.OneYearEnabled,
                settings.TrialEnabled,
                settings.TrialDays,
                settings.BankTransferEnabled,
                settings.CardPaymentsEnabled,
                settings.VndPerUsd,
                Limits = UsageLimitsOf(settings),
                Tax = TaxOf(settings),
                settings.Version
            }, cancellationToken);
        return Result<BillingSettingsResponse>.Success(ToResponse(settings, scope, customized));
    }

    public async Task<Result<IReadOnlyList<BillingPromotionResponse>>> ListPromotionsAsync(BillingSettingsScope scope,
        BillingPromotionKind? kind, CancellationToken cancellationToken)
    {
        if (!await CanAccessAsync(cancellationToken))
            return Result<IReadOnlyList<BillingPromotionResponse>>.Failure(BillingCatalogErrors.AccessDenied);
        var promotions = await repository.ListPromotionsAsync(OwnerOf(scope), kind, cancellationToken);
        var now = timeProvider.GetUtcNow();
        var uses = await repository.CountUsesAsync(promotions.Select(value => value.Id).ToList(), now,
            cancellationToken);
        return Result<IReadOnlyList<BillingPromotionResponse>>.Success(promotions
            .Select(value => ToResponse(value, uses.GetValueOrDefault(value.Id), now)).ToList());
    }

    public async Task<Result<BillingPromotionResponse>> CreatePromotionAsync(BillingSettingsScope scope,
        CreateBillingPromotionRequest request, CancellationToken cancellationToken)
    {
        if (!auditor.CanAudit || !await CanAccessAsync(cancellationToken))
            return Result<BillingPromotionResponse>.Failure(BillingCatalogErrors.AccessDenied);
        var validation = await createValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid) return Result<BillingPromotionResponse>.Failure(Invalid(validation));

        var code = request.Kind == BillingPromotionKind.Coupon
            ? BillingPricingRules.NormalizeCode(request.Code!)
            : null;
        if (code is not null && await repository.CodeExistsAsync(code, cancellationToken))
            return Result<BillingPromotionResponse>.Failure(BillingCatalogErrors.CodeTaken);

        var now = timeProvider.GetUtcNow();
        var promotion = new BillingPromotionEntity
        {
            Kind = request.Kind,
            TenantId = OwnerOf(scope),
            Name = request.Name.Trim(),
            Code = code,
            DiscountPercent = request.DiscountPercent,
            Plans = BillingPromotionRules.ToFlags(request.Plans!),
            StartsAt = request.StartsAt.ToUniversalTime(),
            EndsAt = request.EndsAt?.ToUniversalTime(),
            MaxRedemptions = request.MaxRedemptions,
            IsActive = request.IsActive,
            CreatedAt = now,
            CreatedByUserId = currentUser.UserId,
            UpdatedAt = now,
            UpdatedByUserId = currentUser.UserId
        };
        await repository.AddPromotionAsync(promotion, cancellationToken);
        await auditor.RecordAsync(AuditActions.BillingPromotionCreated, AuditEntityTypes.BillingPromotion,
            promotion.Id, Snapshot(promotion), cancellationToken);
        return Result<BillingPromotionResponse>.Success(ToResponse(promotion, 0, now));
    }

    public async Task<Result<BillingPromotionResponse>> UpdatePromotionAsync(Guid id,
        UpdateBillingPromotionRequest request, CancellationToken cancellationToken)
    {
        if (!auditor.CanAudit || !await CanAccessAsync(cancellationToken))
            return Result<BillingPromotionResponse>.Failure(BillingCatalogErrors.AccessDenied);
        var validation = await updateValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid) return Result<BillingPromotionResponse>.Failure(Invalid(validation));

        var promotion = await repository.GetPromotionAsync(id, cancellationToken);
        if (promotion is null) return Result<BillingPromotionResponse>.Failure(BillingCatalogErrors.PromotionNotFound);
        if (promotion.Version != request.Version)
            return Result<BillingPromotionResponse>.Failure(BillingCatalogErrors.VersionConflict);
        if (promotion.Kind == BillingPromotionKind.Campaign && request.EndsAt is null)
            return Result<BillingPromotionResponse>.Failure(Invalid("BILLING_CAMPAIGN_END_REQUIRED", "A campaign needs an end date."));

        var now = timeProvider.GetUtcNow();
        promotion.Name = request.Name.Trim();
        promotion.Plans = BillingPromotionRules.ToFlags(request.Plans!);
        promotion.StartsAt = request.StartsAt.ToUniversalTime();
        promotion.EndsAt = request.EndsAt?.ToUniversalTime();
        promotion.MaxRedemptions = request.MaxRedemptions;
        promotion.IsActive = request.IsActive;
        promotion.UpdatedAt = now;
        promotion.UpdatedByUserId = currentUser.UserId;
        if (!await repository.TryUpdatePromotionAsync(promotion, request.Version, cancellationToken))
            return Result<BillingPromotionResponse>.Failure(BillingCatalogErrors.VersionConflict);
        promotion.Version = request.Version + 1;
        await auditor.RecordAsync(AuditActions.BillingPromotionUpdated, AuditEntityTypes.BillingPromotion,
            promotion.Id, Snapshot(promotion), cancellationToken);
        var uses = await repository.CountUsesAsync([promotion.Id], now, cancellationToken);
        return Result<BillingPromotionResponse>.Success(
            ToResponse(promotion, uses.GetValueOrDefault(promotion.Id), now));
    }

    public async Task<Result> DeletePromotionAsync(Guid id, int version, CancellationToken cancellationToken)
    {
        if (!auditor.CanAudit || !await CanAccessAsync(cancellationToken))
            return Result.Failure(BillingCatalogErrors.AccessDenied);
        var promotion = await repository.GetPromotionAsync(id, cancellationToken);
        if (promotion is null) return Result.Failure(BillingCatalogErrors.PromotionNotFound);
        if (await repository.HasAnyRedemptionAsync(id, cancellationToken))
            return Result.Failure(BillingCatalogErrors.PromotionInUse);
        if (!await repository.TryDeletePromotionAsync(id, version, cancellationToken))
            return Result.Failure(await repository.HasAnyRedemptionAsync(id, cancellationToken)
                ? BillingCatalogErrors.PromotionInUse
                : BillingCatalogErrors.VersionConflict);
        await auditor.RecordAsync(AuditActions.BillingPromotionDeleted, AuditEntityTypes.BillingPromotion, id,
            Snapshot(promotion), cancellationToken);
        return Result.Success();
    }

    private async Task<bool> CanAccessAsync(CancellationToken cancellationToken) =>
        currentUser is { IsAuthenticated: true, UserId: Guid userId, TenantId: Guid tenantId } &&
        await membership.IsActiveMemberAsync(tenantId, userId, cancellationToken);

    private Guid CurrentTenantId => currentUser.TenantId!.Value;

    private Guid? OwnerOf(BillingSettingsScope scope) => scope == BillingSettingsScope.Tenant ? CurrentTenantId : null;

    /// <summary>The settings shown for <paramref name="scope"/>; in the tenant scope, the platform's while it has none.</summary>
    private async Task<(BillingCatalogSettings Settings, bool Customized)> ReadSettingsAsync(BillingSettingsScope scope,
        CancellationToken cancellationToken) =>
        scope == BillingSettingsScope.Tenant &&
        await repository.GetTenantSettingsAsync(CurrentTenantId, cancellationToken) is { } own
            ? (own, true)
            : (await PlatformSettingsAsync(cancellationToken), false);

    private async Task<BillingSettingsEntity> PlatformSettingsAsync(CancellationToken cancellationToken) =>
        await repository.GetPlatformSettingsAsync(cancellationToken) is { Version: > 0 } settings
            ? settings
            : throw new InvalidOperationException("The billing settings are missing.");

    private static AppError Invalid(ValidationResult validation) => ValidationErrors.From(validation);

    private static AppError Invalid(string message) => new(ErrorCode.VALIDATION_ERROR, message, ErrorType.Validation);

    private static AppError Invalid(string code, string message) => AppError.Validation(code, message);

    private static object Snapshot(BillingPromotionEntity value) => new
    {
        value.Kind,
        value.Name,
        value.Code,
        value.DiscountPercent,
        value.Plans,
        value.StartsAt,
        value.EndsAt,
        value.MaxRedemptions,
        value.IsActive,
        value.Version
    };

    private BillingSettingsResponse ToResponse(BillingCatalogSettings value, BillingSettingsScope scope, bool customized) => new(
        Enum.GetValues<SubscriptionPlan>().Select(plan => new BillingPlanSettingResponse(
            plan, SubscriptionPlans.GetDurationInMonths(plan), value.PriceOf(plan), value.IsEnabled(plan))).ToList(),
        value.TrialEnabled, value.TrialDays, SubscriptionPlans.Currency, value.Version, value.UpdatedAt,
        value.UpdatedByUserId, value.BankTransferEnabled, value.VndPerUsd, BankTransferConfigured,
        BillingPricingService.PaidTiers.Select(tier => new BillingTierSettingResponse(
            tier, value.MonthlyPriceOf(tier), value.IsEnabled(tier))).ToList(),
        value.SixMonthsDiscountPercent, value.OneYearDiscountPercent, UsageLimitsOf(value), TaxOf(value),
        Margins(value), scope, scope == BillingSettingsScope.Tenant ? CurrentTenantId : null, customized,
        value.CardPaymentsEnabled, CardPaymentsConfigured);

    private static BillingUsageLimitsSettings UsageLimitsOf(BillingCatalogSettings value) => new(
        value.SessionWindowHours, value.ProSessionBudgetUsd, value.ProWeeklyBudgetUsd,
        BillingPricingService.Allowances(value));

    private static BillingTaxSettings TaxOf(BillingCatalogSettings value) =>
        new(value.StripeTaxEnabled, value.TransferVatEnabled, value.TransferVatPercent);

    /// <summary>The highest model cost per month of each tier and period next to its revenue per month.</summary>
    public static IReadOnlyList<BillingMarginPreview> Margins(BillingCatalogSettings value) =>
        BillingPricingService.PaidTiers.SelectMany(tier => Enum.GetValues<SubscriptionPlan>().Select(plan =>
        {
            var months = BillingPricingRules.MonthsOf(plan);
            var revenue = decimal.Round(value.PriceOf(tier, plan) / months, 2, MidpointRounding.AwayFromZero);
            var cost = decimal.Round(value.WeeklyBudgetOf(tier) * BillingPricingRules.WeeksPerMonth, 2,
                MidpointRounding.AwayFromZero);
            var share = revenue > 0 ? decimal.Round(cost / revenue, 4, MidpointRounding.AwayFromZero) : 0m;
            return new BillingMarginPreview(tier, plan, revenue, cost, share);
        })).ToList();

    private static BillingPromotionResponse ToResponse(BillingPromotionEntity value, int uses, DateTimeOffset now)
    {
        var state = !value.IsActive ? BillingPromotionState.Inactive
            : value.EndsAt is { } end && now >= end ? BillingPromotionState.Ended
            : now < value.StartsAt ? BillingPromotionState.Scheduled
            : value.MaxRedemptions is int max && uses >= max ? BillingPromotionState.LimitReached
            : BillingPromotionState.Live;
        return new(value.Id, value.Kind, value.Name, value.Code, value.DiscountPercent,
            BillingPromotionRules.FromFlags(value.Plans), value.StartsAt, value.EndsAt, value.MaxRedemptions, uses,
            value.IsActive, state, value.Version, value.CreatedAt, value.UpdatedAt, value.TenantId);
    }
}
