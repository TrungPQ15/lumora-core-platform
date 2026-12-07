using FluentValidation;
using Lumora.Core.Application.Features.Audit.Contracts;

namespace Lumora.Core.Application.Features.Audit.Validators;

public sealed class AuditLogQueryValidator : AbstractValidator<AuditLogQuery>
{
    public AuditLogQueryValidator()
    {
        RuleFor(x => x.Page).InclusiveBetween(1, 100_000);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
        RuleFor(x => x.Search).MaximumLength(200);
        RuleFor(x => x.Source).Must(x => x is "all" or "system" or "payment");
        RuleFor(x => x.Outcome).Must(x => x is "all" or "Succeeded" or "Failed" or "Denied" or "Pending");
        RuleFor(x => x.DateTo).Must((query, date) =>
            !date.HasValue || !query.DateFrom.HasValue || date >= query.DateFrom)
            .WithMessage("The end date must not precede the start date.")
            .WithErrorCode("AUDIT_LOG_DATE_RANGE_INVALID");
        RuleFor(x => x.DateTo).LessThan(DateOnly.MaxValue);
    }
}
