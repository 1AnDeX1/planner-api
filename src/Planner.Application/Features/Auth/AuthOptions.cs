namespace Planner.Application.Features.Auth;

/// <summary>Configuration section <c>Auth</c> (the JWT sub-section belongs to Infrastructure).</summary>
public sealed class AuthOptions
{
    public const string SectionName = "Auth";

    /// <summary>Whether <c>POST /auth/register</c> is open. Off by default; the demo and Development turn it on.</summary>
    public bool AllowRegistration { get; set; }

    public int RefreshTokenDays { get; set; } = 14;

    /// <summary>
    /// Window in which a second use of a just-rotated refresh token is not treated as theft
    /// (two browser tabs refreshing at once).
    /// </summary>
    public int RefreshReuseGraceSeconds { get; set; } = 10;

    /// <summary>The <c>Secure</c> flag of the refresh cookie; turn off only for plain http in development.</summary>
    public bool SecureCookies { get; set; } = true;
}
