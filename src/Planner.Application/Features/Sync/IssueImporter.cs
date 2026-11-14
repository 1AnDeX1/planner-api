using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Application.Common;
using Planner.Application.Features.Issues;
using Planner.Domain.Integrations;
using Planner.Domain.Issues;
using Planner.Domain.Issues.ActiveTime;
using Planner.Domain.Projects;

namespace Planner.Application.Features.Sync;

/// <summary>The tracker a run talks to: its adapter and the decrypted connection (alive for the duration of the run only).</summary>
public sealed record ImportContext(ITrackerAdapter Adapter, ConnectionInfo Connection);

/// <summary>
/// Turns issues reported by a tracker into stored issues: statuses seen in their history are registered, people are
/// pseudonymized, the timeline, the "at creation" snapshot, active time and eligibility are derived, and the cleaned change
/// history is kept. One batch is one transaction.
/// </summary>
public sealed class IssueImporter(
    IUnitOfWork unitOfWork,
    IIssueRepository issues,
    ITrackerPersonRepository people,
    IIssueRawHistoryStore rawHistory,
    IOptions<SyncOptions> options)
{
    /// <summary>The version of the format of <c>issue_raw_history.payload</c>, appended to the tracker name in <c>source_version</c>.</summary>
    public const int RawHistoryFormatVersion = 1;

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

        return unitOfWork.ExecuteAsync(token => ImportAsync(project, context, batch, now, token), ct);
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

        RegisterStatuses(project, batch, now);

        var persons = await people.GetOrCreateAsync(project.ConnectionId, AccountIds(batch), BotAccountIds(batch), now, ct);
        var statusIds = project.Statuses.ToDictionary(status => status.ExternalStatusId, status => status.Id, StringComparer.Ordinal);
        var statusInfos = project.Statuses.ToDictionary(status => status.Id, status => new StatusInfo(status.Id, status.Role, status.TrackerCategory));
        var botPersonIds = persons.Values.Where(person => person.IsBot).Select(person => person.Id).ToHashSet();
        var recalc = new RecalcContext(statusInfos, project.WorkCalendar, project.EligibilitySettings, project.MappingVersion, botPersonIds);

        var written = new List<(Issue Issue, TrackerIssue Source)>(batch.Count);
        foreach (var source in batch)
        {
            var issue = await UpsertAsync(project, context, source, statusIds, statusInfos, persons, recalc, now, ct);
            written.Add((issue, source));
        }

        if (options.Value.StoreRawHistory)
        {
            // The raw history refers to the issue by a foreign key, so new issues must be in the database first.
            await unitOfWork.FlushAsync(ct);

            var sourceVersion = $"{JsonNamingPolicy.SnakeCaseLower.ConvertName(context.Connection.Type.ToString())}-{RawHistoryFormatVersion}";
            foreach (var (issue, source) in written)
            {
                var payload = RawHistorySerializer.Serialize([.. source.Changes.Select(change => ToRaw(change, persons))]);
                await rawHistory.UpsertAsync(issue.Id, payload, sourceVersion, now, ct);
            }
        }

        return written.Count;
    }

    private async Task<Issue> UpsertAsync(
        Project project,
        ImportContext context,
        TrackerIssue source,
        Dictionary<string, Guid> statusIds,
        Dictionary<Guid, StatusInfo> statusInfos,
        IReadOnlyDictionary<string, TrackerPerson> persons,
        RecalcContext recalc,
        DateTimeOffset now,
        CancellationToken ct)
    {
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
            source.Resolution,
            source.OriginalEstimateMinutes,
            source.StoryPoints,
            source.TimeSpentMinutes,
            statusIds[source.CurrentStatus.ExternalId],
            source.SnapshotQuality,
            source.UpdatedAt,
            context.Adapter.BuildIssueUrl(context.Connection, project.ExternalKey, source.Key).ToString());

        var issue = await issues.GetByExternalIdAsync(project.Id, source.ExternalId, ct);
        if (issue is null)
        {
            issue = Issue.Create(project.Id, state, now);
            issues.Add(issue);
        }
        else
        {
            issue.UpdateCurrentState(state, now);
        }

        var transitions = source.Changes
            .Where(change => change.Field == TrackerFields.Status && change.ToId is not null)
            .Select(change => new StatusTransition(change.At, statusIds[change.ToId!]))
            .ToArray();
        var assigneeChanges = source.Changes
            .Where(change => change.Field == TrackerFields.Assignee)
            .Select(change => new AssigneeChange(change.At, change.ToId is null ? null : persons[change.ToId].Id))
            .ToArray();
        var initialPerson = source.InitialAssigneeId is null ? null : (Guid?)persons[source.InitialAssigneeId].Id;

        var timeline = TimelineBuilder.Build(source.CreatedAt, statusIds[source.InitialStatus.ExternalId], initialPerson, transitions, assigneeChanges);
        issue.ReplaceTimeline(timeline);

        // The story points that count are those the issue had when work began, and "work" is what the roles of the statuses say.
        var firstInWorkStart = timeline
            .Where(interval => statusInfos[interval.StatusId].Role == StatusRole.InWork)
            .Select(interval => (DateTimeOffset?)interval.StartAt)
            .FirstOrDefault();
        var storyPointChanges = source.Changes
            .Where(change => change.Field == TrackerFields.StoryPoints)
            .Select(change => (change.At, Value: ParseStoryPoints(change.To)))
            .ToArray();
        var storyPointsAtWork = StoryPointsResolver.AtWorkStart(source.InitialStoryPoints, storyPointChanges, firstInWorkStart);

        issue.ReplaceFeatures(IssueFeaturesBuilder.Build(source.Snapshot, storyPointsAtWork, project.ComplexityMapping, project.ComplexityMappingVersion, now));
        issue.Recalculate(recalc, now);
        return issue;
    }

    // The category is known only for the current status of an issue; those are registered first so that a status that is
    // both current for some issue and historical for another gets the right category and the right suggested role.
    private static void RegisterStatuses(Project project, IReadOnlyList<TrackerIssue> batch, DateTimeOffset now)
    {
        var seen = new Dictionary<string, (string Name, TrackerCategory? Category)>(StringComparer.Ordinal);

        foreach (var issue in batch)
        {
            seen[issue.CurrentStatus.ExternalId] = (issue.CurrentStatus.Name, issue.CurrentStatusCategory);
        }

        foreach (var issue in batch)
        {
            seen.TryAdd(issue.InitialStatus.ExternalId, (issue.InitialStatus.Name, null));
            foreach (var change in issue.Changes.Where(change => change.Field == TrackerFields.Status))
            {
                if (change.FromId is not null)
                {
                    seen.TryAdd(change.FromId, (change.From ?? change.FromId, null));
                }

                if (change.ToId is not null)
                {
                    seen.TryAdd(change.ToId, (change.To ?? change.ToId, null));
                }
            }
        }

        foreach (var (externalId, (name, category)) in seen)
        {
            project.RegisterStatusFromHistory(externalId, name, category, StatusRoleSuggester.Suggest(category ?? TrackerCategory.Unknown, name), now);
        }
    }

    private static string[] AccountIds(IReadOnlyList<TrackerIssue> batch)
        => [.. batch
            .SelectMany(issue => issue.BotAccountIds
                .Append(issue.InitialAssigneeId)
                .Concat(issue.Changes.SelectMany(change => change.Field == TrackerFields.Assignee
                    ? new[] { change.AuthorId, change.FromId, change.ToId }
                    : [change.AuthorId])))
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)];

    private static string[] BotAccountIds(IReadOnlyList<TrackerIssue> batch)
        => [.. batch.SelectMany(issue => issue.BotAccountIds).Distinct(StringComparer.Ordinal)];

    // Raw history keeps no names and no tracker account ids: people appear only as ids of tracker_person, so anonymizing a
    // person (one row) is enough, and the history can still say who held an issue.
    private static RawChange ToRaw(TrackerChange change, IReadOnlyDictionary<string, TrackerPerson> persons)
    {
        var author = change.AuthorId is null ? null : (Guid?)persons[change.AuthorId].Id;

        return change.Field == TrackerFields.Assignee
            ? new RawChange(change.At, change.FieldId, change.Field, PersonKey(change.FromId, persons), null, PersonKey(change.ToId, persons), null, author)
            : new RawChange(change.At, change.FieldId, change.Field, change.FromId, change.From, change.ToId, change.To, author);
    }

    private static string? PersonKey(string? accountId, IReadOnlyDictionary<string, TrackerPerson> persons)
        => accountId is null ? null : persons[accountId].Id.ToString("D", CultureInfo.InvariantCulture);

    private static decimal? ParseStoryPoints(string? text)
        => decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value : null;
}
