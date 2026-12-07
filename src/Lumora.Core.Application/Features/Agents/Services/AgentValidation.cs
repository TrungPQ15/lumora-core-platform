using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;
using FluentValidation.Results;

namespace Lumora.Core.Application.Features.Agents.Services;

internal static class AgentValidation
{
    public static AppError Error(ValidationResult validation) => ValidationErrors.From(validation);
}