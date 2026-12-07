namespace Lumora.Core.Domain.Enums;

public enum SupportTicketStatus
{
    /// <summary>Waiting for the support team.</summary>
    Open = 0,
    /// <summary>Support replied; waiting for the learner.</summary>
    Answered = 1,
    Closed = 2
}
