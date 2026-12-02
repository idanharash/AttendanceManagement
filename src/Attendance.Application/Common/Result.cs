namespace Attendance.Application.Common;

public enum ErrorType
{
    Validation,
    NotFound,
    Conflict,

    /// <summary>A required external service is not available; the operation can be retried later.</summary>
    Unavailable,

    /// <summary>The request is well formed but cannot be processed as sent (for example, a reused request ID).</summary>
    Unprocessable,
}

/// <summary>An expected business outcome that is not success. Bugs are exceptions, never errors.</summary>
public sealed record Error(ErrorType Type, string Code, string Message)
{
    /// <summary>Field-level messages for <see cref="ErrorType.Validation"/>; empty otherwise.</summary>
    public IReadOnlyDictionary<string, string[]> Details { get; init; } = new Dictionary<string, string[]>();

    /// <summary>Extra values the client needs to act on the error; added to the problem response.</summary>
    public IReadOnlyDictionary<string, object?> Data { get; init; } = new Dictionary<string, object?>();

    public static Error NotFound(string code, string message) => new(ErrorType.NotFound, code, message);
    public static Error Conflict(string code, string message) => new(ErrorType.Conflict, code, message);
    public static Error Unavailable(string code, string message) => new(ErrorType.Unavailable, code, message);
    public static Error Unprocessable(string code, string message) => new(ErrorType.Unprocessable, code, message);

    public static Error Validation(string code, string message, IReadOnlyDictionary<string, string[]> details) =>
        new(ErrorType.Validation, code, message) { Details = details };
}

public class Result
{
    protected Result(Error? error) => Error = error;

    public Error? Error { get; }
    public bool IsSuccess => Error is null;

    public static Result Success() => new(null);
    public static Result Failure(Error error) => new(error);

    public static implicit operator Result(Error error) => Failure(error);
}

public sealed class Result<T> : Result
{
    private readonly T? _value;

    private Result(T value) : base(null) => _value = value;
    private Result(Error error) : base(error) { }

    public T Value => IsSuccess ? _value! : throw new InvalidOperationException("A failed result has no value.");

    public static Result<T> Success(T value) => new(value);
    public static new Result<T> Failure(Error error) => new(error);

    public static implicit operator Result<T>(T value) => Success(value);
    public static implicit operator Result<T>(Error error) => Failure(error);
}
