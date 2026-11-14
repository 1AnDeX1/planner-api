using Planner.Application.Common;

namespace Planner.Application.Abstractions.Trackers;

/// <summary>
/// The failures every adapter reports in the same way. Credential and permission problems are validation errors
/// (the user can fix them); everything the tracker or the network does wrong is an external-service error.
/// None of them is ever 401 or 403: the client would take that for the end of its own session (ADR 0006).
/// </summary>
public static class TrackerErrors
{
    public const string CredentialsRejectedCode = "tracker.credentials_rejected";
    public const string PermissionDeniedCode = "tracker.permission_denied";
    public const string NotFoundCode = "tracker.not_found";
    public const string RateLimitedCode = "tracker.rate_limited";
    public const string UnavailableCode = "tracker.unavailable";
    public const string BadResponseCode = "tracker.bad_response";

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

    /// <summary>Failures that mean "these credentials do not work", as opposed to a temporary problem.</summary>
    public static bool IsCredentialProblem(Error error)
        => error.Code is CredentialsRejectedCode or PermissionDeniedCode;
}
