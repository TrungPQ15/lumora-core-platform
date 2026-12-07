using FluentValidation;
using Lumora.Core.Application.Features.Agents.Contracts;

namespace Lumora.Core.Application.Features.Agents.Validators;

public sealed class AiUsageQueryValidator : AbstractValidator<AiUsageQuery>
{
    public AiUsageQueryValidator()
    {
        RuleFor(x => x.DateTo).LessThan(DateOnly.MaxValue);
        RuleFor(x => x).Must(x => x.DateTo >= x.DateFrom &&
            x.DateTo.DayNumber - x.DateFrom.DayNumber <= 366)
            .WithMessage("Usage reports require an ordered UTC date range of at most 367 days.")
            .WithErrorCode("AI_USAGE_RANGE_INVALID");
    }
}
