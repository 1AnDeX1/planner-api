using System.Security.Cryptography;
using System.Text;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Abstractions.Trackers.Models;

namespace Planner.Infrastructure.Trackers.Jira.Http;

/// <summary>
/// The pages of the open issues, kept for a minute so that paging and repeated looks do not spend the quota of Jira (plan 17). The key is a
/// hash of the site, the account <b>with its token</b>, the project, the query and the page: other or replaced credentials see nothing of
/// what the old ones read, and neither a secret nor the searched text is kept. Only successful answers are stored, in memory only; what is
/// older than a minute is never given out and is dropped at the next write. At most <see cref="MaxEntries"/> pages are held.
/// </summary>
internal sealed class JiraBacklogCache
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);

    public const int MaxEntries = 200;

    private readonly TimeProvider _time;
    private readonly Dictionary<string, (DateTimeOffset Expires, TrackerBacklogPage Page)> _entries = new(StringComparer.Ordinal);

    public JiraBacklogCache(TimeProvider time)
    {
        _time = time;
    }

    /// <summary>How many pages are held (for tests).</summary>
    public int Count
    {
        get
        {
            lock (_entries)
            {
                return _entries.Count;
            }
        }
    }

    public static string KeyOf(ConnectionInfo connection, string projectKey, BacklogQuery query)
    {
        var (email, token) = connection.Credentials is ApiTokenCredentials credentials ? (credentials.Email, credentials.Token) : ("-", "-");
        var text = string.IsNullOrWhiteSpace(query.Text) ? "-" : "t:" + JiraJql.SearchWords(query.Text);

        var parts = string.Join(
            '\n',
            connection.BaseUrl.TrimEnd('/').ToLowerInvariant(),
            email.ToLowerInvariant(),
            token,
            projectKey,
            query.Scope.ToString(),
            text,
            query.Offset.ToString(System.Globalization.CultureInfo.InvariantCulture),
            query.Limit.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(parts)));
    }

    public bool TryGet(string key, out TrackerBacklogPage page)
    {
        lock (_entries)
        {
            if (_entries.TryGetValue(key, out var entry) && entry.Expires > _time.GetUtcNow())
            {
                page = entry.Page;
                return true;
            }
        }

        page = null!;
        return false;
    }

    public void Set(string key, TrackerBacklogPage page)
    {
        lock (_entries)
        {
            var now = _time.GetUtcNow();
            foreach (var old in _entries.Where(entry => entry.Value.Expires <= now).Select(entry => entry.Key).ToList())
            {
                _entries.Remove(old);
            }

            if (_entries.Count >= MaxEntries && !_entries.ContainsKey(key))
            {
                _entries.Remove(_entries.MinBy(entry => entry.Value.Expires).Key);
            }

            _entries[key] = (now + Lifetime, page);
        }
    }
}
