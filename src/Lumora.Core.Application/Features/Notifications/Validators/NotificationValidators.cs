using FluentValidation;
using Lumora.Core.Application.Features.Notifications.Contracts;

namespace Lumora.Core.Application.Features.Notifications.Validators;

public sealed class UpdateNotificationPreferencesRequestValidator
    : AbstractValidator<UpdateNotificationPreferencesRequest>
{
    public UpdateNotificationPreferencesRequestValidator()
    {
        RuleFor(request => request.InAppEnabled)
            .NotNull();
        RuleFor(request => request.EmailEnabled)
            .NotNull();
    }
}