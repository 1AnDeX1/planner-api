using System.Net.Http.Headers;
using System.Text;
using Planner.Application.Abstractions.Trackers;

namespace Planner.Infrastructure.Trackers.Jira.Http;

/// <summary>
/// How a request proves who sends it. The only implementation now is API token (Basic); OAuth 2.0 (3LO) is added by another
/// implementation of this interface, nothing else in the adapter changes.
/// </summary>
internal interface IJiraAuthProvider
{
    /// <summary>The <c>Authorization</c> header for the connection, or <c>null</c> when its credentials are not of the kind this provider handles.</summary>
    AuthenticationHeaderValue? CreateHeader(ConnectionInfo connection);
}

/// <summary><c>Authorization: Basic base64("{email}:{token}")</c>. The header is never logged (see <see cref="JiraHttpClient"/>).</summary>
internal sealed class BasicAuthProvider : IJiraAuthProvider
{
    public AuthenticationHeaderValue? CreateHeader(ConnectionInfo connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        if (connection.Credentials is not ApiTokenCredentials { Email.Length: > 0, Token.Length: > 0 } credentials)
        {
            return null;
        }

        var raw = Encoding.UTF8.GetBytes($"{credentials.Email}:{credentials.Token}");
        return new AuthenticationHeaderValue("Basic", Convert.ToBase64String(raw));
    }
}
