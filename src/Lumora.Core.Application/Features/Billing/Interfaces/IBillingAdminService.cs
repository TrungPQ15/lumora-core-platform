using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Billing.Contracts;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Billing.Interfaces;

/// <summary>
/// Administrative management of prices, the trial offer, campaigns and coupons: the platform's, or the current
/// tenant's own (see <see cref="BillingSettingsScope"/>).
/// </summary>
public interface IBillingAdminService
{
    Task<Result<BillingSettingsResponse>> GetSettingsAsync(BillingSettingsScope scope, CancellationToken cancellationToken);
    Task<Result<BillingSettingsResponse>> UpdateSettingsAsync(BillingSettingsScope scope, UpdateBillingSettingsRequest request,
        CancellationToken cancellationToken);
    /// <summary>Gives the current tenant its own settings, starting from the platform's values.</summary>
    Task<Result<BillingSettingsResponse>> CustomizeTenantSettingsAsync(CancellationToken cancellationToken);
    /// <summary>
    /// Removes the current tenant's own settings; it uses the platform's again. Its own promotions stay, unused until it
    /// customises its settings again.
    /// </summary>
    Task<Result<BillingSettingsResponse>> ResetTenantSettingsAsync(CancellationToken cancellationToken);
    Task<Result<IReadOnlyList<BillingPromotionResponse>>> ListPromotionsAsync(BillingSettingsScope scope,
        BillingPromotionKind? kind, CancellationToken cancellationToken);
    Task<Result<BillingPromotionResponse>> CreatePromotionAsync(BillingSettingsScope scope,
        CreateBillingPromotionRequest request, CancellationToken cancellationToken);
    Task<Result<BillingPromotionResponse>> UpdatePromotionAsync(Guid id, UpdateBillingPromotionRequest request,
        CancellationToken cancellationToken);
    Task<Result> DeletePromotionAsync(Guid id, int version, CancellationToken cancellationToken);
}
