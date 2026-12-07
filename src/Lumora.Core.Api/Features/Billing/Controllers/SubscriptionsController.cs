using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Application.Services;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Application.Features.Billing.Contracts;
using Lumora.Core.Application.Features.Billing.Interfaces;

namespace Lumora.Core.Api.Controllers;

[ApiController]
[Authorize]
[Route(ApiRoutes.Subscriptions)]
public class SubscriptionsController : ControllerBase
{
    private readonly ISubscriptionService _subscriptionService;
    private readonly IRecurringBillingService _recurringBilling;
    private readonly ICurrentUser _currentUser;
    private readonly IBillingPricingService _pricing;
    private readonly IBankTransferService _bankTransfers;
    private readonly IUsageLimitService _usage;
    private readonly ISubscriptionChangeService _changes;
    private readonly IWebHostEnvironment? _environment;

    public SubscriptionsController(
      ISubscriptionService subscriptionService,
      IRecurringBillingService recurringBilling,
      ICurrentUser currentUser,
      IBillingPricingService pricing,
      IBankTransferService bankTransfers,
      IUsageLimitService usage,
      ISubscriptionChangeService changes,
      IWebHostEnvironment? environment = null)
    {
        _subscriptionService = subscriptionService;
        _recurringBilling = recurringBilling;
        _currentUser = currentUser;
        _pricing = pricing;
        _bankTransfers = bankTransfers;
        _usage = usage;
        _changes = changes;
        _environment = environment;
    }

    // The simulated payment flow (upgrade + simulate) grants a plan without money changing hands, so it exists only
    // on a developer machine (2026-12-07); real payments go through Stripe checkout or bank transfer.
    private bool SimulationAllowed => _environment?.IsDevelopment() == true;

    /// <summary>Every paid tier with its prices per period, the Free allowance and the trial offer.</summary>
    [HttpGet(ApiRoutes.SubscriptionOffers)]
    [Authorize(Policy = Permissions.Billing.View)]
    public async Task<ActionResult<SubscriptionOffersResponse>> Offers(CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not Guid userId)
        {
            return this.UnauthorizedError();
        }

