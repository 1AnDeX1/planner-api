namespace Planner.WebApi.Extensions.Hardening;

/// <summary>Configuration section <c>Http</c>.</summary>
public sealed class HttpOptions
{
    public const string SectionName = "Http";

    /// <summary>The largest request body any endpoint accepts, in KB (an endpoint can lower it with <see cref="RequestBodyLimitAttribute"/>).</summary>
    public int MaxRequestBodyKb { get; set; } = 1024;
}

/// <summary>Configuration section <c>ForwardedHeaders</c>: trust <c>X-Forwarded-For/Proto</c> only from the listed proxies.</summary>
public sealed class ForwardedHeadersSettings
{
    public const string SectionName = "ForwardedHeaders";

    public bool Enabled { get; set; }

    /// <summary>Addresses of the reverse proxies. A header from any other address is ignored, so a client cannot choose its own address.</summary>
    public string[] KnownProxies { get; set; } = [];
}
