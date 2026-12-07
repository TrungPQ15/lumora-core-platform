using System.Globalization;
using Lumora.Core.Application.Errors;

namespace Lumora.Core.Application.Common;

/// <summary>
/// A failure the API returns. <see cref="Code"/> names it, so clients word it in the reader's language (owner rule
/// 2026-12-07: no hard-coded text); <see cref="Message"/> is the English text for logs and clients without a catalog.
/// <see cref="Values"/> carries the numbers and names the message mentions, for the client's wording.
/// </summary>
public record AppError(string Code, string Message, ErrorType Type, IReadOnlyDictionary<string, string>? Values = null)
{
    /// <summary>This error with the values its message mentions, such as <c>("max", 100)</c>.</summary>
    public AppError WithValues(params (string Name, object? Value)[] values) => values.Length == 0 ? this : this with
    {
        Values = values.ToDictionary(
            value => value.Name,
            value => Convert.ToString(value.Value, CultureInfo.InvariantCulture) ?? string.Empty,
            StringComparer.Ordinal)
    };

    /// <summary>A validation failure with its own code and the values its message mentions.</summary>
    public static AppError Validation(string code, string message, params (string Name, object? Value)[] values) =>
        new AppError(code, message, ErrorType.Validation).WithValues(values);

    // Two errors are the same when their values are (a record compares dictionaries by reference).
    public virtual bool Equals(AppError? other) =>
        other is not null && Code == other.Code && Message == other.Message && Type == other.Type &&
        (Values ?? Empty).Count == (other.Values ?? Empty).Count &&
        (Values ?? Empty).All(pair => other.Values!.TryGetValue(pair.Key, out var value) && value == pair.Value);

    public override int GetHashCode() => HashCode.Combine(Code, Message, Type);

    private static readonly IReadOnlyDictionary<string, string> Empty = new Dictionary<string, string>();
}
