namespace Edgemont.SharedKernel;

/// <summary>
/// Represents a typed, immutable domain failure without throwing exceptions for expected business-rule rejections.
/// </summary>
/// <param name="Code">Stable machine-readable error code (e.g., <c>money.currency_mismatch</c>).</param>
/// <param name="Message">Plain-English user-safe diagnostic message containing zero technical jargon.</param>
public sealed record DomainError(string Code, string Message)
{
    /// <summary>
    /// Creates a validation error for invalid user or boundary inputs.
    /// </summary>
    /// <param name="code">Machine-readable code.</param>
    /// <param name="message">Plain-English message.</param>
    /// <returns>A new <see cref="DomainError"/> instance.</returns>
    public static DomainError Validation(string code, string message) => new(code, message);

    /// <summary>
    /// Creates a conflict error for invariant or concurrency violations.
    /// </summary>
    /// <param name="code">Machine-readable code.</param>
    /// <param name="message">Plain-English message.</param>
    /// <returns>A new <see cref="DomainError"/> instance.</returns>
    public static DomainError Conflict(string code, string message) => new(code, message);

    /// <summary>
    /// Creates a not-found error when a requested aggregate does not exist.
    /// </summary>
    /// <param name="code">Machine-readable code.</param>
    /// <param name="message">Plain-English message.</param>
    /// <returns>A new <see cref="DomainError"/> instance.</returns>
    public static DomainError NotFound(string code, string message) => new(code, message);
}

/// <summary>
/// Represents the outcome of a fallible domain operation that returns no value on success.
/// </summary>
public readonly record struct Result
{
    private Result(bool isSuccess, DomainError? error)
    {
        IsSuccess = isSuccess;
        Error = error;
    }

    /// <summary>
    /// Gets a value indicating whether the operation succeeded.
    /// </summary>
    public bool IsSuccess { get; }

    /// <summary>
    /// Gets a value indicating whether the operation failed.
    /// </summary>
    public bool IsFailure => !IsSuccess;

    /// <summary>
    /// Gets the domain error when <see cref="IsFailure"/> is <see langword="true"/>; otherwise <see langword="null"/>.
    /// </summary>
    public DomainError? Error { get; }

    /// <summary>
    /// Creates a successful result.
    /// </summary>
    /// <returns>A successful <see cref="Result"/>.</returns>
    public static Result Success() => new(true, null);

    /// <summary>
    /// Creates a failed result carrying the supplied <paramref name="error"/>.
    /// </summary>
    /// <param name="error">Non-null domain error.</param>
    /// <returns>A failed <see cref="Result"/>.</returns>
    public static Result Failure(DomainError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new(false, error);
    }
}

/// <summary>
/// Represents the outcome of a fallible domain operation that returns a value of type <typeparamref name="T"/> on success.
/// </summary>
/// <typeparam name="T">Success payload type.</typeparam>
public readonly record struct Result<T>
{
    private readonly T? _value;

    private Result(bool isSuccess, T? value, DomainError? error)
    {
        IsSuccess = isSuccess;
        _value = value;
        Error = error;
    }

    /// <summary>
    /// Gets a value indicating whether the operation succeeded.
    /// </summary>
    public bool IsSuccess { get; }

    /// <summary>
    /// Gets a value indicating whether the operation failed.
    /// </summary>
    public bool IsFailure => !IsSuccess;

    /// <summary>
    /// Gets the success value. Throws <see cref="InvalidOperationException"/> if accessed on a failed result.
    /// </summary>
    public T Value => IsSuccess
        ? _value!
        : throw new InvalidOperationException($"Cannot access Value on a failed Result ({Error?.Code}: {Error?.Message}).");

    /// <summary>
    /// Gets the domain error when <see cref="IsFailure"/> is <see langword="true"/>; otherwise <see langword="null"/>.
    /// </summary>
    public DomainError? Error { get; }

    /// <summary>
    /// Creates a successful result wrapping <paramref name="value"/>.
    /// </summary>
    /// <param name="value">Result value.</param>
    /// <returns>A successful <see cref="Result{T}"/>.</returns>
    public static Result<T> Success(T value) => new(true, value, null);

    /// <summary>
    /// Creates a failed result carrying <paramref name="error"/>.
    /// </summary>
    /// <param name="error">Non-null domain error.</param>
    /// <returns>A failed <see cref="Result{T}"/>.</returns>
    public static Result<T> Failure(DomainError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new(false, default, error);
    }
}

/// <summary>
/// Abstraction over wall-clock UTC time so domain logic and tests remain deterministic.
/// </summary>
public interface IClock
{
    /// <summary>
    /// Gets the current UTC timestamp.
    /// </summary>
    DateTimeOffset UtcNow { get; }
}

/// <summary>
/// Production <see cref="IClock"/> backed by <see cref="TimeProvider.System"/>.
/// </summary>
public sealed class SystemClock : IClock
{
    /// <summary>
    /// Gets the current UTC timestamp from <see cref="TimeProvider.System"/>.
    /// </summary>
    public DateTimeOffset UtcNow => TimeProvider.System.GetUtcNow();
}
