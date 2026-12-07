using Lumora.Core.Application.Features.Branding;
using Lumora.Core.Application.Features.HelpCenter.Contracts;
using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Application.Features.HelpCenter.Services;

internal static class SupportTicketMapper
{
    public static string DisplayName(UserEntity? user) =>
        user is null ? string.Empty
        : !string.IsNullOrWhiteSpace(user.FullName) ? user.FullName!
        : string.Join(' ', new[] { user.FirstName, user.LastName }.Where(part => !string.IsNullOrWhiteSpace(part)))
            is { Length: > 0 } name ? name : user.Email;

    public static SupportTicketSummaryResponse Summary(SupportTicketEntity ticket, bool supportView) => new(
        ticket.Id, ticket.Subject, ticket.Category, ticket.Status, ticket.CreatedAt, ticket.LastMessageAt,
        ticket.Messages.OrderByDescending(message => message.CreatedAt).FirstOrDefault()?.IsFromSupport == true,
        supportView ? DisplayName(ticket.Requester) : null, supportView ? ticket.Requester?.Email : null,
        supportView ? Owner(ticket) : null, supportView ? ticket.RequesterUserId : null, supportView ? Avatar(ticket.Requester) : null);

    public static string? Avatar(UserEntity? user) => user is null ? null : BrandingImages.UserAvatarUrl(user.Id, user.AvatarBlobName);

    public static SupportOwnerResponse? Owner(SupportTicketEntity ticket) =>
        ticket.AssigneeUser is { } person ? new("person", person.Id, DisplayName(person), person.Email, Avatar(person))
        : ticket.AssigneeDepartment is { } department ? new("department", department.Id, department.Name)
        : null;

    public static SupportTicketResponse Detail(SupportTicketEntity ticket, Guid viewerId, bool supportView) => new(
        ticket.Id, ticket.Subject, ticket.Category, ticket.Status, ticket.CreatedAt, ticket.LastMessageAt,
        ticket.ClosedAt, supportView ? DisplayName(ticket.Requester) : null,
        supportView ? ticket.Requester?.Email : null,
        ticket.Messages.OrderBy(message => message.CreatedAt).Select(message => new SupportTicketMessageResponse(
            message.Id, message.Body, message.IsFromSupport, message.AuthorUserId == viewerId,
            // Learners see the support team, not the individual staff member.
            supportView || !message.IsFromSupport ? DisplayName(message.Author) : null,
            message.CreatedAt, supportView || !message.IsFromSupport ? Avatar(message.Author) : null)).ToList(),
        supportView ? Owner(ticket) : null, supportView ? ticket.RequesterUserId : null, supportView ? Avatar(ticket.Requester) : null);
}
