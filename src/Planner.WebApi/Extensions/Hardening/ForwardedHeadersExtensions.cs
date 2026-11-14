using System.Net;
using Microsoft.AspNetCore.HttpOverrides;

namespace Planner.WebApi.Extensions.Hardening;

public static class ForwardedHeadersExtensions
{
    /// <summary>
    /// Restores the client address and scheme from <c>X-Forwarded-For/Proto</c>, but only when the request comes from one of
    /// <c>ForwardedHeaders:KnownProxies</c>; without that a client could invent its address and walk around the limits by address.
    /// Off by default. Read when the application is built, from the final configuration.
    /// </summary>
    public static IApplicationBuilder UsePlannerForwardedHeaders(this IApplicationBuilder app, ForwardedHeadersSettings settings)
    {
        if (!settings.Enabled)
        {
            return app;
        }

        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            ForwardLimit = 1,
        };

        // The defaults trust loopback; the list is exactly what was configured.
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        foreach (var proxy in settings.KnownProxies)
        {
            options.KnownProxies.Add(IPAddress.Parse(proxy));
        }

        return app.UseForwardedHeaders(options);
    }
}
