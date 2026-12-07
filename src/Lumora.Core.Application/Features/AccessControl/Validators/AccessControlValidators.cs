using FluentValidation;
using Lumora.Core.Application.DTOs;

namespace Lumora.Core.Application.Features.AccessControl.Validators;

public sealed class CreateRoleRequestValidator : AbstractValidator<CreateRoleRequest>
{
    public CreateRoleRequestValidator()
    {
        RuleFor(request => request.Name)
          .NotEmpty()
          .MaximumLength(100);

        RuleFor(request => request.Description)
          .MaximumLength(500);

        RuleFor(request => request.PermissionIds)
          .NotNull();

        RuleForEach(request => request.PermissionIds)
          .GreaterThan(0);
    }
}

public sealed class UpdateRoleRequestValidator : AbstractValidator<UpdateRoleRequest>
{
    public UpdateRoleRequestValidator()
    {
        RuleFor(request => request.Name)
          .NotEmpty()
          .MaximumLength(100);

        RuleFor(request => request.Description)
          .MaximumLength(500);
    }
}

public sealed class SetRolePermissionsRequestValidator
  : AbstractValidator<SetRolePermissionsRequest>
{
    public SetRolePermissionsRequestValidator()
    {
        RuleFor(request => request.PermissionIds)
          .NotNull();

        RuleForEach(request => request.PermissionIds)
          .GreaterThan(0);
    }
}

public sealed class CreateUserRoleRequestValidator
  : AbstractValidator<CreateUserRoleRequest>
{
    public CreateUserRoleRequestValidator()
    {
        RuleFor(request => request.UserId)
          .NotEmpty();

        RuleFor(request => request.RoleId)
          .GreaterThan(0);

        RuleFor(request => request.Metadata)
          .MaximumLength(10_000);
    }
}

public sealed class UpdateUserRoleRequestValidator
  : AbstractValidator<UpdateUserRoleRequest>
{
    public UpdateUserRoleRequestValidator()
    {
        RuleFor(request => request.Metadata)
          .MaximumLength(10_000);
    }
}

public sealed class SetUserRolesRequestValidator
  : AbstractValidator<SetUserRolesRequest>
{
    public SetUserRolesRequestValidator()
    {
        RuleFor(request => request.RoleIds)
          .NotNull();

        RuleForEach(request => request.RoleIds)
          .GreaterThan(0);
    }
}
