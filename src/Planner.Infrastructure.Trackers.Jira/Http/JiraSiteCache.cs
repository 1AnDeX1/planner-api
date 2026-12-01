using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Planner.Application.Abstractions.Trackers;
using Planner.Infrastructure.Trackers.Jira.Fields;

namespace Planner.Infrastructure.Trackers.Jira.Http;

/// <summary>
/// What the adapter learns once about a site and keeps for six hours (plan 08, 8.4–8.5): the time zone of the connection's user (Jira reads the
/// dates of a JQL query in it) and the Story Points fields. The key is the site together with a hash of the account's e-mail, so that two users of
/// one site do not share a time zone; the e-mail itself is not kept.
/// </summary>
internal sealed class JiraSiteCache
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(6);

    private readonly TimeProvider _time;

    public JiraSiteCache(TimeProvider time)
    {
        _time = time;
    }

    private readonly ConcurrentDictionary<string, (DateTimeOffset Expires, object? Value)> _entries = new(StringComparer.Ordinal);

    public bool TryGetTimeZone(ConnectionInfo connection, out string? timeZoneId) => TryGet("tz", connection, out timeZoneId);

    public void SetTimeZone(ConnectionInfo connection, string? timeZoneId) => Set("tz", connection, timeZoneId);

    /// <summary>A cached answer may be "this site has no Story Points field" (an empty list).</summary>
    public bool TryGetStoryPoints(ConnectionInfo connection, out IReadOnlyList<StoryPointsField>? fields) => TryGet("sp", connection, out fields);

    public void SetStoryPoints(ConnectionInfo connection, IReadOnlyList<StoryPointsField> fields) => Set("sp", connection, fields);

    public bool TryGetAgileFields(ConnectionInfo connection, out AgileFields? fields) => TryGet("agile", connection, out fields);

    public void SetAgileFields(ConnectionInfo connection, AgileFields fields) => Set("agile", connection, fields);

    private bool TryGet<T>(string kind, ConnectionInfo connection, out T? value)
    {
        if (_entries.TryGetValue(Key(kind, connection), out var entry) && entry.Expires > _time.GetUtcNow())
        {
            value = (T?)entry.Value;
            return true;
        }

        value = default;
        return false;
    }

    private void Set(string kind, ConnectionInfo connection, object? value)
        => _entries[Key(kind, connection)] = (_time.GetUtcNow() + Lifetime, value);

    private static string Key(string kind, ConnectionInfo connection)
    {
        var account = connection.Credentials is ApiTokenCredentials credentials
            ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(credentials.Email.ToLowerInvariant())), 0, 8)
            : "-";
        return $"{kind}|{connection.BaseUrl.TrimEnd('/').ToLowerInvariant()}|{account}";
    }
}
