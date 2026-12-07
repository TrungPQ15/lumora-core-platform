using Lumora.Core.Application.Features.Billing.Notifications;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Constants;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Errors;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Features.Tenants.Errors;

namespace Lumora.Core.Application.Services;

public class SubscriptionService : ISubscriptionService
{
    private readonly IUserRepository _userRepository;
    private readonly ISubscriptionRepository _subscriptionRepository;
    private readonly IPaymentRepository _paymentRepository;
    private readonly IPaymentAuditLogRepository _paymentAuditLogRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ITenantMembershipService _membership;
    private readonly IBillingNotifier? _notifier;

    public SubscriptionService(
      IUserRepository userRepository,
      ISubscriptionRepository subscriptionRepository,
      IPaymentRepository paymentRepository,
      IPaymentAuditLogRepository paymentAuditLogRepository,
      IUnitOfWork unitOfWork,
      ITenantMembershipService membership,
      IBillingNotifier? notifier = null)
    {
        _notifier = notifier;
        _userRepository = userRepository;
        _subscriptionRepository = subscriptionRepository;
        _paymentRepository = paymentRepository;
        _paymentAuditLogRepository = paymentAuditLogRepository;
        _unitOfWork = unitOfWork;
        _membership = membership;
    }

    public async Task<Result<SubscriptionResponse>> GetCurrentAsync(
      Guid userId,
      Guid? tenantId,
      CancellationToken cancellationToken)
    {
        var user = await _userRepository.GetByIdAsync(userId, cancellationToken);

        if (user is null)
        {
            return Result<SubscriptionResponse>.Failure(SubscriptionErrors.UserNotFound);
        }

        var subscription = tenantId is Guid tenant
            ? await _subscriptionRepository.GetAsync(userId, tenant, cancellationToken)
            : null;

        return Result<SubscriptionResponse>.Success(
          ToSubscriptionResponse(userId, subscription));
    }

    public async Task<Result<PaymentResponse>> StartUpgradeAsync(
      Guid userId,
      Guid tenantId,
      StartUpgradeRequest request,
      string? idempotencyKey,
      string? correlationId,
      CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty || !await _membership.IsActiveMemberAsync(tenantId, userId, cancellationToken))
            return Result<PaymentResponse>.Failure(TenantErrors.MembershipRequired);

        var normalizedIdempotencyKey = idempotencyKey?.Trim();

        if (string.IsNullOrWhiteSpace(normalizedIdempotencyKey))
        {
            return Result<PaymentResponse>.Failure(SubscriptionErrors.IdempotencyKeyRequired);
        }

        if (normalizedIdempotencyKey.Length > PaymentLimits.MaxIdempotencyKeyLength)
        {
            return Result<PaymentResponse>.Failure(SubscriptionErrors.IdempotencyKeyTooLong);
        }

        var user = await _userRepository.GetByIdAsync(userId, cancellationToken);

        if (user is null)
        {
            return Result<PaymentResponse>.Failure(SubscriptionErrors.UserNotFound);
        }

        ArgumentNullException.ThrowIfNull(request);
        if (!request.Plan.HasValue || !SubscriptionPlans.IsSupported(request.Plan.Value))
        {
            return Result<PaymentResponse>.Failure(SubscriptionErrors.InvalidPlan);
        }

        var amount = SubscriptionPlans.GetPrice(request.Plan.Value);
        var requestHash = PaymentRequestHasher.Compute(
          request.Plan.Value,
          amount,
          SubscriptionPlans.Currency);

        var existingPayment = await _paymentRepository.GetByIdempotencyKeyAsync(
          userId,
          tenantId,
          normalizedIdempotencyKey,
          cancellationToken);

