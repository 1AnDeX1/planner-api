namespace Planner.Application.Common;

/// <summary>
/// A failure returned from a handler. <see cref="Code"/> is a stable <c>area.reason</c> code (see docs/error-codes.md);
/// the user-facing text is produced by the client from the code.
/// </summary>
public sealed record Error(
    string Code,
    ErrorType Type,
    string? Message = null,
    IReadOnlyDictionary<string, string[]>? FieldErrors = null)
{
    public static Error Validation(string code, IReadOnlyDictionary<string, string[]>? fields = null)
        => new(code, ErrorType.Validation, FieldErrors: fields);

    public static Error NotFound(string code) => new(code, ErrorType.NotFound);

    public static Error Forbidden(string code) => new(code, ErrorType.Forbidden);

    public static Error Conflict(string code) => new(code, ErrorType.Conflict);

    public static Error Unauthorized(string code) => new(code, ErrorType.Unauthorized);

    public static Error ExternalService(string code) => new(code, ErrorType.ExternalService);

    public static Error Unexpected(string code) => new(code, ErrorType.Unexpected);
}
