using FluentValidation;
using Lumora.Core.Application.DTOs;

namespace Lumora.Core.Application.Features.Auth.Validators;

public sealed class UserRequestValidator : AbstractValidator<UserRequest>
{
    public UserRequestValidator()
    {
        RuleFor(request => request.Email)
          .NotEmpty()
          .EmailAddress()
          .MaximumLength(150);

        RuleFor(request => request.FirstName)
          .MaximumLength(250);

        RuleFor(request => request.LastName)
          .MaximumLength(250);

        RuleFor(request => request.Password)
          .NotEmpty()
          .MinimumLength(8);
    }
}

public sealed class UserLoginRequestValidator : AbstractValidator<UserLoginRequest>
{
    public UserLoginRequestValidator()
    {
        RuleFor(request => request.Email)
          .NotEmpty()
          .EmailAddress()
          .MaximumLength(150);

        RuleFor(request => request.Password)
          .NotEmpty();
        RuleFor(request => request.InvitationToken)
          .Matches("^[A-Fa-f0-9]{64}$")
          .When(request => request.InvitationToken is not null);
    }
}

public sealed class TwoFactorCodeRequestValidator : AbstractValidator<TwoFactorCodeRequest>
{
    public TwoFactorCodeRequestValidator()
    {
        RuleFor(request => request.Token)
            .Matches("^[0-9]{6}$");
    }
}

public sealed class TwoFactorSignInRequestValidator : AbstractValidator<TwoFactorSignInRequest>
{
    public TwoFactorSignInRequestValidator()
    {
        RuleFor(request => request.TwoFactorToken)
            .NotEmpty()
            .MaximumLength(128);
        RuleFor(request => request.Token)
            .Matches("^[0-9]{6}$");
    }
}
