using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Planner.Infrastructure.Identity;

/// <summary>Configuration section <c>Auth:Jwt</c>. The signing key comes from the environment or user secrets, never from the repository.</summary>
public sealed class JwtOptions
{
    public const string SectionName = "Auth:Jwt";
    public const int MinSigningKeyBytes = 32;

    /// <summary>The marker used by the placeholders in .env.example.</summary>
    public const string PlaceholderMarker = "CHANGE_ME";

    public string Issuer { get; set; } = string.Empty;

    public string Audience { get; set; } = string.Empty;

    public string SigningKey { get; set; } = string.Empty;

    public int AccessTokenMinutes { get; set; } = 15;
}

/// <summary>Fails the start of the application on a missing or weak JWT configuration.</summary>
public sealed class JwtOptionsValidator : IValidateOptions<JwtOptions>
{
    private readonly IHostEnvironment _environment;

    public JwtOptionsValidator(IHostEnvironment environment)
    {
        _environment = environment;
    }

    public ValidateOptionsResult Validate(string? name, JwtOptions options)
    {
        var failures = new List<string>();

        if (string.IsNullOrWhiteSpace(options.Issuer))
        {
            failures.Add($"{JwtOptions.SectionName}:Issuer is required.");
        }

        if (string.IsNullOrWhiteSpace(options.Audience))
        {
            failures.Add($"{JwtOptions.SectionName}:Audience is required.");
        }

        if (options.AccessTokenMinutes <= 0)
        {
            failures.Add($"{JwtOptions.SectionName}:AccessTokenMinutes must be positive.");
        }

        // The key itself is never put into a message.
        var key = options.SigningKey ?? string.Empty;
        if (Encoding.UTF8.GetByteCount(key) < JwtOptions.MinSigningKeyBytes)
        {
            failures.Add($"{JwtOptions.SectionName}:SigningKey must be at least {JwtOptions.MinSigningKeyBytes} bytes.");
        }
        else if (!_environment.IsDevelopment()
                 && key.Contains(JwtOptions.PlaceholderMarker, StringComparison.OrdinalIgnoreCase))
        {
            failures.Add($"{JwtOptions.SectionName}:SigningKey is still the placeholder from .env.example; set a real secret.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
