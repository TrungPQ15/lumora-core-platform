using FluentValidation;
using Lumora.Core.Application.Features.Auth.Messages;

namespace Lumora.Core.Application.Features.Auth.Validators;

public sealed class UserInvitationEmailMessageValidator : AbstractValidator<UserInvitationEmailMessage>
{
    public UserInvitationEmailMessageValidator()
    {
        RuleFor(message => message.InvitationId).NotEmpty();
        RuleFor(message => message.Token).NotEmpty().Matches("^[A-F0-9]{64}$");
    }
}
