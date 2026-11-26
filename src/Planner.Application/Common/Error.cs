namespace Planner.Application.Common;

/// <summary>
/// A failure returned from a handler. <see cref="Code"/> is a stable <c>area.reason</c> code (see docs/error-codes.md);
/// the user-facing text is produced by the client from the code. <see cref="Extensions"/> are additional members of the problem response
/// (<see cref="ProblemExtensionNames"/>); they carry data, never secrets, and are not logged.
/// </summary>
public sealed record Error(
    string Code,
    ErrorType Type,
    string? Message = null,
    IReadOnlyDictionary<string, string[]>? FieldErrors = null,
    IReadOnlyDictionary<string, object?>? Extensions = null)
{
    public static Error Validation(string code, IReadOnlyDictionary<string, string[]>? fields = null)
        => new(code, ErrorType.Validation, FieldErrors: fields);

    public static Error NotFound(string code) => new(code, ErrorType.NotFound);

    public static Error Forbidden(string code) => new(code, ErrorType.Forbidden);

    public static Error Conflict(string code) => new(code, ErrorType.Conflict);

    public static Error Unauthorized(string code) => new(code, ErrorType.Unauthorized);

    public static Error ExternalService(string code) => new(code, ErrorType.ExternalService);

    public static Error Unexpected(string code) => new(code, ErrorType.Unexpected);

    /// <summary>The same error with one more member of the problem response.</summary>
    public Error With(string name, object? value)
        => this with
        {
            Extensions = new Dictionary<string, object?>(Extensions ?? new Dictionary<string, object?>(), StringComparer.Ordinal) { [name] = value },
        };
}
