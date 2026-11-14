using System.Globalization;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Application.Common;
using Planner.Application.Features.Issues;
using Planner.Domain.Issues;
using Planner.Domain.Issues.ActiveTime;
using Planner.Domain.Projects;

namespace Planner.Application.Features.Sync;

/// <summary>
/// Brings the stored issues of a project up to date with its current status roles, calendar and complexity mapping.
/// Never asks the tracker: the timeline is stored raw, and the story points at the start of work come from the raw history.
/// </summary>
public sealed class RecomputeService(
    IUnitOfWork unitOfWork,
    IImportQueries queries,
    IIssueRepository issues,
    IIssueRawHistoryStore rawHistory,
    ITrackerPersonRepository people)
{
    public const int PageSize = 200;

    /// <summary>
    /// Recomputes every stale issue, 200 at a time (one transaction each), and returns how many it recomputed.
    /// <paramref name="progress"/> is told the running total after every page. Does not touch <c>index_version</c>: the caller does.
    /// </summary>
    public async Task<Result<int>> RecomputeStaleAsync(Project project, Func<int, CancellationToken, Task>? progress, TimeProvider timeProvider, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(timeProvider);

        var botPersonIds = await people.ListBotIdsAsync(project.ConnectionId, ct);
        var context = new RecalcContext(
            project.Statuses.ToDictionary(status => status.Id, status => new StatusInfo(status.Id, status.Role, status.TrackerCategory)),
            project.WorkCalendar,
            project.EligibilitySettings,
            project.MappingVersion,
            botPersonIds.ToHashSet());

        var total = 0;
        while (true)
        {
            var ids = await queries.ListStaleIssueIdsAsync(project.Id, project.MappingVersion, project.ComplexityMappingVersion, PageSize, ct);
            if (ids.Count == 0)
            {
                return total;
            }

            var now = timeProvider.GetUtcNow();
            var page = await unitOfWork.ExecuteAsync(
                async token =>
                {
                    foreach (var id in ids)
                    {
                        if (await issues.GetAsync(id, token) is { } issue)
                        {
                            await RecomputeAsync(issue, project, context, now, token);
                        }
                    }

                    return Result.Success(ids.Count);
                },
                ct);
            if (page.IsFailure)
            {
                return page.Error!;
            }

            total += page.Value;
            if (progress is not null)
            {
                await progress(total, ct);
            }
        }
    }

    private async Task RecomputeAsync(Issue issue, Project project, RecalcContext context, DateTimeOffset now, CancellationToken ct)
    {
        if (issue.ActiveTimeMappingVersion != project.MappingVersion)
        {
            if (issue.Features is not null && await rawHistory.GetAsync(issue.Id, ct) is { } raw)
            {
                var storyPointsAtWork = StoryPointsAtWork(issue, raw, context);
                issue.UpdateStoryPointsAtWork(storyPointsAtWork, project.ComplexityMapping, project.ComplexityMappingVersion);
            }

            issue.Recalculate(context, now);
        }

        // Without raw history the story points stay as they were; the complexity still follows the mapping.
        if (issue.Features is { } features && features.ComplexityMappingVersion != project.ComplexityMappingVersion)
        {
            issue.ApplyComplexity(project.ComplexityMapping, project.ComplexityMappingVersion);
        }
    }

    // Initial value: what the first change replaced, or the current value when nothing ever changed it.
    private static decimal? StoryPointsAtWork(Issue issue, RawHistory raw, RecalcContext context)
    {
        var changes = RawHistorySerializer.Deserialize(raw.PayloadJson)
            .Where(change => change.Field == TrackerFields.StoryPoints)
            .OrderBy(change => change.At)
            .ToArray();

        var initial = changes.Length > 0 ? Parse(changes[0].From) : issue.StoryPoints;
        var firstInWorkStart = issue.Intervals
            .OrderBy(interval => interval.Seq)
            .Where(interval => context.Statuses.TryGetValue(interval.ProjectStatusId, out var status) && status.Role == StatusRole.InWork)
            .Select(interval => (DateTimeOffset?)interval.StartAt)
            .FirstOrDefault();

        return StoryPointsResolver.AtWorkStart(initial, [.. changes.Select(change => (change.At, Value: Parse(change.To)))], firstInWorkStart);
    }

    private static decimal? Parse(string? text)
        => decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value : null;
}
