using Microsoft.Extensions.Options;
using Planner.Application.Features.Auth;

namespace Planner.WebApi.Auth;

/// <summary>
/// The refresh token travels only in this cookie: HttpOnly (scripts cannot read it), SameSite=Lax (not sent on cross-site POSTs),
/// scoped to <c>/api/v1/auth</c> (not sent to any other endpoint), <c>Secure</c> unless turned off for plain-http development.
/// </summary>
public sealed class RefreshCookie
{
    public const string Name = "planner_rt";
    public const string CookiePath = "/api/v1/auth";

    private readonly IOptions<AuthOptions> _options;

    public RefreshCookie(IOptions<AuthOptions> options)
    {
        _options = options;
    }

    public string? Read(HttpRequest request) => request.Cookies[Name];

    public void Append(HttpResponse response, string token, DateTimeOffset expires)
        => response.Cookies.Append(Name, token, Settings(expires));

    public void Clear(HttpResponse response)
        => response.Cookies.Delete(Name, Settings(expires: null));

    private CookieOptions Settings(DateTimeOffset? expires) => new()
    {
        HttpOnly = true,
        Secure = _options.Value.SecureCookies,
        SameSite = SameSiteMode.Lax,
        Path = CookiePath,
        Expires = expires,
        IsEssential = true,
    };
}
