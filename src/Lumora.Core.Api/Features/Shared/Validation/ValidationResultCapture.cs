using FluentValidation;
using FluentValidation.AspNetCore;
using FluentValidation.Results;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Validation;

/// <summary>
/// Keeps the failures of the automatic request validation, so the invalid-request response can carry the code and
/// values of the first rule that has its own code (<see cref="Application.Common.ValidationErrors"/>). ASP.NET's model
/// state keeps only the messages.
/// </summary>
public sealed class ValidationResultCapture : IValidatorInterceptor
{
    public const string ItemKey = "Lumora.ValidationFailures";

    public IValidationContext BeforeAspNetValidation(ActionContext actionContext, IValidationContext commonContext) =>
        commonContext;

    public ValidationResult AfterAspNetValidation(ActionContext actionContext, IValidationContext validationContext,
        ValidationResult result)
    {
        if (!result.IsValid)
        {
            var items = actionContext.HttpContext.Items;
            var failures = items[ItemKey] as List<ValidationFailure> ?? [];
            failures.AddRange(result.Errors);
            items[ItemKey] = failures;
        }
        return result;
    }

    /// <summary>The failures captured for this request.</summary>
    public static IReadOnlyList<ValidationFailure> Failures(HttpContext context) =>
        context.Items[ItemKey] as List<ValidationFailure> ?? [];
}
