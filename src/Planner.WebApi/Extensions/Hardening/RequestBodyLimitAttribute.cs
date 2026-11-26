namespace Planner.WebApi.Extensions.Hardening;

/// <summary>
/// Lowers the largest request body of one endpoint, in KB (the default is <c>Http:MaxRequestBodyKb</c>). It is endpoint metadata read by
/// <see cref="RequestBodyLimitMiddleware"/>, which answers <c>413 request.too_large</c> before the body is read. The built-in
/// <c>[RequestSizeLimit]</c> cannot be used: its value is private, and it relies on a server feature the test server does not have.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class RequestBodyLimitAttribute : Attribute
{
    public RequestBodyLimitAttribute(int kilobytes)
    {
        Kilobytes = kilobytes;
    }

    public int Kilobytes { get; }
}
