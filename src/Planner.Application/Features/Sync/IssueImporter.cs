using System.Globalization;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Application.Common;
using Planner.Domain.Integrations;
using Planner.Domain.Issues;
using Planner.Domain.Projects;

namespace Planner.Application.Features.Sync;

/// <summary>The tracker a run talks to: its adapter and the decrypted connection (alive for the duration of the run only).</summary>
public sealed record ImportContext(ITrackerAdapter Adapter, ConnectionInfo Connection);

/// <summary>
/// Turns issues reported by a tracker into stored issues: people are pseudonymized, the "at creation" snapshot is built, and the target time
/// (logged time, else the estimate) and the eligibility follow from what the tracker reports. There is no history of statuses and nothing
/// is kept of the history but what the snapshot and the assignee at completion need. One batch is one transaction.
/// </summary>
public sealed class IssueImporter
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IIssueRepository _issues;
    private readonly ITrackerPersonRepository _people;

    public IssueImporter(IUnitOfWork unitOfWork, IIssueRepository issues, ITrackerPersonRepository people)
    {
        _unitOfWork = unitOfWork;
        _issues = issues;
        _people = people;
    }

    /// <summary>Saves the batch; returns how many issues were written. <paramref name="project"/> must be the tracked aggregate.</summary>
    public Task<Result<int>> ImportBatchAsync(
        Project project,
        ImportContext context,
        IReadOnlyList<TrackerIssue> batch,
        DateTimeOffset now,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(batch);

        return _unitOfWork.ExecuteAsync(token => ImportAsync(project, context, batch, now, token), ct);
    }

    private async Task<Result<int>> ImportAsync(
        Project project,
        ImportContext context,
        IReadOnlyList<TrackerIssue> batch,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (batch.Count == 0)
        {
            return 0;
        }

        // Before any issue is read: a backfill of the final features (plan 20) must not write the same rows meanwhile.
        await _issues.LockFeaturesAsync(project.Id, ct);

        var persons = await _people.GetOrCreateAsync(project.ConnectionId, AccountIds(batch), BotAccountIds(batch), now, ct);
        var botPersonIds = persons.Values.Where(person => person.IsBot).Select(person => person.Id).ToHashSet();

        foreach (var source in batch)
        {
            await UpsertAsync(project, context, source, persons, botPersonIds, now, ct);
        }

        return batch.Count;
    }

    private async Task UpsertAsync(
        Project project,
        ImportContext context,
        TrackerIssue source,
        IReadOnlyDictionary<string, TrackerPerson> persons,
        ISet<Guid> botPersonIds,
        DateTimeOffset now,
        CancellationToken ct)
    {
        // The completion date comes from the tracker. One earlier than the creation is not believed: the issue gets no date and the
        // report of the data quality counts it separately.
        var completedAt = source.IsDone ? source.CompletedAt : null;
        var beforeCreated = source.IsDone && (source.CompletionBeforeCreated || completedAt < source.CreatedAt);
        if (beforeCreated)
        {
            completedAt = null;
        }

        var assigneeChanges = source.Changes
            .Where(change => change.Field == TrackerFields.Assignee)
            .Select(change => new AssigneeChange(change.At, change.ToId is null ? null : persons[change.ToId].Id))
            .ToArray();
        var initialPerson = source.InitialAssigneeId is null ? null : (Guid?)persons[source.InitialAssigneeId].Id;
        var primaryPerson = completedAt is { } completed
            ? PrimaryPersonResolver.Resolve(initialPerson, assigneeChanges, completed, botPersonIds)
            : null;

        var state = new IssueCurrentState(
            source.ExternalId,
            source.Key,
            source.IssueType,
            source.Priority,
            source.ParentKey,
            source.Summary,
            source.DescriptionPlain,
            source.Components,
            source.Labels,
            source.CreatedAt,
            source.IsDone,
            completedAt,
            beforeCreated,
            source.Resolution,
            source.OriginalEstimateMinutes,
            source.StoryPoints,
            source.TimeSpentMinutes,
            primaryPerson,
            source.SnapshotQuality,
            source.UpdatedAt,
            context.Adapter.BuildIssueUrl(context.Connection, project.ExternalKey, source.Key).ToString());

        var issue = await _issues.GetByExternalIdAsync(project.Id, source.ExternalId, ct);
        if (issue is null)
        {
            issue = Issue.Create(project.Id, state, project.EligibilitySettings, now);
            _issues.Add(issue);
        }
        else
        {
            issue.UpdateCurrentState(state, project.EligibilitySettings, now);
        }

        // The story points that count are those the issue had at creation (else the first value ever set); never the current ones.
        var storyPointChanges = source.Changes
            .Where(change => change.Field == TrackerFields.StoryPoints)
            .Select(change => (change.At, Value: ParseStoryPoints(change.To)))
            .ToArray();
        var storyPoints = StoryPointsResolver.Resolve(source.InitialStoryPoints, storyPointChanges);

        issue.ReplaceFeatures(IssueFeaturesBuilder.Build(source.Snapshot, storyPoints, project.ComplexityMapping, project.ComplexityMappingVersion, now));
    }

    private static string[] AccountIds(IReadOnlyList<TrackerIssue> batch)
        => [.. batch
            .SelectMany(issue => issue.BotAccountIds
                .Append(issue.InitialAssigneeId)
                .Concat(issue.Changes
                    .Where(change => change.Field == TrackerFields.Assignee)
                    .SelectMany(change => new[] { change.FromId, change.ToId })))
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)];

    private static string[] BotAccountIds(IReadOnlyList<TrackerIssue> batch)
        => [.. batch.SelectMany(issue => issue.BotAccountIds).Distinct(StringComparer.Ordinal)];

    private static decimal? ParseStoryPoints(string? text)
        => decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value : null;
}
