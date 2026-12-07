using FluentValidation;
using Lumora.Core.Application.Features.Auth.Messages;

namespace Lumora.Core.Application.Features.Auth.Validators;

public sealed class EmailVerificationCodeMessageValidator
    : AbstractValidator<EmailVerificationCodeMessage>
{
    public EmailVerificationCodeMessageValidator()
    {
        RuleFor(message => message.RecipientEmail)
            .NotEmpty()
            .EmailAddress()
            .MaximumLength(320);
        RuleFor(message => message.Code)
            .NotEmpty()
            .Length(6)
            .Matches("^[0-9]{6}$");
        RuleFor(message => message.TemplateKey)
            .Must(key => key is null || key == Features.EmailTemplates.EmailTemplateCatalog.EmailVerification ||
                key == Features.EmailTemplates.EmailTemplateCatalog.PasswordReset)
            .WithMessage("Unknown email template for a one-time code.")
            .WithErrorCode("EMAIL_CODE_TEMPLATE_UNKNOWN");
        RuleFor(message => message.ExpiresAt)
            .Must(expiresAt => expiresAt > DateTime.UtcNow)
            .WithMessage("The verification code must not be expired.")
            .WithErrorCode("EMAIL_CODE_EXPIRED");
    }
}