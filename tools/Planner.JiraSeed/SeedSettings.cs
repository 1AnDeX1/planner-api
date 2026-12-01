using System.Text;
using System.Text.RegularExpressions;

namespace Planner.JiraSeed;

/// <summary>A refusal or a failure the user is told about. The message holds no secret.</summary>
internal sealed class SeedException : Exception
{
    public SeedException()
    {
    }

    public SeedException(string message)
        : base(message)
    {
    }

    public SeedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

internal enum SeedMode
{
    DryRun,
    SeedRest,
    Csv,
}

/// <summary>The command line. Without a mode the tool only shows its plan.</summary>
internal sealed record SeedArguments(SeedMode Mode, int Count, bool Force, string? CsvPath, string? WorklogAuthor, bool WorklogInMinutes)
{
    public const string Usage = """
        Planner.JiraSeed [режим] [параметри]

          --dry-run               (типово) показати план; зі змінними Jira — ще й перевірити проєкт (лише GET)
          --seed-rest             створити задачі в Jira через REST v3
          --csv <файл>            записати CSV для імпорту Jira (без мережі)
          --count <N>             скільки задач (типово 120)
          --force                 дозволити --seed-rest у непорожньому проєкті
          --worklog-author <id>   (--csv) accountId автора worklog; без нього в комірці лише тривалість
          --worklog-unit <u>      (--csv) seconds (типово) або minutes

        Змінні середовища: JIRA_BASE_URL, JIRA_EMAIL, JIRA_TOKEN, JIRA_PROJECT.
        """;

    public static SeedArguments Parse(IReadOnlyList<string> args)
    {
        var modes = new List<SeedMode>();
        var count = SeedPlan.DefaultCount;
        var force = false;
        string? csv = null;
        string? author = null;
        var minutes = false;

        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--dry-run":
                    modes.Add(SeedMode.DryRun);
                    break;
                case "--seed-rest":
                    modes.Add(SeedMode.SeedRest);
                    break;
                case "--csv":
                    modes.Add(SeedMode.Csv);
                    csv = Value(args, ref i);
                    break;
                case "--count":
                    var text = Value(args, ref i);
                    count = int.TryParse(text, out var parsed) ? parsed : throw new SeedException("--count потребує цілого числа.");
                    break;
                case "--force":
                    force = true;
                    break;
                case "--worklog-author":
                    author = Value(args, ref i);
                    break;
                case "--worklog-unit":
                    minutes = Value(args, ref i) switch
                    {
                        "seconds" => false,
                        "minutes" => true,
                        _ => throw new SeedException("--worklog-unit: seconds або minutes."),
                    };
                    break;
                default:
                    throw new SeedException($"Невідомий параметр '{args[i]}'.");
            }
        }

        if (modes.Count > 1)
        {
            throw new SeedException("Вкажіть лише один режим: --dry-run, --seed-rest або --csv.");
        }

        return new SeedArguments(modes.Count == 0 ? SeedMode.DryRun : modes[0], count, force, csv, author, minutes);
    }

    private static string Value(IReadOnlyList<string> args, ref int i)
        => i + 1 < args.Count && !args[i + 1].StartsWith("--", StringComparison.Ordinal)
            ? args[++i]
            : throw new SeedException($"Параметр {args[i]} потребує значення.");
}

/// <summary>
/// Where and as whom the tool talks to Jira. Only an <c>https</c> site of <c>atlassian.net</c> is accepted. The e-mail address and the token
/// are never printed: <see cref="ToString"/> hides them and <see cref="Redact"/> removes them from a text that came from Jira.
/// </summary>
internal sealed partial class SeedSettings
{
    private const string HostSuffix = ".atlassian.net";

    private readonly string _email;
    private readonly string _token;

    private SeedSettings(Uri baseUri, string email, string token, string projectKey)
    {
        BaseUri = baseUri;
        _email = email;
        _token = token;
        ProjectKey = projectKey;
    }

    public Uri BaseUri { get; }

    public string ProjectKey { get; }

    public string AuthorizationParameter => Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_email}:{_token}"));

    public static readonly IReadOnlyList<string> Variables = ["JIRA_BASE_URL", "JIRA_EMAIL", "JIRA_TOKEN", "JIRA_PROJECT"];

    /// <summary>The names of the variables that are not set.</summary>
    public static IReadOnlyList<string> Missing(Func<string, string?> variable)
        => [.. Variables.Where(name => string.IsNullOrWhiteSpace(variable(name)))];

    public static SeedSettings Read(Func<string, string?> variable)
    {
        var missing = Missing(variable);
        if (missing.Count > 0)
        {
            throw new SeedException($"Не задано змінні середовища: {string.Join(", ", missing)}.");
        }

        var address = variable("JIRA_BASE_URL")!.Trim();
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || !uri.IsDefaultPort
            || uri.UserInfo.Length > 0
            || uri.AbsolutePath != "/"
            || uri.Query.Length > 0
            || uri.Fragment.Length > 0
            || !uri.Host.EndsWith(HostSuffix, StringComparison.OrdinalIgnoreCase)
            || uri.Host.Length <= HostSuffix.Length)
        {
            // The value is not repeated: whatever was put there may be private.
            throw new SeedException("JIRA_BASE_URL має бути адресою https://<site>.atlassian.net без шляху.");
        }

        var key = variable("JIRA_PROJECT")!.Trim();
        if (!ProjectKeyPattern().IsMatch(key))
        {
            throw new SeedException("JIRA_PROJECT має бути ключем проєкту: великі латинські літери, цифри або _.");
        }

        return new SeedSettings(uri, variable("JIRA_EMAIL")!.Trim(), variable("JIRA_TOKEN")!.Trim(), key);
    }

    /// <summary>A text from outside without the credentials and without anything that looks like an e-mail address.</summary>
    public string Redact(string text)
    {
        foreach (var secret in new[] { AuthorizationParameter, _token, _email })
        {
            text = text.Replace(secret, "***", StringComparison.OrdinalIgnoreCase);
        }

        return EmailPattern().Replace(text, "***");
    }

    public override string ToString() => $"SeedSettings {{ ProjectKey = {ProjectKey} }}";

    [GeneratedRegex(@"^[A-Z][A-Z0-9_]{1,19}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ProjectKeyPattern();

    [GeneratedRegex(@"[^\s@<>""']+@[^\s@<>""']+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex EmailPattern();
}
