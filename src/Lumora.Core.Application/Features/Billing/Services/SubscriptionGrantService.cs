using Lumora.Core.Application.Features.Billing.Notifications;
using FluentValidation;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Features.Billing.Contracts;
using Lumora.Core.Application.Features.Billing.Errors;
using Lumora.Core.Application.Features.Billing.Interfaces;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Application.Services;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Billing.Services;

/// <summary>
/// Lets a platform admin with <see cref="Permissions.Billing.GrantSubscription"/> set an account's plan by hand. Each
/// grant is a succeeded Manual payment (with the reason and the admin), a payment audit entry and an admin audit entry.
/// </summary>
public sealed class SubscriptionGrantService(
    ISubscriptionRepository subscriptions,
    IPaymentRepository payments,
    IPaymentAuditLogRepository paymentAudit,
    IUserRepository users,
    ITenantMembershipService membership,
    ICurrentUser currentUser,
    IAdminActionAuditor auditor,
    IUnitOfWork unitOfWork,
    IValidator<GrantSubscriptionRequest> validator,
    TimeProvider timeProvider,
    IBillingNotifier? notifier = null) : ISubscriptionGrantService
{
    private const int MaxPageSize = 100;
    private const int HistorySize = 100;

    public async Task<Result<SubscriberListResponse>> ListAsync(SubscriberQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (!await CanGrantAsync(cancellationToken))
            return Result<SubscriberListResponse>.Failure(SubscriptionTierErrors.GrantAccessDenied);
        var page = Math.Max(1, query.Page);
        var size = Math.Clamp(query.PageSize, 1, MaxPageSize);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim();
        // The admin's current tenant: each tenant has its own subscribers.
        var tenantId = currentUser.TenantId!.Value;
        var (items, total) = await subscriptions.ListAsync(tenantId, search, query.Tier, now, (page - 1) * size, size,
            cancellationToken);
        var counts = await subscriptions.CountByTierAsync(tenantId, search, now, cancellationToken);
        return Result<SubscriberListResponse>.Success(new(items.Select(item => ToResponse(item, now)).ToList(),
            total, page, size, new(counts.Values.Sum(), counts.GetValueOrDefault(SubscriptionTier.Pro),
                counts.GetValueOrDefault(SubscriptionTier.Max), counts.GetValueOrDefault(SubscriptionTier.Ultra),
                counts.GetValueOrDefault(SubscriptionTier.Free))));
    }

    public async Task<Result<IReadOnlyList<SubscriberPaymentResponse>>> ListPaymentsAsync(Guid userId,
        CancellationToken cancellationToken)
    {
        if (!await CanGrantAsync(cancellationToken))
            return Result<IReadOnlyList<SubscriberPaymentResponse>>.Failure(SubscriptionTierErrors.GrantAccessDenied);
        var history = await payments.ListForUserAsync(userId, currentUser.TenantId!.Value, HistorySize, cancellationToken);
        var admins = new Dictionary<Guid, string?>();
        foreach (var id in history.Select(payment => payment.RecordedByUserId).OfType<Guid>().Distinct())
            admins[id] = (await users.GetByIdAsync(id, cancellationToken))?.Email;
        return Result<IReadOnlyList<SubscriberPaymentResponse>>.Success(history.Select(payment =>
            new SubscriberPaymentResponse(payment.Id, payment.Method.ToString(), payment.Tier, payment.Plan,
                payment.IsUpgrade, payment.Amount, payment.Currency, payment.Status, payment.CreatedAt, payment.Note,
                payment.RecordedByUserId is Guid admin ? admins.GetValueOrDefault(admin) : null)).ToList());
    }

    public async Task<Result<SubscriberResponse>> GrantAsync(GrantSubscriptionRequest request, string? correlationId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!auditor.CanAudit || !await CanGrantAsync(cancellationToken))
            return Result<SubscriberResponse>.Failure(SubscriptionTierErrors.GrantAccessDenied);
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
            return Result<SubscriberResponse>.Failure(ValidationErrors.From(validation));

        var user = request.UserId is Guid id
            ? await users.GetByIdAsync(id, cancellationToken)
            : await users.GetUserAsync(request.Email!.Trim(), cancellationToken);
        if (user is null) return Result<SubscriberResponse>.Failure(SubscriptionErrors.UserNotFound);
        // Access is set in the admin's current tenant, for one of its members.
        var tenantId = currentUser.TenantId!.Value;
        if (!await membership.IsActiveMemberAsync(tenantId, user.Id, cancellationToken))
            return Result<SubscriberResponse>.Failure(SubscriptionTierErrors.GrantNotMember);

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var plan = request.Plan ?? SubscriptionPlan.OneMonth;
        var reason = request.Reason.Trim();
        var amount = request.AmountReceived ?? 0m;
        var currency = request.Currency?.Trim().ToUpperInvariant() ?? "USD";
        object before;
        var snapshot = SubscriptionSnapshot.None;
        SubscriptionEntity subscription;

        await using (var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken))
        {
            await subscriptions.LockBillingUserAsync(user.Id, cancellationToken);
            var existing = await subscriptions.GetAsync(user.Id, tenantId, cancellationToken);
            if (existing is not null && RecurringBillingService.HasBlockingSubscription(existing))
                return Result<SubscriberResponse>.Failure(SubscriptionTierErrors.GrantBlockedByStripe);
            if (existing is null)
            {
                subscription = new SubscriptionEntity(user.Id, tenantId);
                await subscriptions.AddAsync(subscription, cancellationToken);
            }
            else
            {
                subscription = existing;
                subscriptions.Update(subscription);
            }

            before = new { Tier = subscription.TierAt(now), subscription.Plan, subscription.ExpiresAt };
            snapshot = SubscriptionSnapshot.Of(subscription, now);
            subscription.Grant(request.Tier, plan, request.ExpiresAt?.ToUniversalTime() ?? now, now);
            var payment = PaymentEntity.ForManualGrant(user.Id, tenantId, request.Tier, plan,
                amount, currency, reason, currentUser.UserId!.Value,
                PaymentRequestHasher.Compute(plan, amount, currency));
            await payments.AddAsync(payment, cancellationToken);
            await paymentAudit.AddAsync(new PaymentAuditLogEntity(payment.Id, user.Id, payment.IdempotencyKey,
                PaymentAuditAction.ManualGrant, null, PaymentStatus.Succeeded,
                $"{request.Tier} until {subscription.ExpiresAt:O} set by {currentUser.UserId}: {reason}",
                correlationId, payment.TenantId), cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        if (notifier is not null)
            await notifier.SubscriptionChangedAsync(snapshot, subscription, BillingChangeSource.AdminGrant, cancellationToken);
        await auditor.RecordAsync(AuditActions.SubscriptionGranted, AuditEntityTypes.Subscription, user.Id, new
        {
            UserId = user.Id,
            Before = before,
            request.Tier,
            Plan = plan,
            subscription.ExpiresAt,
            AmountReceived = amount,
            Currency = currency,
            Reason = reason
        }, cancellationToken);
        subscription.User = user;
        return Result<SubscriberResponse>.Success(ToResponse(subscription, now));
    }

    private async Task<bool> CanGrantAsync(CancellationToken cancellationToken) =>
        currentUser is { IsAuthenticated: true, UserId: Guid userId, TenantId: Guid tenantId } &&
        currentUser.Permissions.Contains(Permissions.Billing.GrantSubscription, StringComparer.Ordinal) &&
        await membership.IsActiveMemberAsync(tenantId, userId, cancellationToken);

    private static SubscriberResponse ToResponse(SubscriptionEntity subscription, DateTime now)
    {
        var active = subscription.ExpiresAt > now;
        var scheduled = active && subscription.ScheduledTierAt > now ? subscription.ScheduledTier : null;
        return new(subscription.UserId, subscription.User?.Email ?? string.Empty, subscription.User?.FullName,
            active ? subscription.TierAt(now) : subscription.Tier, subscription.Plan, subscription.ExpiresAt, active,
            SubscriptionService.AccessMethodOf(subscription), scheduled,
            scheduled is null ? null : subscription.ScheduledTierAt, subscription.CancelAtPeriodEnd,
            subscription.UpdatedAt);
    }
}
