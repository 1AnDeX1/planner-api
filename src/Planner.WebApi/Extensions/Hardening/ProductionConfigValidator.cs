using System.Data.Common;
using System.Net;
using System.Text;

namespace Planner.WebApi.Extensions.Hardening;

/// <summary>
/// The configuration checks of the <c>Production</c> environment. At start the application lists <b>every</b> problem at once and refuses to
/// run: a deployment with a development key, plain-http cookies or the demo seed must not come up looking healthy. Messages name the key,
/// never the value. <c>Trackers:EnableFake=true</c> is only a warning: a demo deployment (the defence of the thesis) runs that way.
/// </summary>
public static partial class ProductionConfigValidator
{
    /// <summary>The signing key of <c>appsettings.Development.json</c>; a test keeps the two in step.</summary>
    public const string DevelopmentSigningKey = "dev-only-signing-key-not-for-production-0123456789";

    /// <summary>The database password of <c>appsettings.Development.json</c>; the placeholders of <c>.env.example</c> contain <c>CHANGE_ME</c>.</summary>
    public const string DevelopmentDatabasePassword = "planner_dev_password";

    private const string Placeholder = "CHANGE_ME";
    private const int MinSigningKeyBytes = 32;

    public static IReadOnlyList<string> Problems(IConfiguration configuration)
    {
        var problems = new List<string>();

        var signingKey = configuration["Auth:Jwt:SigningKey"] ?? string.Empty;
        if (Encoding.UTF8.GetByteCount(signingKey) < MinSigningKeyBytes)
        {
            problems.Add($"Auth:Jwt:SigningKey must be at least {MinSigningKeyBytes} bytes.");
        }
        else if (signingKey == DevelopmentSigningKey)
        {
            problems.Add("Auth:Jwt:SigningKey is the development key; set a secret of your own.");
        }
        else if (signingKey.Contains(Placeholder, StringComparison.OrdinalIgnoreCase))
        {
            problems.Add("Auth:Jwt:SigningKey is still the placeholder from .env.example; set a secret of your own.");
        }

        if (!(configuration.GetValue<bool?>("Auth:SecureCookies") ?? true))
        {
            problems.Add("Auth:SecureCookies must be true: the refresh cookie must travel over HTTPS only.");
        }

        if (configuration.GetValue<bool>("Seed:Demo"))
        {
            problems.Add("Seed:Demo must be false: the demo accounts and data are not for production.");
        }

        if (configuration.GetValue<bool>("Seed:DemoFeedback"))
        {
            problems.Add("Seed:DemoFeedback must be false: the demo forecasts are made up and are not for production.");
        }

        var origins = (configuration.GetSection("Cors:AllowedOrigins").Get<string?[]>() ?? [])
            .Where(origin => !string.IsNullOrWhiteSpace(origin))
            .Select(origin => origin!)
            .ToArray();
        if (origins.Length == 0)
        {
            problems.Add("Cors:AllowedOrigins must list the origin of the front end.");
        }
        else if (origins.Any(origin => origin.Trim() == "*"))
        {
            problems.Add("Cors:AllowedOrigins must not contain '*': cookies are sent with credentials.");
        }

        AddConnectionStringProblems(configuration, problems);
        AddKeysPathProblems(configuration, problems);
        AddForwardedHeadersProblems(configuration, problems);

        return problems;
    }

    public static IReadOnlyList<string> Warnings(IConfiguration configuration)
    {
        var warnings = new List<string>();
        if (configuration.GetValue<bool>("Trackers:EnableFake"))
        {
            warnings.Add("Trackers:EnableFake is true: the demo tracker is available in Production (fine for a demo deployment, not for real data).");
        }

        return warnings;
    }

    /// <summary>Throws with all the problems in one message when the environment is Production and the configuration is not safe.</summary>
    public static void EnsureValid(IConfiguration configuration, IHostEnvironment environment, ILogger logger)
    {
        if (!environment.IsProduction())
        {
            return;
        }

        foreach (var warning in Warnings(configuration))
        {
            LogConfigurationWarning(logger, warning);
        }

        var problems = Problems(configuration);
        if (problems.Count > 0)
        {
            throw new InvalidOperationException(
                $"The configuration is not safe for Production ({problems.Count} problem(s)):{Environment.NewLine}"
                + string.Join(Environment.NewLine, problems.Select(problem => "- " + problem)));
        }
    }

    [LoggerMessage(EventId = 101, Level = LogLevel.Warning, Message = "{Warning}")]
    private static partial void LogConfigurationWarning(ILogger logger, string warning);

    private static void AddConnectionStringProblems(IConfiguration configuration, List<string> problems)
    {
        var connectionString = configuration.GetConnectionString("Postgres");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            problems.Add("ConnectionStrings:Postgres is not set.");
            return;
        }

        string? password;
        try
        {
            var builder = new DbConnectionStringBuilder { ConnectionString = connectionString };
            password = builder.TryGetValue("Password", out var value) || builder.TryGetValue("Pwd", out value) ? value?.ToString() : null;
        }
        catch (ArgumentException)
        {
            problems.Add("ConnectionStrings:Postgres is not a valid connection string.");
            return;
        }

        if (string.IsNullOrEmpty(password))
        {
            problems.Add("ConnectionStrings:Postgres has no password.");
        }
        else if (password == DevelopmentDatabasePassword || password.Contains(Placeholder, StringComparison.OrdinalIgnoreCase))
        {
            problems.Add("ConnectionStrings:Postgres uses a default password (from appsettings.Development.json or .env.example); set your own.");
        }
    }

    private static void AddKeysPathProblems(IConfiguration configuration, List<string> problems)
    {
        var path = configuration["DataProtection:KeysPath"];
        if (string.IsNullOrWhiteSpace(path))
        {
            path = "/keys";
        }

        if (!Directory.Exists(path))
        {
            problems.Add("DataProtection:KeysPath does not exist: mount the volume that keeps the key ring (without it the stored tracker credentials cannot be read after a restart).");
            return;
        }

        var probe = Path.Combine(path, ".write-probe-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            problems.Add("DataProtection:KeysPath is not writable by the application.");
        }
    }

    private static void AddForwardedHeadersProblems(IConfiguration configuration, List<string> problems)
    {
        if (!configuration.GetValue<bool>("ForwardedHeaders:Enabled"))
        {
            return;
        }

        var proxies = configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? [];
        if (proxies.Length == 0)
        {
            problems.Add("ForwardedHeaders:KnownProxies must list the reverse proxies when ForwardedHeaders:Enabled is true: otherwise a client can forge X-Forwarded-For and walk around the rate limits.");
        }
        else if (proxies.Any(proxy => !IPAddress.TryParse(proxy, out _)))
        {
            problems.Add("ForwardedHeaders:KnownProxies must contain IP addresses only.");
        }
    }
}
