using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.Features.Billing.Contracts;
using Lumora.Core.Application.Features.Billing.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Billing.Controllers;

[ApiController]
[Authorize]
[Route(ApiRoutes.BillingAdmin)]
public sealed class BillingAdminController(IBillingAdminService service, IBankTransferReceiptService receipts)
    : ControllerBase
{
    [HttpGet(ApiRoutes.BillingAdminBankTransferReceipts)]
    [Authorize(Policy = Permissions.Billing.Manage)]
    [EndpointSummary("List bank-transfer receipts from the bank feed, for reconciliation")]
    public async Task<ActionResult<BankTransferReceiptListResponse>> ListBankTransferReceipts(
        [FromQuery] BankTransferReceiptQuery query, CancellationToken cancellationToken)
    {
        var result = await receipts.ListAsync(query, cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : this.ToErrorResult<BankTransferReceiptListResponse>(result.Error!);
    }

    [HttpGet(ApiRoutes.BillingAdminSettings)]
    [Authorize(Policy = Permissions.Billing.Manage)]
    [EndpointSummary("Read plan prices and the trial offer with their version (scope=platform or the current tenant)")]
    public async Task<ActionResult<BillingSettingsResponse>> GetSettings([FromQuery] BillingSettingsScope scope,
        CancellationToken cancellationToken) =>
        Respond(await service.GetSettingsAsync(scope, cancellationToken));

    [HttpPut(ApiRoutes.BillingAdminSettings)]
    [Authorize(Policy = Permissions.Billing.Manage)]
    [EndpointSummary("Update plan prices and the trial offer for new subscriptions (scope=platform or the current tenant)")]
    public async Task<ActionResult<BillingSettingsResponse>> UpdateSettings([FromQuery] BillingSettingsScope scope,
        UpdateBillingSettingsRequest request, CancellationToken cancellationToken) =>
        Respond(await service.UpdateSettingsAsync(scope, request, cancellationToken));

    [HttpPost(ApiRoutes.BillingAdminTenantSettings)]
    [Authorize(Policy = Permissions.Billing.Manage)]
    [EndpointSummary("Give the current tenant its own billing settings, starting from the platform's")]
    public async Task<ActionResult<BillingSettingsResponse>> CustomizeTenantSettings(CancellationToken cancellationToken) =>
        Respond(await service.CustomizeTenantSettingsAsync(cancellationToken));

    [HttpDelete(ApiRoutes.BillingAdminTenantSettings)]
    [Authorize(Policy = Permissions.Billing.Manage)]
    [EndpointSummary("Remove the current tenant's own billing settings so it uses the platform's again")]
    public async Task<ActionResult<BillingSettingsResponse>> ResetTenantSettings(CancellationToken cancellationToken) =>
        Respond(await service.ResetTenantSettingsAsync(cancellationToken));

    [HttpGet(ApiRoutes.BillingAdminPromotions)]
    [Authorize(Policy = Permissions.Billing.Manage)]
    [EndpointSummary("List campaigns and coupons with their use counts (scope=platform or the current tenant)")]
    public async Task<ActionResult<IReadOnlyList<BillingPromotionResponse>>> ListPromotions(
        [FromQuery] BillingSettingsScope scope, [FromQuery] BillingPromotionKind? kind, CancellationToken cancellationToken) =>
        Respond(await service.ListPromotionsAsync(scope, kind, cancellationToken));

    [HttpPost(ApiRoutes.BillingAdminPromotions)]
    [Authorize(Policy = Permissions.Billing.Manage)]
    [EndpointSummary("Create a campaign or coupon (scope=platform or the current tenant)")]
    public async Task<ActionResult<BillingPromotionResponse>> CreatePromotion([FromQuery] BillingSettingsScope scope,
        CreateBillingPromotionRequest request, CancellationToken cancellationToken)
    {
        var result = await service.CreatePromotionAsync(scope, request, cancellationToken);
        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : this.ToErrorResult<BillingPromotionResponse>(result.Error!);
    }

    [HttpPut(ApiRoutes.BillingAdminPromotion)]
    [Authorize(Policy = Permissions.Billing.Manage)]
    [EndpointSummary("Update a promotion's name, plans, window, cap or active flag")]
    public async Task<ActionResult<BillingPromotionResponse>> UpdatePromotion(
        Guid promotionId, UpdateBillingPromotionRequest request, CancellationToken cancellationToken)
    {
        var result = await service.UpdatePromotionAsync(promotionId, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<BillingPromotionResponse>(result.Error!);
    }

    [HttpDelete(ApiRoutes.BillingAdminPromotion)]
    [Authorize(Policy = Permissions.Billing.Manage)]
    [EndpointSummary("Delete a promotion that was never used at checkout")]
    public async Task<IActionResult> DeletePromotion(
        Guid promotionId, [FromQuery] int version, CancellationToken cancellationToken)
    {
        var result = await service.DeletePromotionAsync(promotionId, version, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    private ActionResult<T> Respond<T>(Lumora.Core.Application.Common.Result<T> result) =>
        result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<T>(result.Error!);
}
