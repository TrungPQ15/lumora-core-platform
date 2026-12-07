using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.Features.Billing.Contracts;
using Lumora.Core.Application.Features.Billing.Interfaces;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Billing.Controllers;

/// <summary>Paid accounts, their payment history, and plans set by hand (platform admins only).</summary>
[ApiController]
[Authorize(Policy = Permissions.Billing.GrantSubscription)]
[Route(ApiRoutes.BillingAdmin)]
public sealed class SubscriberAdminController(ISubscriptionGrantService service) : ControllerBase
{
    [HttpGet(ApiRoutes.BillingAdminSubscribers)]
    [EndpointSummary("List accounts with paid access now or before")]
    public async Task<ActionResult<SubscriberListResponse>> List([FromQuery] SubscriberQuery query,
        CancellationToken cancellationToken)
    {
        var result = await service.ListAsync(query, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<SubscriberListResponse>(result.Error!);
    }

    [HttpGet(ApiRoutes.BillingAdminSubscriberPayments)]
    [EndpointSummary("List an account's payments and manual grants")]
    public async Task<ActionResult<IReadOnlyList<SubscriberPaymentResponse>>> Payments(Guid userId,
        CancellationToken cancellationToken)
    {
        var result = await service.ListPaymentsAsync(userId, cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : this.ToErrorResult<IReadOnlyList<SubscriberPaymentResponse>>(result.Error!);
    }

    [HttpPost(ApiRoutes.BillingAdminGrants)]
    [EndpointSummary("Set an account's plan by hand, with a reason")]
    public async Task<ActionResult<SubscriberResponse>> Grant(GrantSubscriptionRequest request,
        CancellationToken cancellationToken)
    {
        var result = await service.GrantAsync(request, HttpContext.TraceIdentifier, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<SubscriberResponse>(result.Error!);
    }
}
