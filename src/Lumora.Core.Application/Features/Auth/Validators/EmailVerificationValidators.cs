using FluentValidation;
using Lumora.Core.Application.DTOs;

namespace Lumora.Core.Application.Features.Auth.Validators;

public sealed class ConfirmEmailRequestValidator : AbstractValidator<ConfirmEmailRequest>
{
    public ConfirmEmailRequestValidator()
    {
        RuleFor(request => request.Email)
            .NotEmpty()
            .EmailAddress()
            .MaximumLength(150);
        RuleFor(request => request.Code)
            .NotEmpty()
            .Length(6)
            .Matches("^[0-9]{6}$");
    }
}

public sealed class RequestEmailVerificationRequestValidator
    : AbstractValidator<RequestEmailVerificationRequest>
{
    public RequestEmailVerificationRequestValidator()
    {
        RuleFor(request => request.Email)
            .NotEmpty()
            .EmailAddress()
            .MaximumLength(150);
    }
}

public sealed class UpdateProfileRequestValidator : AbstractValidator<UpdateProfileRequest>
{
    public UpdateProfileRequestValidator()
    {
        RuleFor(request => request.FirstName)
            .MaximumLength(250);
        RuleFor(request => request.LastName)
            .MaximumLength(250);
    }
}

public sealed class ChangePasswordRequestValidator : AbstractValidator<ChangePasswordRequest>
{
    public ChangePasswordRequestValidator()
    {
        RuleFor(request => request.CurrentPassword)
            .NotEmpty();
        RuleFor(request => request.NewPassword)
            .NotEmpty()
            .MinimumLength(8);
    }
}

public sealed class SelectTenantContextRequestValidator
    : AbstractValidator<SelectTenantContextRequest>
{
    public SelectTenantContextRequestValidator()
    {
        RuleFor(request => request.TenantId)
            .NotEmpty();
    }
}
