namespace Lumora.Core.Domain.Entities;

public sealed class StripeWebhookReceiptEntity
{
    private StripeWebhookReceiptEntity() { }

    public StripeWebhookReceiptEntity(string eventId, Guid userId)
    {
        EventId = eventId;
        UserId = userId;
    }

    public string EventId { get; private set; } = string.Empty;
    public Guid UserId { get; private set; }
    public DateTime ProcessedAt { get; private set; } = DateTime.UtcNow;
}
