namespace Lumora.Core.Application.Common;

/// <summary>
/// Represents the outcome of an operation that returns a value on success.
/// </summary>
/// <typeparam name="T">The type of value returned by a successful operation.</typeparam>
public sealed class Result<T>
{
    private Result(bool isSuccess, T? value, AppError? error)
    {
        IsSuccess = isSuccess;
        Value = value;
        Error = error;
    }

    /// <summary>
    /// Gets whether the operation completed successfully.
    /// </summary>
    public bool IsSuccess { get; }

    /// <summary>
    /// Gets the value returned by a successful operation; otherwise, <see langword="null"/>.
    /// </summary>
    public T? Value { get; }

    /// <summary>
    /// Gets the business error when the operation fails; otherwise, <see langword="null"/>.
    /// </summary>
    public AppError? Error { get; }

    /// <summary>
    /// Creates a successful result containing the specified value.
    /// </summary>
    /// <param name="value">The value returned by the operation.</param>
    public static Result<T> Success(T value) => new(true, value, null);

    /// <summary>
    /// Creates a failed result with the specified business error.
    /// </summary>
    /// <param name="error">The error that caused the operation to fail.</param>
    public static Result<T> Failure(AppError error) =>
        new(false, default, error ?? throw new ArgumentNullException(nameof(error)));
}