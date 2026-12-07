using System.Globalization;
using FluentValidation;
using FluentValidation.Results;
using Lumora.Core.Application.Errors;

namespace Lumora.Core.Application.Common;

/// <summary>
/// Turns a FluentValidation result into an <see cref="AppError"/> the web can word (owner rule 2026-12-07: no hard-coded
/// text). A rule with its own code (<c>.WithErrorCode("…")</c>) gives the error its code and the numbers its message
/// mentions; rules without one keep the generic <see cref="ErrorCode.VALIDATION_ERROR"/>.
/// </summary>
public static class ValidationErrors
{
    // Placeholders FluentValidation adds to every failure; they name the property, not a value the message shows.
    private static readonly HashSet<string> Internal = new(StringComparer.Ordinal)
    {
        "PropertyName", "PropertyValue", "PropertyPath", "CollectionIndex"
    };

    public static AppError From(ValidationResult result) => From(result.Errors);

    public static AppError From(IEnumerable<ValidationFailure> failures)
    {
        var list = failures.ToList();
        var coded = list.FirstOrDefault(HasOwnCode);
        if (coded is null)
            return new(ErrorCode.VALIDATION_ERROR, string.Join(" ", list.Select(failure => failure.ErrorMessage).Distinct()),
                ErrorType.Validation);
        return AppError.Validation(coded.ErrorCode, coded.ErrorMessage, Values(coded));
    }

    /// <summary>The code a failure carries when its rule set one, else null.</summary>
    public static string? CodeOf(ValidationFailure failure) => HasOwnCode(failure) ? failure.ErrorCode : null;

    public static (string Name, object? Value)[] Values(ValidationFailure failure) =>
        failure.CustomState is (string Name, object? Value)[] given
            ? given
            : (failure.FormattedMessagePlaceholderValues ?? new Dictionary<string, object>())
                .Where(pair => !Internal.Contains(pair.Key) && pair.Value is not null)
                .Select(pair => (Camel(pair.Key), (object?)Convert.ToString(pair.Value, CultureInfo.InvariantCulture)))
                .ToArray();

    // FluentValidation's own codes end in "Validator" (NotEmptyValidator, MaximumLengthValidator, …).
    private static bool HasOwnCode(ValidationFailure failure) =>
        !string.IsNullOrWhiteSpace(failure.ErrorCode) && !failure.ErrorCode.EndsWith("Validator", StringComparison.Ordinal);

    private static string Camel(string name) => name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];
}

/// <summary>Lets a rule name the values its message mentions, for the client's wording (<c>.WithValues(("max", 20))</c>).</summary>
public static class ValidationRuleValues
{
    public static IRuleBuilderOptions<T, TProperty> WithValues<T, TProperty>(this IRuleBuilderOptions<T, TProperty> rule,
        params (string Name, object? Value)[] values) => rule.WithState(_ => values);
}
