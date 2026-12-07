namespace Lumora.Core.Application.Features.Auth.Messages;

public sealed record UserInvitationEmailMessage(Guid InvitationId, string Token);
