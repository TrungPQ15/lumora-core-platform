namespace Lumora.Core.Application.Common;

/// <summary>
/// Represents the outcome of an operation that does not return a value.
/// </summary>
public sealed class Result
{
    private Result(bool isSuccess, AppError? error)
    {
        IsSuccess = isSuccess;
        Error = error;
    }

    /// <summary>
    /// Gets whether the operation completed successfully.
    /// </summary>
    public bool IsSuccess { get; }

    /// <summary>
    /// Gets the business error when the operation fails; otherwise, <see langword="null"/>.
    /// </summary>
    public AppError? Error { get; }

    /// <summary>
    /// Creates a successful result.
    /// </summary>
    public static Result Success() => new(true, null);

    /// <summary>
    /// Creates a failed result with the specified business error.
    /// </summary>
    /// <param name="error">The error that caused the operation to fail.</param>
    public static Result Failure(AppError error) =>
        new(false, error ?? throw new ArgumentNullException(nameof(error)));
}