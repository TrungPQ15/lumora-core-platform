using FluentValidation;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Features.Billing.Contracts;

namespace Lumora.Core.Application.Features.Billing.Validators;

public sealed class ConfirmCheckoutRequestValidator : AbstractValidator<ConfirmCheckoutRequest>
{
    public ConfirmCheckoutRequestValidator()
    {
        RuleFor(request => request.SessionId).NotEmpty().MaximumLength(255)
            .Matches("^cs_test_[a-zA-Z0-9_]+$");
    }
}

public sealed class StartUpgradeRequestValidator : AbstractValidator<StartUpgradeRequest>
{
    public StartUpgradeRequestValidator()
    {
        RuleFor(request => request.Plan)
          .NotNull()
          .IsInEnum();
    }
}

public sealed class CompletePaymentRequestValidator
  : AbstractValidator<CompletePaymentRequest>
{
    public CompletePaymentRequestValidator()
    {
        RuleFor(request => request.Succeed)
          .NotNull();

        RuleFor(request => request.FailureReason)
          .NotEmpty()
          .When(request => request.Succeed == false)
          .MaximumLength(1000);
    }
}
