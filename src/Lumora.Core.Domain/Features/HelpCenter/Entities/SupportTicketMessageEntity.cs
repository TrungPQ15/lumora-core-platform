namespace Lumora.Core.Domain.Entities;

/// <summary>One plain-text message in a support request.</summary>
public sealed class SupportTicketMessageEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TicketId { get; set; }
    // Cleared when the author is deleted: the reply stays in the ticket.
    public Guid? AuthorUserId { get; set; }
    public bool IsFromSupport { get; set; }
    public string Body { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public UserEntity Author { get; set; } = null!;
}
