using Lumora.Core.Application.Features.HelpCenter.Interfaces;
using Lumora.Core.Application.Features.EmailTemplates;
using Lumora.Core.Application.Features.Notifications.Services;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.HelpCenter.Services;

/// <summary>
/// Tells the people who handle a support request (SR-D3): its owner (a person, or the department's members who handle
/// support), or every
/// active member with CAN_MANAGE_HELP_CENTER when nobody owns it. In-app notification and email (SR-D1); sent after
/// the change is saved and never failing it.
/// </summary>
public interface ISupportNotifier
{
    Task RequestCreatedAsync(SupportTicketEntity ticket, CancellationToken cancellationToken);
    Task RequesterRepliedAsync(SupportTicketEntity ticket, string message, CancellationToken cancellationToken);
    Task AssignedAsync(SupportTicketEntity ticket, Guid actorUserId, CancellationToken cancellationToken);
}

public sealed class SupportNotifier(
    ISupportDirectory directory,
    INotificationRepository notifications,
    INotificationPreferenceRepository preferences,
    IUnitOfWork unitOfWork,
    ISupportEmailOutbox emails,
    IEmailDeliveryService delivery,
    ILogger<SupportNotifier> logger) : ISupportNotifier
{
    public const int MaxRecipients = 50;

    // Values the web app words in the reader's language (notification presentation).
    public static class Kinds
    {
        public const string Created = "supportRequested";
        public const string Replied = "supportRequesterReplied";
        public const string Assigned = "supportAssigned";
    }

    public Task RequestCreatedAsync(SupportTicketEntity ticket, CancellationToken cancellationToken) =>
        SendAsync(ticket, Kinds.Created, EmailTemplateCatalog.SupportRequestCreated, ticket.RequesterUserId,
            ticket.Messages.OrderBy(message => message.CreatedAt).FirstOrDefault()?.Body ?? "", null, cancellationToken);

    public Task RequesterRepliedAsync(SupportTicketEntity ticket, string message, CancellationToken cancellationToken) =>
        SendAsync(ticket, Kinds.Replied, EmailTemplateCatalog.SupportRequestReplied, ticket.RequesterUserId, message, null,
            cancellationToken);

    public Task AssignedAsync(SupportTicketEntity ticket, Guid actorUserId, CancellationToken cancellationToken) =>
        ticket.AssigneeUserId is null && ticket.AssigneeDepartmentId is null
            ? Task.CompletedTask
            : SendAsync(ticket, Kinds.Assigned, EmailTemplateCatalog.SupportRequestAssigned, actorUserId,
                ticket.Messages.OrderBy(message => message.CreatedAt).FirstOrDefault()?.Body ?? "", actorUserId, cancellationToken);

    /// <summary>The people a request goes to: its owner, or every support person when nobody owns it.</summary>
    public async Task<IReadOnlyList<SupportPerson>> RecipientsAsync(SupportTicketEntity ticket, CancellationToken cancellationToken)
    {
        var handlers = await directory.ListWithPermissionAsync(ticket.TenantId, Permissions.HelpCenter.Manage, cancellationToken);
        if (ticket.AssigneeUserId is Guid userId)
        {
            var owner = handlers.FirstOrDefault(person => person.UserId == userId);
            // An owner who no longer handles support (left, lost the permission) must not leave the request unseen.
            return owner is null ? handlers : [owner];
        }
        if (ticket.AssigneeDepartmentId is Guid departmentId)
        {
            // Only members who can open the support queue: the link would be refused for the others.
            var members = (await directory.ListDepartmentMembersAsync(ticket.TenantId, departmentId, cancellationToken))
                .Select(member => member.UserId).ToHashSet();
            var supporters = handlers.Where(person => members.Contains(person.UserId)).ToList();
            return supporters.Count > 0 ? supporters : handlers;
        }
        return handlers;
    }

    private async Task SendAsync(SupportTicketEntity ticket, string kind, string template, Guid excludedUserId, string message,
        Guid? actorUserId, CancellationToken cancellationToken)
    {
        try
        {
            var recipients = (await RecipientsAsync(ticket, cancellationToken))
                .Where(person => person.UserId != excludedUserId).DistinctBy(person => person.UserId).Take(MaxRecipients).ToArray();
            if (recipients.Length == 0) return;
            var requester = SupportTicketMapper.DisplayName(ticket.Requester);
            var actor = actorUserId is Guid id ? recipientName(await directory.ListWithPermissionAsync(ticket.TenantId,
                Permissions.HelpCenter.Manage, cancellationToken), id) : null;
            var person = kind == Kinds.Assigned ? actor ?? "" : requester;
            var link = $"/admin/help/requests/{ticket.Id}";
            var added = 0;
            foreach (var recipient in recipients)
            {
                if (await preferences.GetByUserIdAsync(recipient.UserId, cancellationToken) is { InAppEnabled: false }) continue;
                await notifications.AddAsync(new NotificationEntity
                {
                    UserId = recipient.UserId,
                    TenantId = ticket.TenantId,
                    Type = NotificationType.Support,
                    Title = Clip(ticket.Subject, 200),
                    Body = Clip(message, 1000),
                    Metadata = NotificationMetadata.Create(link, new Dictionary<string, string>
                    {
                        ["kind"] = kind,
                        ["subject"] = ticket.Subject,
                        ["person"] = person
                    })
                }, cancellationToken);
                added++;
            }
            if (added > 0) await unitOfWork.SaveChangesAsync(cancellationToken);

            var url = Uri.TryCreate(delivery.PublicWebBaseUrl, UriKind.Absolute, out var origin) ? new Uri(origin, link).AbsoluteUri : link;
            foreach (var recipient in recipients)
            {
                var values = new Dictionary<string, string>
                {
                    ["subject"] = ticket.Subject,
                    ["requester"] = requester,
                    ["message"] = Clip(message, 600),
                    ["request_url"] = url,
                    ["assigned_by"] = actor ?? "",
                    ["recipient_name"] = recipient.FullName ?? recipient.Email
                };
                // Sent in the background: the request that caused it does not wait for the mail server.
                emails.TryEnqueue(new SupportEmail(template, ticket.TenantId, ticket.Id, recipient.Email, values));
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("Support notification {Kind} failed. TicketId={TicketId}, ErrorType={ErrorType}",
                kind, ticket.Id, exception.GetType().Name);
        }

        static string? recipientName(IReadOnlyList<SupportPerson> people, Guid id) =>
            people.FirstOrDefault(person => person.UserId == id) is { } found ? found.FullName ?? found.Email : null;
    }

    private static string Clip(string value, int length) => value.Length <= length ? value : value[..(length - 1)] + "…";
}
