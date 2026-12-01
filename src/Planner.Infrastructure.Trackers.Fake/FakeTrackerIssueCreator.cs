using System.Globalization;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;
using Planner.Domain.Integrations;
using Planner.Infrastructure.Trackers.Fake.Data;

namespace Planner.Infrastructure.Trackers.Fake;

/// <summary>
/// "Creates" an issue in the demo tracker (plan 15): it answers as a tracker would (the issue types and components of the project, labels
/// without whitespace) and gives the next free number of the project, above every key of the data. Nothing is stored: the issue does not
/// appear in any later call and has no page of its own.
/// <para>The numbers given out are remembered in memory only, so after a restart the same ones are given again (docs/trackers.md).</para>
/// </summary>
public sealed class FakeTrackerIssueCreator : ITrackerIssueCreator
{
    private readonly IFakeDataSource _source;
    private readonly Dictionary<string, int> _lastIssued = new(StringComparer.Ordinal);

    public FakeTrackerIssueCreator()
        : this(StandardFakeDataSource.Instance)
    {
    }

    public FakeTrackerIssueCreator(IFakeDataSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
    }

    public TrackerType Type => TrackerType.Fake;

    public Task<Result<CreatedIssue>> CreateIssueAsync(ConnectionInfo connection, CreateIssueRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        return Task.FromResult(Create(connection, request));
    }

    private Result<CreatedIssue> Create(ConnectionInfo connection, CreateIssueRequest request)
    {
        // A scenario host fails before anything is "created", as the reading steps of a real tracker would.
        if (FakeScenarios.Failure(connection.BaseUrl) is { } failure)
        {
            return TrackerErrors.BeforeSending(failure);
        }

        var project = _source.Projects.FirstOrDefault(item => string.Equals(item.Key, request.ProjectKey, StringComparison.Ordinal));
        if (project is null)
        {
            return TrackerErrors.NotFound();
        }

        var types = project.AllIssues.Select(issue => issue.IssueType).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToList();
        if (!types.Contains(request.IssueTypeName.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            return TrackerErrors.IssueTypeNotFound(types);
        }

        var components = new HashSet<string>(project.AllIssues.SelectMany(issue => issue.Components), StringComparer.OrdinalIgnoreCase);
        var (_, sanitized) = TrackerLabels.Sanitize(request.Labels);

        return new CreatedIssue(
            $"{project.Key}-{NextNumber(project).ToString(CultureInfo.InvariantCulture)}",
            Url: null,
            [.. request.Components.Where(component => !components.Contains(component.Trim()))],
            sanitized,
            EstimateSkipped: false);
    }

    private int NextNumber(FakeProjectData project)
    {
        var highest = project.AllIssues
            .Select(issue => int.TryParse(issue.Key.AsSpan(issue.Key.LastIndexOf('-') + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0)
            .DefaultIfEmpty(0)
            .Max();

        lock (_lastIssued)
        {
            var next = Math.Max(highest, _lastIssued.GetValueOrDefault(project.Key)) + 1;
            _lastIssued[project.Key] = next;
            return next;
        }
    }
}