        if (existingPayment is not null)
        {
            if (existingPayment.Plan != request.Plan.Value)
            {
                await RecordAuditAsync(
                  existingPayment,
                  userId,
                  PaymentAuditAction.IdempotencyConflict,
                  existingPayment.Status,
                  existingPayment.Status,
                  "The idempotency key was reused with a different request.",
                  correlationId,
                  cancellationToken);
                await _unitOfWork.SaveChangesAsync(cancellationToken);

                return Result<PaymentResponse>.Failure(SubscriptionErrors.IdempotencyKeyReused);
            }

            await RecordAuditAsync(
              existingPayment,
              userId,
              PaymentAuditAction.IdempotencyReplay,
              existingPayment.Status,
              existingPayment.Status,
              "Existing payment returned for an idempotent retry.",
              correlationId,
              cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return Result<PaymentResponse>.Success(ToPaymentResponse(existingPayment));
        }

        // This is a local payment simulation. A real provider can be added behind
        // this service later without changing entitlement policy.
        var payment = new PaymentEntity(
          userId,
          request.Plan.Value,
          amount,
          SubscriptionPlans.Currency,
          normalizedIdempotencyKey,
          requestHash,
          tenantId);

        await _paymentRepository.AddAsync(payment, cancellationToken);
        await RecordAuditAsync(
          payment,
          userId,
          PaymentAuditAction.Created,
          null,
          PaymentStatus.Pending,
          "Payment attempt created.",
          correlationId,
          cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result<PaymentResponse>.Success(ToPaymentResponse(payment));
    }

    public async Task<Result<PaymentResponse>> CompletePaymentAsync(
      Guid userId,
      Guid tenantId,
      Guid paymentId,
      CompletePaymentRequest request,
      string? correlationId,
      CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty || !await _membership.IsActiveMemberAsync(tenantId, userId, cancellationToken))
            return Result<PaymentResponse>.Failure(TenantErrors.MembershipRequired);

        ArgumentNullException.ThrowIfNull(request);
        if (!request.Succeed.HasValue)
        {
            return Result<PaymentResponse>.Failure(
              SubscriptionErrors.InvalidPaymentCompletion);
        }

        var payment = await _paymentRepository.GetByIdForUserAsync(
          paymentId,
          userId,
          cancellationToken);

        if (payment is null || (payment.TenantId.HasValue && payment.TenantId != tenantId))
        {
            return Result<PaymentResponse>.Failure(SubscriptionErrors.PaymentNotFound);
        }

        // Replaying the same simulation is safe for this payment record.
        if (payment.Status != PaymentStatus.Pending)
        {
            await RecordAuditAsync(
              payment,
              userId,
              PaymentAuditAction.IdempotencyReplay,
              payment.Status,
              payment.Status,
              "Existing payment returned for a repeated completion request.",
              correlationId,
              cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return Result<PaymentResponse>.Success(ToPaymentResponse(payment));
        }

        if (!request.Succeed.Value)
        {
            var previousStatus = payment.Status;
            payment.MarkFailed(request.FailureReason ?? "Payment was declined.");
            _paymentRepository.Update(payment);
            await RecordAuditAsync(
              payment,
              userId,
              PaymentAuditAction.Failed,
              previousStatus,
              payment.Status,
              payment.FailureReason,
              correlationId,
              cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return Result<PaymentResponse>.Success(ToPaymentResponse(payment));
        }

        var subscription = await _subscriptionRepository.GetAsync(userId, tenantId, cancellationToken);

        if (subscription is null)
        {
            subscription = new SubscriptionEntity(userId, tenantId);
            await _subscriptionRepository.AddAsync(subscription, cancellationToken);
        }
        else
        {
            _subscriptionRepository.Update(subscription);
        }

        var before = SubscriptionSnapshot.Of(subscription, DateTime.UtcNow);
        subscription.ActivateOrExtend(
          payment.Plan,
          SubscriptionPlans.GetDurationInMonths(payment.Plan),
          DateTime.UtcNow,
          payment.Tier,
          PaymentMethod.Simulated);
        var succeededFromStatus = payment.Status;
        payment.MarkSucceeded();
        _paymentRepository.Update(payment);
        await RecordAuditAsync(
          payment,
          userId,
          PaymentAuditAction.Succeeded,
          succeededFromStatus,
          payment.Status,
          "Payment completed and subscription activated.",
          correlationId,
          cancellationToken);

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        if (_notifier is not null)
            await _notifier.SubscriptionChangedAsync(before, subscription, BillingChangeSource.Payment, cancellationToken);

        return Result<PaymentResponse>.Success(ToPaymentResponse(payment));
    }

    public static SubscriptionResponse ToSubscriptionResponse(
      Guid userId,
      SubscriptionEntity? subscription)
    {
        var now = DateTime.UtcNow;
        var active = subscription?.IsActive == true;
        var scheduled = active && subscription!.ScheduledTierAt > now ? subscription.ScheduledTier : null;
        return new SubscriptionResponse
        {
            UserId = userId,
            Plan = active ? subscription!.Plan : null,
            IsActive = active,
            ExpiresAt = active ? subscription!.ExpiresAt : null,
            UpdatedAt = subscription?.UpdatedAt,
            Provider = subscription?.StripeCustomerId is not null ? "Stripe" : null,
            BillingStatus = subscription?.BillingStatus,
            CancelAtPeriodEnd = subscription?.CancelAtPeriodEnd == true,
            CanManageBilling = subscription?.StripeSubscriptionId is not null,
            Tier = subscription?.TierAt(now) ?? SubscriptionTier.Free,
            ScheduledTier = scheduled,
            ScheduledTierAt = scheduled is null ? null : subscription!.ScheduledTierAt,
            AccessMethod = !active ? null : AccessMethodOf(subscription!)
        };
    }

    /// <summary>How the current access was paid, as shown to people.</summary>
    public static string AccessMethodOf(SubscriptionEntity subscription) =>
        subscription.AccessMethod?.ToString() ??
        (subscription.StripeSubscriptionId is not null ? "Stripe" : PaymentMethod.Simulated.ToString());

    private static PaymentResponse ToPaymentResponse(PaymentEntity payment)
    {
        return new PaymentResponse
        {
            PaymentId = payment.Id,
            IdempotencyKey = payment.IdempotencyKey,
            Plan = payment.Plan,
            Amount = payment.Amount,
            Currency = payment.Currency,
            Status = payment.Status,
            CreatedAt = payment.CreatedAt,
            CompletedAt = payment.CompletedAt,
            FailureReason = payment.FailureReason
        };
    }

    private async Task RecordAuditAsync(
      PaymentEntity payment,
      Guid userId,
      PaymentAuditAction action,
      PaymentStatus? fromStatus,
      PaymentStatus? toStatus,
      string? message,
      string? correlationId,
      CancellationToken cancellationToken)
    {
        await _paymentAuditLogRepository.AddAsync(
          new PaymentAuditLogEntity(
            payment.Id,
            userId,
            payment.IdempotencyKey,
            action,
            fromStatus,
            toStatus,
            message,
            correlationId,
            payment.TenantId),
          cancellationToken);
    }
}
