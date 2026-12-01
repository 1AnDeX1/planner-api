using FluentValidation;
using Planner.Application.Abstractions.Security;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Application.Common;
using Planner.Application.Features.Connections;
using Planner.Application.Features.Forecasts;

namespace Planner.Application.Features.Backlog;

/// <summary>The open issues of the project, read from its tracker now (plan 17, UC-12). Nothing of them is stored.</summary>
/// <param name="Scope"><c>backlog</c> (also when null) or <c>activeSprint</c>.</param>
/// <param name="Text">Words to look for in the titles.</param>
public sealed record GetBacklogQuery(Guid ProjectId, string? Scope, string? Text, int? Limit, int? Offset) : IQuery<BacklogDto>
{
    // The text a user typed stays out of every log line that prints the query.
    public override string ToString() => $"{nameof(GetBacklogQuery)} {{ ProjectId = {ProjectId}, Offset = {Offset}, Limit = {Limit} }}";
}

/// <summary>A page of open issues in the order of the backlog. The tracker gives no total, only whether there are further ones.</summary>
public sealed record BacklogDto(IReadOnlyList<BacklogIssueDto> Items, int Offset, int Limit, bool HasMore);

/// <summary>An open issue as the tracker shows it now; says nothing about who works on it.</summary>
/// <param name="Position">The place (from 1) in the order of the backlog within what was searched for.</param>
public sealed record BacklogIssueDto(
    string ExternalKey,
    string Title,
    string Description,
    string IssueType,
    IReadOnlyList<string> Components,
    IReadOnlyList<string> Labels,
    int? OriginalEstimateMinutes,
    string Status,
    string? SprintName,
    int Position);

public sealed class GetBacklogValidator : AbstractValidator<GetBacklogQuery>
{
    public const string BacklogScopeName = "backlog";
    public const string ActiveSprintScopeName = "activeSprint";
    public const int DefaultLimit = 50;
    public const int MaxLimit = 100;
    public const int MaxOffset = 1000;
    public const int MaxTextLength = 200;

    public GetBacklogValidator()
    {
        RuleFor(x => x.Scope)
            .Must(scope => scope is null or BacklogScopeName or ActiveSprintScopeName)
            .WithErrorCode("invalid");
        RuleFor(x => x.Text).MaximumLength(MaxTextLength).WithErrorCode("too_long");
        RuleFor(x => x.Limit).InclusiveBetween(1, MaxLimit).WithErrorCode("out_of_range");
        RuleFor(x => x.Offset).InclusiveBetween(0, MaxOffset).WithErrorCode("out_of_range");
    }
}

public sealed class GetBacklogHandler : IQueryHandler<GetBacklogQuery, BacklogDto>
{
    private readonly IProjectAccess _access;
    private readonly ProjectTrackerResolver _tracker;

    public GetBacklogHandler(IProjectAccess access, ProjectTrackerResolver tracker)
    {
        _access = access;
        _tracker = tracker;
    }

    public async Task<Result<BacklogDto>> HandleAsync(GetBacklogQuery query, CancellationToken ct)
    {
        var member = await _access.RequireMemberAsync(query.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        var resolved = await _tracker.ResolveBacklogAsync(query.ProjectId, ct);
        if (resolved.IsFailure)
        {
            return resolved.Error!;
        }

        var tracker = resolved.Value;
        var scope = query.Scope == GetBacklogValidator.ActiveSprintScopeName ? BacklogScope.ActiveSprint : BacklogScope.Backlog;
        if (scope == BacklogScope.ActiveSprint && !tracker.Adapter.Capabilities.SupportsSprints)
        {
            return TrackerErrors.SprintScopeUnsupported();
        }

        var search = new BacklogQuery(
            scope,
            string.IsNullOrWhiteSpace(query.Text) ? null : query.Text.Trim(),
            query.Offset ?? 0,
            query.Limit ?? GetBacklogValidator.DefaultLimit);

        var page = await tracker.Adapter.SearchOpenIssuesAsync(tracker.Connection, tracker.ProjectKey, search, ct);
        if (page.IsFailure)
        {
            return page.Error!;
        }

        var items = page.Value.Issues
            .Select(issue => new BacklogIssueDto(
                issue.Key,
                issue.Summary,
                BacklogTracker.Clip(issue.DescriptionPlain, CreateForecastValidator.MaxDescriptionLength),
                issue.IssueType,
                issue.Components,
                issue.Labels,
                issue.OriginalEstimateMinutes,
                issue.Status,
                issue.SprintName,
                issue.Position))
            .ToList();

        return new BacklogDto(items, search.Offset, search.Limit, page.Value.HasMore);
    }
}
