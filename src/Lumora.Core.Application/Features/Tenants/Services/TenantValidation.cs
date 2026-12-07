using FluentValidation.Results;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;

namespace Lumora.Core.Application.Features.Tenants.Services;

internal static class TenantValidation
{
    public static AppError ToError(ValidationResult validation) => ValidationErrors.From(validation);
}