        return Ok(await _pricing.GetOffersAsync(userId, _currentUser.TenantId, cancellationToken));
    }

    /// <summary>The caller's chat usage against the plan's limits (per account, across workspaces).</summary>
    [HttpGet(ApiRoutes.SubscriptionUsage)]
    [Authorize(Policy = Permissions.Billing.View)]
    public async Task<ActionResult<UsageResponse>> Usage(CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not Guid userId)
        {
            return this.UnauthorizedError();
        }

        return Ok(await _usage.GetAsync(userId, _currentUser.TenantId, cancellationToken));
    }

    /// <summary>What changing to another tier or period would do and charge now.</summary>
    [HttpPost(ApiRoutes.SubscriptionChangePreview)]
    [Authorize(Policy = Permissions.Billing.View)]
    public async Task<ActionResult<SubscriptionChangePreviewResponse>> PreviewChange(
      [FromBody] ChangeSubscriptionRequest request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not Guid userId)
        {
            return this.UnauthorizedError();
        }

        var result = await _changes.PreviewAsync(userId, _currentUser.TenantId ?? Guid.Empty, request,
          cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<SubscriptionChangePreviewResponse>(result.Error!);
    }

    /// <summary>Upgrades a card subscription now (charging the difference) or books a downgrade for the period end.</summary>
    [HttpPost(ApiRoutes.SubscriptionChange)]
    [Authorize(Policy = Permissions.Billing.CreateSubscription)]
    [EnableRateLimiting(RateLimitPolicies.CouponQuote)]
    public async Task<ActionResult<SubscriptionResponse>> Change(
      [FromBody] ChangeSubscriptionRequest request,
      [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
      CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not Guid userId)
        {
            return this.UnauthorizedError();
        }

        var result = await _changes.ChangeAsync(userId, _currentUser.TenantId ?? Guid.Empty, request, idempotencyKey,
          cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<SubscriptionResponse>(result.Error!);
    }

    /// <summary>Whether a plan can be paid by bank transfer (VietQR) right now.</summary>
    [HttpGet(ApiRoutes.SubscriptionBankTransferConfig)]
    [Authorize(Policy = Permissions.Billing.View)]
    public async Task<ActionResult<BankTransferConfigResponse>> BankTransferConfig(CancellationToken cancellationToken) =>
        Ok(await _bankTransfers.GetConfigAsync(_currentUser.TenantId, cancellationToken));

    /// <summary>Creates a one-time bank transfer for a plan: amount in VND, memo code and QR.</summary>
    [HttpPost(ApiRoutes.SubscriptionBankTransfers)]
    [Authorize(Policy = Permissions.Billing.CreateSubscription)]
    [EnableRateLimiting(RateLimitPolicies.CouponQuote)]
    public async Task<ActionResult<BankTransferResponse>> StartBankTransfer(
      [FromBody] StartBankTransferRequest request,
      [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
      CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not Guid userId)
        {
            return this.UnauthorizedError();
        }

        var response = await _bankTransfers.StartAsync(userId, _currentUser.TenantId ?? Guid.Empty, request,
          idempotencyKey, HttpContext.TraceIdentifier, cancellationToken);
        return response.IsSuccess ? Ok(response.Value) : this.ToErrorResult<BankTransferResponse>(response.Error!);
    }

    /// <summary>One of the caller's bank transfers; the page polls it until the webhook confirms the payment.</summary>
    [HttpGet(ApiRoutes.SubscriptionBankTransfer)]
    [Authorize(Policy = Permissions.Billing.View)]
    public async Task<ActionResult<BankTransferResponse>> GetBankTransfer(
      [FromRoute] Guid paymentId, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not Guid userId)
        {
            return this.UnauthorizedError();
        }

        var response = await _bankTransfers.GetAsync(userId, paymentId, cancellationToken);
        return response.IsSuccess ? Ok(response.Value) : this.ToErrorResult<BankTransferResponse>(response.Error!);
    }

    /// <summary>Cancels a pending bank transfer and releases its promotion reservation.</summary>
    [HttpPost(ApiRoutes.SubscriptionBankTransferCancel)]
    [Authorize(Policy = Permissions.Billing.CreateSubscription)]
    public async Task<ActionResult<BankTransferResponse>> CancelBankTransfer(
      [FromRoute] Guid paymentId, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not Guid userId)
        {
            return this.UnauthorizedError();
        }

        var response = await _bankTransfers.CancelAsync(userId, paymentId, HttpContext.TraceIdentifier,
          cancellationToken);
        return response.IsSuccess ? Ok(response.Value) : this.ToErrorResult<BankTransferResponse>(response.Error!);
    }

    /// <summary>Returns whether card checkout is available in this workspace (Stripe configured and card payments on).</summary>
    [HttpGet(ApiRoutes.SubscriptionCheckoutConfig)]
    [Authorize(Policy = Permissions.Billing.View)]
    public async Task<ActionResult<BillingCheckoutConfigResponse>> CheckoutConfig(CancellationToken cancellationToken) =>
        Ok(await _recurringBilling.GetConfigurationAsync(_currentUser.TenantId, cancellationToken));

    /// <summary>Starts a Stripe-hosted checkout for an auto-renewing subscription.</summary>
    [HttpPost(ApiRoutes.SubscriptionCheckout)]
    [Authorize(Policy = Permissions.Billing.CreateSubscription)]
    [EnableRateLimiting(RateLimitPolicies.CouponQuote)]
    public async Task<ActionResult<BillingCheckoutResponse>> Checkout(
      [FromBody] StartUpgradeRequest request,
      [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
      CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not Guid userId)
        {
            return this.UnauthorizedError();
        }

        var response = await _recurringBilling.CreateCheckoutAsync(
          userId, _currentUser.TenantId ?? Guid.Empty, request, idempotencyKey, cancellationToken);
        return response.IsSuccess
            ? Ok(response.Value)
            : this.ToErrorResult<BillingCheckoutResponse>(response.Error!);
    }

    /// <summary>Verifies a returned checkout session with Stripe and synchronizes the subscription.</summary>
    [HttpPost(ApiRoutes.SubscriptionCheckoutConfirm)]
    [Authorize(Policy = Permissions.Billing.View)]
    public async Task<ActionResult<SubscriptionResponse>> ConfirmCheckout(
      [FromBody] ConfirmCheckoutRequest request,
      CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not Guid userId)
        {
            return this.UnauthorizedError();
        }

        var response = await _recurringBilling.ConfirmCheckoutAsync(
          userId, _currentUser.TenantId ?? Guid.Empty, request, cancellationToken);
        return response.IsSuccess
            ? Ok(response.Value)
            : this.ToErrorResult<SubscriptionResponse>(response.Error!);
    }

    /// <summary>Creates a Stripe billing-portal session for card, cancellation and invoice management.</summary>
    [HttpPost(ApiRoutes.SubscriptionPortal)]
    [Authorize(Policy = Permissions.Billing.CreateSubscription)]
    public async Task<ActionResult<BillingPortalResponse>> Portal(CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not Guid userId)
        {
            return this.UnauthorizedError();
        }

        var response = await _recurringBilling.CreatePortalAsync(
          userId, _currentUser.TenantId ?? Guid.Empty, cancellationToken);
        return response.IsSuccess
            ? Ok(response.Value)
            : this.ToErrorResult<BillingPortalResponse>(response.Error!);
    }

    /// <summary>
    /// Returns current offers for new purchases (regular price, any live campaign, any trial the caller can start),
    /// without changing existing subscriptions or payments.
    /// </summary>
    [HttpGet(ApiRoutes.SubscriptionPlans)]
    [Authorize(Policy = Permissions.Billing.View)]
    public async Task<ActionResult<IReadOnlyList<SubscriptionPlanResponse>>> Plans(CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not Guid userId)
        {
            return this.UnauthorizedError();
        }

        return Ok(await _pricing.GetPlansAsync(userId, _currentUser.TenantId, cancellationToken));
    }

    /// <summary>Prices a plan with an optional coupon exactly as checkout would charge it.</summary>
    [HttpPost(ApiRoutes.SubscriptionQuote)]
    [Authorize(Policy = Permissions.Billing.View)]
    [EnableRateLimiting(RateLimitPolicies.CouponQuote)]
    public async Task<ActionResult<BillingQuoteResponse>> Quote(
      [FromBody] BillingQuoteRequest request,
      CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not Guid userId)
        {
            return this.UnauthorizedError();
        }

        var response = await _pricing.QuoteAsync(userId, _currentUser.TenantId, request, cancellationToken);
        return response.IsSuccess
            ? Ok(response.Value)
            : this.ToErrorResult<BillingQuoteResponse>(response.Error!);
    }

    [HttpGet("me")]
    [Authorize(Policy = Permissions.Billing.View)]
    public async Task<ActionResult<SubscriptionResponse>> GetCurrent(
      CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not Guid userId)
        {
            return this.UnauthorizedError();
        }

        var response = await _subscriptionService.GetCurrentAsync(
          userId,
          _currentUser.TenantId,
          cancellationToken);

        if (!response.IsSuccess)
        {
            return this.ToErrorResult<SubscriptionResponse>(response.Error!);
        }

        return Ok(response.Value);
    }

    [HttpPost("upgrade")]
    [Authorize(Policy = Permissions.Billing.CreateSubscription)]
    public async Task<ActionResult<PaymentResponse>> Upgrade(
      [FromBody] StartUpgradeRequest request,
      [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
      CancellationToken cancellationToken)
    {
        if (!SimulationAllowed)
        {
            return NotFound();
        }

        if (_currentUser.UserId is not Guid userId)
        {
            return this.UnauthorizedError();
        }

        var response = await _subscriptionService.StartUpgradeAsync(
          userId,
          _currentUser.TenantId ?? Guid.Empty,
          request,
          idempotencyKey,
          HttpContext.TraceIdentifier,
          cancellationToken);

        if (!response.IsSuccess)
        {
            return this.ToErrorResult<PaymentResponse>(response.Error!);
        }

        return Ok(response.Value);
    }

    // Development-only payment simulation (see SimulationAllowed).
    [HttpPost("payments/{paymentId:guid}/simulate")]
    [Authorize(Policy = Permissions.Billing.ManagePayments)]
    public async Task<ActionResult<PaymentResponse>> SimulatePayment(
      [FromRoute] Guid paymentId,
      [FromBody] CompletePaymentRequest request,
      CancellationToken cancellationToken)
    {
        if (!SimulationAllowed)
        {
            return NotFound();
        }

        if (_currentUser.UserId is not Guid userId)
        {
            return this.UnauthorizedError();
        }

        var response = await _subscriptionService.CompletePaymentAsync(
          userId,
          _currentUser.TenantId ?? Guid.Empty,
          paymentId,
          request,
          HttpContext.TraceIdentifier,
          cancellationToken);

        if (!response.IsSuccess)
        {
            return this.ToErrorResult<PaymentResponse>(response.Error!);
        }

        return Ok(response.Value);
    }
}
