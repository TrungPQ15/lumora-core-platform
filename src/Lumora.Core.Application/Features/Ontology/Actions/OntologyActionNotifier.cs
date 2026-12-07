using Lumora.Core.Application.Features.Notifications.Services;
using Lumora.Core.Application.Features.Ontology.Packs;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Ontology.Actions;

// Side effects after an approval request or decision is committed: in-app notifications. They never fail the action.
public interface IOntologyActionNotifier
{
    // Tells the ontology's owners (the creator and people whose share lets them publish), except the requester, that a request waits for their approval.
    Task ApprovalRequestedAsync(OntologyPackEntity pack, OntologyActionProposalEntity proposal, CancellationToken cancellationToken);

    // Tells the requester that an owner approved or rejected their request.
    Task ApprovalDecidedAsync(OntologyPackEntity pack, OntologyActionProposalEntity proposal, Guid deciderId, CancellationToken cancellationToken);

    // An automation's Notify effect: the people whose role on the ontology is listed (the creator counts as Owner). Returns how
    // many people were notified.
    Task<int> AutomationNotifyAsync(OntologyPackEntity pack, IReadOnlyCollection<OntologyRole> roles, string automation, string message,
        CancellationToken cancellationToken);
}

public sealed class OntologyActionNotifier(
    IOntologyPackRepository packs,
    INotificationRepository notifications,
    INotificationPreferenceRepository preferences,
    IUnitOfWork unitOfWork,
    ILogger<OntologyActionNotifier> logger) : IOntologyActionNotifier
{
    public const int MaxRecipients = 50;

    // Values the client words in the user's language (see the web notifications presentation).
    public static class Keys
    {
        public const string Kind = "kind";
        public const string Summary = "summary";
        public const string Pack = "pack";
        public const string Person = "person";
        public const string Requested = "approvalRequested";
        public const string Approved = "approvalApproved";
        public const string Rejected = "approvalRejected";
    }

    public async Task ApprovalRequestedAsync(OntologyPackEntity pack, OntologyActionProposalEntity proposal, CancellationToken cancellationToken)
    {
        try
        {
            var owners = await PeopleAsync(pack, [OntologyRole.Owner], cancellationToken);
            owners.Remove(proposal.RequestedByUserId);
            if (owners.Count == 0) return;
            var requester = await NameAsync(pack.TenantId, proposal.RequestedByUserId, cancellationToken);
            await NotifyAsync(owners.Take(MaxRecipients), pack, proposal, Keys.Requested,
                $"Approval requested: {proposal.Summary}",
                $"{requester} asked to run this in {pack.DisplayName}. Approve or reject it in the pack's Actions tab.",
                requester, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Warn("NotifyApprovalRequested", proposal, exception);
        }
    }

    public async Task ApprovalDecidedAsync(OntologyPackEntity pack, OntologyActionProposalEntity proposal, Guid deciderId, CancellationToken cancellationToken)
    {
        if (deciderId == proposal.RequestedByUserId ||
            proposal.Status is not (OntologyActionProposalStatus.Applied or OntologyActionProposalStatus.Rejected))
            return;
        try
        {
            var approved = proposal.Status == OntologyActionProposalStatus.Applied;
            var decider = await NameAsync(pack.TenantId, deciderId, cancellationToken);
            await NotifyAsync([proposal.RequestedByUserId], pack, proposal, approved ? Keys.Approved : Keys.Rejected,
                $"{(approved ? "Approved" : "Rejected")}: {proposal.Summary}",
                $"{decider} {(approved ? "approved" : "rejected")} your request in {pack.DisplayName}.",
                decider, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Warn("NotifyApprovalDecided", proposal, exception);
        }
    }

    public async Task<int> AutomationNotifyAsync(OntologyPackEntity pack, IReadOnlyCollection<OntologyRole> roles, string automation,
        string message, CancellationToken cancellationToken)
    {
        var recipients = await PeopleAsync(pack, roles, cancellationToken);
        var link = $"/ontology/packs/{pack.Id}?tab=automations";
        var added = 0;
        foreach (var userId in recipients.Take(MaxRecipients))
        {
            if (await preferences.GetByUserIdAsync(userId, cancellationToken) is { InAppEnabled: false }) continue;
            await notifications.AddAsync(new NotificationEntity
            {
                UserId = userId,
                TenantId = pack.TenantId,
                Type = NotificationType.System,
                Title = Clip($"{pack.DisplayName}: {automation}", 200),
                Body = Clip(message, 1000),
                Metadata = NotificationMetadata.Create(link, new Dictionary<string, string> { [Keys.Kind] = "automation", [Keys.Pack] = pack.DisplayName })
            }, cancellationToken);
            added++;
        }
        if (added > 0) await unitOfWork.SaveChangesAsync(cancellationToken);
        return added;
    }

    private async Task NotifyAsync(IEnumerable<Guid> recipients, OntologyPackEntity pack, OntologyActionProposalEntity proposal, string kind,
        string title, string body, string person, CancellationToken cancellationToken)
    {
        var link = $"/ontology/packs/{pack.Id}?tab=actions";
        var data = new Dictionary<string, string>
        {
            [Keys.Kind] = kind,
            [Keys.Summary] = proposal.Summary,
            [Keys.Pack] = pack.DisplayName,
            [Keys.Person] = person
        };
        var added = 0;
        foreach (var userId in recipients)
        {
            if (await preferences.GetByUserIdAsync(userId, cancellationToken) is { InAppEnabled: false }) continue;
            await notifications.AddAsync(new NotificationEntity
            {
                UserId = userId,
                TenantId = pack.TenantId,
                Type = NotificationType.Approval,
                Title = Clip(title, 200),
                Body = Clip(body, 1000),
                Metadata = NotificationMetadata.Create(link, data)
            }, cancellationToken);
            added++;
        }
        if (added > 0) await unitOfWork.SaveChangesAsync(cancellationToken);
    }

    // The creator (Owner) and the people a share gives one of the roles (Owner: may publish, Editor: may manage, Viewer).
    private async Task<HashSet<Guid>> PeopleAsync(OntologyPackEntity pack, IReadOnlyCollection<OntologyRole> roles,
        CancellationToken cancellationToken)
    {
        var people = new HashSet<Guid>();
        if (roles.Contains(OntologyRole.Owner)) people.Add(pack.CreatedByUserId);
        foreach (var share in await packs.ListSharesAsync(pack.TenantId, pack.Id, cancellationToken))
            if (OntologyAccessPolicy.RoleOf(share.Permissions) is { } role && roles.Contains(role)) people.Add(share.UserId);
        return people;
    }

    private async Task<string> NameAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken) =>
        await packs.GetActiveMemberAsync(tenantId, userId, cancellationToken) is { } user
            ? string.IsNullOrWhiteSpace(user.FullName) ? user.Email : user.FullName
            : "A member";

    private static string Clip(string value, int length) => value.Length <= length ? value : value[..(length - 1)] + "…";

    private void Warn(string operation, OntologyActionProposalEntity proposal, Exception exception) =>
        logger.LogWarning("Operation {Operation} failed. ProposalId={ProposalId}, ErrorType={ErrorType}",
            operation, proposal.Id, exception.GetType().Name);
}
