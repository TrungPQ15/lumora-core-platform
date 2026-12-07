using Lumora.Core.Api.Constants;
using Lumora.Core.Application.Features.Billing.Contracts;
using Lumora.Core.Application.Features.Billing.Interfaces;
using Lumora.Core.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Lumora.Core.Api.Features.Billing.Controllers;

[ApiController]
[Route(ApiRoutes.PublicPricing)]
public sealed class PublicPricingController(IBillingPricingService pricing, ICurrentUser currentUser) : ControllerBase
{
    /// <summary>
    /// Plans, live campaigns and the trial offer for the marketing site. Coupons are never listed. With X-Tenant-Id, the
    /// prices in force in that tenant (its own, otherwise the platform's).
    /// </summary>
    [AllowAnonymous]
    [HttpGet]
    [EnableRateLimiting(RateLimitPolicies.PublicPricing)]
    [ResponseCache(Duration = 300, Location = ResponseCacheLocation.Any, VaryByHeader = ApiHeaderNames.TenantId)]
    [EndpointSummary("Read public subscription pricing")]
    public async Task<ActionResult<PublicPricingResponse>> Get(CancellationToken cancellationToken) =>
        Ok(await pricing.GetPublicAsync(currentUser.TenantId, cancellationToken));
}
