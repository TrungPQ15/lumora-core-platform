using FluentValidation;
using Lumora.Core.Application.DTOs;

namespace Lumora.Core.Application.Features.Auth.Validators;

public sealed class InviteUserRequestValidator : AbstractValidator<InviteUserRequest>
{
    public InviteUserRequestValidator()
    {
        RuleFor(request => request.Email).NotEmpty().EmailAddress().MaximumLength(150);
        RuleFor(request => request.PortalOrigin).NotEmpty().MaximumLength(2048);
    }
}

public sealed class UserInvitationTokenRequestValidator : AbstractValidator<UserInvitationTokenRequest>
{
    public UserInvitationTokenRequestValidator() =>
        RuleFor(request => request.Token).NotEmpty().Matches("^[A-Fa-f0-9]{64}$");
}

public sealed class AcceptUserInvitationRequestValidator : AbstractValidator<AcceptUserInvitationRequest>
{
    public AcceptUserInvitationRequestValidator()
    {
        RuleFor(request => request.Token).NotEmpty().Matches("^[A-Fa-f0-9]{64}$");
        RuleFor(request => request.FirstName).MaximumLength(250);
        RuleFor(request => request.LastName).MaximumLength(250);
        RuleFor(request => request.Password).MinimumLength(8).MaximumLength(256)
            .When(request => request.Password is not null);
    }
}
