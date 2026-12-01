using System.Text;
using System.Text.RegularExpressions;
using Planner.Application.Common;

namespace Planner.Application.Abstractions.Trackers;

/// <summary>
/// The failures every adapter reports in the same way. Credential and permission problems are validation errors
/// (the user can fix them); everything the tracker or the network does wrong is an external-service error.
/// None of them is ever 401 or 403: the client would take that for the end of its own session (ADR 0006).
/// </summary>
public static partial class TrackerErrors
{
    public const string CredentialsRejectedCode = "tracker.credentials_rejected";
    public const string PermissionDeniedCode = "tracker.permission_denied";
    public const string NotFoundCode = "tracker.not_found";
    public const string RateLimitedCode = "tracker.rate_limited";
    public const string UnavailableCode = "tracker.unavailable";
    public const string BadResponseCode = "tracker.bad_response";

    // The creation of an issue (plan 15).
    public const string ValidationFailedCode = "tracker.validation_failed";
    public const string IssueTypeNotFoundCode = "tracker.issue_type_not_found";
    public const string UnsupportedCode = "tracker.unsupported";
    public const string IssueCreationDisabledCode = "tracker.issue_creation_disabled";
    public const string RequestNotSentCode = "tracker.request_not_sent";

    // The open issues (plan 17).
    public const string SprintScopeUnsupportedCode = "backlog.sprint_scope_unsupported";

    /// <summary>How many messages of the tracker an error carries, and how long each may be.</summary>
    public const int MaxMessages = 10;
    public const int MaxMessageLength = 300;

    /// <summary>HTTP 401 of the tracker.</summary>
    public static Error CredentialsRejected() => Error.Validation(CredentialsRejectedCode);

    /// <summary>HTTP 403 of the tracker.</summary>
    public static Error PermissionDenied() => Error.Validation(PermissionDeniedCode);

    /// <summary>HTTP 404 of the tracker.</summary>
    public static Error NotFound() => Error.NotFound(NotFoundCode);

    /// <summary>HTTP 429 of the tracker.</summary>
    public static Error RateLimited() => Error.ExternalService(RateLimitedCode);

    /// <summary>HTTP 5xx, timeout, network failure.</summary>
    public static Error Unavailable() => Error.ExternalService(UnavailableCode);

    /// <summary>The tracker answered with something that cannot be used.</summary>
    public static Error BadResponse() => Error.ExternalService(BadResponseCode);

    /// <summary>
    /// The request that changes something never left Planner: no free slot among the requests to that tracker in time, or what had to be
    /// read first could not be read. Unlike <see cref="Unavailable"/> this is definite: nothing happened in the tracker, and asking again
    /// is safe.
    /// </summary>
    public static Error RequestNotSent() => Error.ExternalService(RequestNotSentCode);

    /// <summary>
    /// The failure of a step that comes before the request that changes something. <see cref="UnavailableCode"/> and
    /// <see cref="BadResponseCode"/> would tell the user that the change may have happened, so they become <see cref="RequestNotSent"/>;
    /// every other failure (credentials, permission, rate limit, validation, not found) says what is wrong and stays.
    /// </summary>
    public static Error BeforeSending(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);

        return error.Code is UnavailableCode or BadResponseCode ? RequestNotSent() : error;
    }

    /// <summary>
    /// The tracker refused the issue to be created (a required field, a value it does not take). Its own messages go along, cleaned:
    /// one line each, without control characters or e-mail addresses, at most <see cref="MaxMessages"/> of <see cref="MaxMessageLength"/>
    /// characters. The adapter removes its secrets before it hands them over.
    /// </summary>
    public static Error ValidationFailed(IEnumerable<string> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);

        var clean = messages.Select(Clean).Where(message => message.Length > 0).Distinct(StringComparer.Ordinal).Take(MaxMessages).ToArray();
        return Error.Validation(ValidationFailedCode).With(ProblemExtensionNames.TrackerMessages, clean);
    }

    /// <summary>The project has no issue type of that name; the ones it offers go along.</summary>
    public static Error IssueTypeNotFound(IEnumerable<string> available)
    {
        ArgumentNullException.ThrowIfNull(available);

        return Error.Validation(IssueTypeNotFoundCode).With(ProblemExtensionNames.AvailableIssueTypes, available.ToArray());
    }

    /// <summary>The tracker of the connection cannot do what was asked: create issues, or list the open ones.</summary>
    public static Error Unsupported() => Error.Validation(UnsupportedCode);

    /// <summary>The project has no sprints, so there is no active sprint to look at (plan 17).</summary>
    public static Error SprintScopeUnsupported() => Error.Validation(SprintScopeUnsupportedCode);

    /// <summary>
    /// The owner of the connection has not allowed Planner to create issues. A rule of Planner, not an answer of the tracker, hence a 403
    /// (the answers of a tracker never are, ADR 0006).
    /// </summary>
    public static Error IssueCreationDisabled() => Error.Forbidden(IssueCreationDisabledCode);

    /// <summary>Failures that mean "these credentials do not work", as opposed to a temporary problem.</summary>
    public static bool IsCredentialProblem(Error error)
        => error.Code is CredentialsRejectedCode or PermissionDeniedCode;

    private static string Clean(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return string.Empty;
        }

        var line = new StringBuilder(message.Length);
        foreach (var c in message)
        {
            var space = char.IsControl(c) || char.IsWhiteSpace(c);
            if (!space)
            {
                line.Append(c);
            }
            else if (line.Length > 0 && line[^1] != ' ')
            {
                line.Append(' ');
            }
        }

        var text = EmailPattern().Replace(line.ToString().TrimEnd(), "***");
        return text.Length <= MaxMessageLength ? text : text[..MaxMessageLength];
    }

    [GeneratedRegex(@"[^\s@<>()\[\]""',;:]+@[^\s@<>()\[\]""',;:]+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex EmailPattern();
}
