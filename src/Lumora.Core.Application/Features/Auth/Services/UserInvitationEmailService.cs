using Lumora.Core.Application.Features.Auth.Interfaces;
using Lumora.Core.Application.Features.Auth.Messages;
using Lumora.Core.Application.Features.EmailSettings;
using Lumora.Core.Application.Features.EmailTemplates;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Auth.Services;

/// <summary>
/// Sends an invitation email unless the invitation was accepted, expired, replaced by a newer link or
/// belongs to an inactive workspace since it was queued. Retryable delivery failures throw.
/// </summary>
public sealed class UserInvitationEmailService(
    IUserInvitationRepository invitations,
    IEmailDispatcher dispatcher,
    TimeProvider clock,
    ILogger<UserInvitationEmailService> logger) : IUserInvitationEmailService
{
    public async Task SendAsync(UserInvitationEmailMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var invitation = await invitations.FindByHashAsync(UserInvitationService.HashToken(message.Token), cancellationToken);
        if (invitation is null || invitation.Id != message.InvitationId || invitation.AcceptedAt is not null ||
            invitation.ExpiresAt <= clock.GetUtcNow().UtcDateTime || !invitation.Tenant.IsActive)
        {
            logger.LogInformation("Skipped obsolete invitation email. InvitationId={InvitationId}", message.InvitationId);
            return;
        }

        // The token stays in the URL fragment so it never reaches a server log.
        var acceptanceUrl = new Uri($"{invitation.PortalOrigin}/accept-invitation#token={message.Token}");
        var result = await dispatcher.SendAsync(EmailTemplateCatalog.UserInvited, invitation.TenantId, invitation.Email,
            new Dictionary<string, string>
            {
                ["workspace_name"] = invitation.Tenant.DisplayName ?? invitation.Tenant.Name,
                ["accept_url"] = acceptanceUrl.AbsoluteUri,
                ["expires_at"] = EmailVerificationEmail.FormatUtc(invitation.ExpiresAt),
                ["recipient_email"] = invitation.Email
            }, cancellationToken);
        EmailDispatchFailures.ThrowIfRetryable(result, EmailTemplateCatalog.UserInvited);
        logger.LogInformation("Invitation email dispatched. InvitationId={InvitationId}, Outcome={Outcome}",
            invitation.Id, result.Outcome);
    }
}
