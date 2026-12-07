using FluentValidation;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Validators;

namespace Lumora.Core.Application.Features.Auth.Validators;

public sealed class UserInvitationListQueryValidator : AbstractValidator<UserInvitationListQuery>
{
    public UserInvitationListQueryValidator()
    {
        Include(new PageQueryValidator());
        RuleFor(query => query.Status).IsInEnum().When(query => query.Status.HasValue);
    }
}
