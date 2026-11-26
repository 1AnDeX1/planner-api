using Planner.Application.Abstractions.Trackers.Models;

namespace Planner.WebApi.IntegrationTests.Sync;

/// <summary>What the tracker says about a generated issue, read straight from the generated data (plan 13: no status time to work out).</summary>
internal static class ActiveTimeOracle
{
    /// <summary>The completion moment the generator gave the issue.</summary>
    public static DateTimeOffset? CompletedAt(TrackerIssue issue) => issue.CompletedAt;
}
