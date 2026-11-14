using Microsoft.Extensions.Options;

namespace Planner.Infrastructure.Trackers.Jira;

/// <summary>
/// Configuration section <c>Trackers:Jira</c> (plan 08, 8.1). The same section also holds <c>AllowedHostSuffixes</c>, which the connection
/// policy of the Application layer reads (an address is checked when a connection is created, not by the adapter).
/// </summary>
public sealed class JiraOptions
{
    public const string SectionName = "Trackers:Jira";

    public const int MaxIssueBatchSize = 100;

    /// <summary>How many issues one <c>issue/bulkfetch</c> asks for (1 to 100).</summary>
    public int IssueBatchSize { get; set; } = 50;

    /// <summary>The most requests that run at the same time against one Jira host.</summary>
    public int MaxConcurrentRequests { get; set; } = 2;

    /// <summary>The time one attempt of a request may take; a timeout is retried like a network failure.</summary>
    public int RequestTimeoutSeconds { get; set; } = 30;

    /// <summary>Optional: the id of the Story Points field (<c>customfield_10016</c>); without it the field is found by its name.</summary>
    public string? StoryPointsFieldId { get; set; }
}

internal sealed class JiraOptionsValidator : IValidateOptions<JiraOptions>
{
    public ValidateOptionsResult Validate(string? name, JiraOptions options)
    {
        List<string> failures = [];

        if (options.IssueBatchSize is < 1 or > JiraOptions.MaxIssueBatchSize)
        {
            failures.Add($"{JiraOptions.SectionName}:IssueBatchSize must be between 1 and {JiraOptions.MaxIssueBatchSize}.");
        }

        if (options.MaxConcurrentRequests < 1)
        {
            failures.Add($"{JiraOptions.SectionName}:MaxConcurrentRequests must be at least 1.");
        }

        if (options.RequestTimeoutSeconds < 1)
        {
            failures.Add($"{JiraOptions.SectionName}:RequestTimeoutSeconds must be at least 1.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
