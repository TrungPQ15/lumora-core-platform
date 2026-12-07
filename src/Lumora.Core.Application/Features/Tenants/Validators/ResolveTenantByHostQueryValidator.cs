using Lumora.Core.Application.Features.Tenants.Queries;
using FluentValidation;

namespace Lumora.Core.Application.Features.Tenants.Validators;

public sealed class ResolveTenantByHostQueryValidator : AbstractValidator<ResolveTenantByHostQuery>
{
    public ResolveTenantByHostQueryValidator()
    {
        RuleFor(query => query.Host)
            .NotEmpty();
    }
}