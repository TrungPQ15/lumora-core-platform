using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

public class PaymentEntity
{
    private PaymentEntity()
    {
    }

    public PaymentEntity(
      Guid userId,
      SubscriptionPlan plan,
      decimal amount,
        string currency,
        string idempotencyKey,
        string requestHash,
        Guid? tenantId = null)
    {
        TenantId = tenantId;
        UserId = userId;
        Plan = plan;
        Amount = amount;
        Currency = currency;
        IdempotencyKey = idempotencyKey;
        RequestHash = requestHash;
    }

    public Guid Id { get; private set; } = Guid.CreateVersion7();
    public Guid? TenantId { get; private set; }
    public Guid Version { get; private set; } = Guid.CreateVersion7();
    public Guid UserId { get; private set; }
    public SubscriptionPlan Plan { get; private set; }
    /// <summary>The tier paid for; payments from before tiers are Pro.</summary>
    public SubscriptionTier Tier { get; private set; } = SubscriptionTier.Pro;
    /// <summary>True when this pays the move to <see cref="Tier"/> for the rest of the current period.</summary>
    public bool IsUpgrade { get; private set; }
    /// <summary>Why a manual grant was made, as the admin wrote it.</summary>
    public string? Note { get; private set; }
    /// <summary>The admin who recorded a manual grant.</summary>
    public Guid? RecordedByUserId { get; private set; }
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = string.Empty;
    public PaymentStatus Status { get; private set; } = PaymentStatus.Pending;
    public DateTime CreatedAt { get; private set; } = DateTime.UtcNow;
    public DateTime? CompletedAt { get; private set; }
    public string? FailureReason { get; private set; }

    public UserEntity User { get; set; } = null!;
    public string IdempotencyKey { get; private set; } = string.Empty;
    public string RequestHash { get; private set; } = string.Empty;
    public PaymentMethod Method { get; private set; } = PaymentMethod.Simulated;
    /// <summary>The code the payer writes in the transfer memo (bank transfers only), unique.</summary>
    public string? PaymentCode { get; private set; }
    /// <summary>When a bank-transfer offer stops being shown; a late transfer is still honoured.</summary>
    public DateTime? ExpiresAt { get; private set; }
    /// <summary>The promotion use this payment reserved, marked redeemed when it succeeds.</summary>
    public Guid? PromotionRedemptionId { get; private set; }
    /// <summary>The bank-feed transaction that paid this payment.</summary>
    public string? ProviderTransactionId { get; private set; }

    /// <summary>A one-time bank transfer for one period of <paramref name="plan"/>, payable until <paramref name="expiresAt"/>.</summary>
    public static PaymentEntity ForBankTransfer(Guid userId, Guid tenantId, SubscriptionPlan plan, decimal amount,
        string currency, string idempotencyKey, string requestHash, string paymentCode, DateTime expiresAt,
        Guid? promotionRedemptionId, SubscriptionTier tier = SubscriptionTier.Pro, bool isUpgrade = false) =>
        new(userId, plan, amount, currency, idempotencyKey, requestHash, tenantId)
        {
            Method = PaymentMethod.BankTransfer,
            PaymentCode = paymentCode,
            ExpiresAt = expiresAt,
            PromotionRedemptionId = promotionRedemptionId,
            Tier = tier,
            IsUpgrade = isUpgrade
        };

    /// <summary>A grant recorded by an admin; it is complete when created.</summary>
    public static PaymentEntity ForManualGrant(Guid userId, Guid tenantId, SubscriptionTier tier, SubscriptionPlan plan,
        decimal amount, string currency, string note, Guid recordedByUserId, string requestHash)
    {
        var payment = new PaymentEntity(userId, plan, amount, currency, $"manual:{Guid.CreateVersion7():N}",
            requestHash, tenantId)
        {
            Method = PaymentMethod.Manual,
            Tier = tier,
            Note = note,
            RecordedByUserId = recordedByUserId
        };
        payment.MarkSucceeded();
        return payment;
    }

    /// <summary>Records the bank-feed transaction that paid this payment, then marks it succeeded.</summary>
    public void MarkPaidByTransfer(string providerTransactionId)
    {
        if (Status != PaymentStatus.Pending)
        {
            return;
        }

        ProviderTransactionId = providerTransactionId;
        MarkSucceeded();
    }

    /// <summary>
    /// Money that arrives after its transfer was replaced, cancelled or expired was still sent for this payment's
    /// code, so it pays for it.
    /// </summary>
    public void MarkPaidByLateTransfer(string providerTransactionId)
    {
        if (Status != PaymentStatus.Failed || Method != PaymentMethod.BankTransfer)
        {
            return;
        }

        Status = PaymentStatus.Pending;
        MarkPaidByTransfer(providerTransactionId);
    }

    public void MarkSucceeded()
    {
        if (Status != PaymentStatus.Pending)
        {
            return;
        }

        Status = PaymentStatus.Succeeded;
        CompletedAt = DateTime.UtcNow;
        FailureReason = null;
        Version = Guid.CreateVersion7();
    }

    public void MarkFailed(string? failureReason)
    {
        if (Status != PaymentStatus.Pending)
        {
            return;
        }

        Status = PaymentStatus.Failed;
        CompletedAt = DateTime.UtcNow;
        FailureReason = failureReason;
        Version = Guid.CreateVersion7();
    }
}
