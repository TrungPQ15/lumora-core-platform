namespace Lumora.Core.Application.Features.HelpCenter.Interfaces;

/// <summary>One support email to render and send after the request that caused it has answered.</summary>
public sealed record SupportEmail(string Template, Guid TenantId, Guid TicketId, string Recipient, IReadOnlyDictionary<string, string> Values);

/// <summary>
/// Sends support emails in the background so assigning a request or asking for help never waits for the mail server.
/// The in-app notification is saved first; an email that cannot be queued is logged and dropped.
/// </summary>
public interface ISupportEmailOutbox
{
    bool TryEnqueue(SupportEmail email);
}
