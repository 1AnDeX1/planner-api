using FluentValidation;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Issues;

namespace Planner.Application.Features.Issues;

/// <summary>An issue found by "add an analog". Says nothing about who worked on it.</summary>
public sealed record IssueSearchItemDto(
    Guid IssueId,
    string Key,
    string Title,
    string IssueType,
    DateTimeOffset CompletedAt,
    int TargetMinutes,
    TargetSource TargetSource,
    string Url);

/// <summary>A usable issue with its target time and where it comes from. Never carries the assignee or any account.</summary>
public sealed record IssueDetailsDto(
    Guid Id,
    string Key,
    string Title,
    string Description,
    bool DescriptionTruncated,
    string IssueType,
    string? Priority,
    IReadOnlyList<string> Components,
    IReadOnlyList<string> Labels,
    int? Complexity,
    decimal? StoryPoints,
    int? OriginalEstimateMinutes,
    int? TimeSpentMinutes,
    int TargetMinutes,
    TargetSource TargetSource,
    DateTimeOffset CreatedAt,
    DateTimeOffset CompletedAt,
    string Url,
    string? Resolution);

/// <param name="Q">The text to search for: 2 to 100 characters.</param>
/// <param name="Limit">How many issues at most: 1 to 20, 10 when not given.</param>
public sealed record SearchIssuesQuery(Guid ProjectId, string? Q, int? Limit) : IQuery<IReadOnlyList<IssueSearchItemDto>>;

public sealed class SearchIssuesValidator : AbstractValidator<SearchIssuesQuery>
{
    public const int MinQueryLength = 2;
    public const int MaxQueryLength = 100;
    public const int MaxLimit = 20;

    public SearchIssuesValidator()
    {
        RuleFor(x => x.Q)
            .Cascade(CascadeMode.Stop)
            .NotNull().WithErrorCode("required")
            .Must(q => q!.Trim().Length >= MinQueryLength).WithErrorCode("too_short")
            .Must(q => q!.Trim().Length <= MaxQueryLength).WithErrorCode("too_long");

        RuleFor(x => x.Limit)
            .Must(limit => limit is >= 1 and <= MaxLimit).WithErrorCode("out_of_range")
            .When(x => x.Limit is not null);
    }
}

/// <summary>Searches the usable history of the project, for any member.</summary>
public sealed class SearchIssuesHandler : IQueryHandler<SearchIssuesQuery, IReadOnlyList<IssueSearchItemDto>>
{
    public const int DefaultLimit = 10;

    private readonly IProjectAccess _access;
    private readonly IIssueQueries _issues;

    public SearchIssuesHandler(IProjectAccess access, IIssueQueries issues)
    {
        _access = access;
        _issues = issues;
    }

    public async Task<Result<IReadOnlyList<IssueSearchItemDto>>> HandleAsync(SearchIssuesQuery query, CancellationToken ct)
    {
        var member = await _access.RequireMemberAsync(query.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        var found = await _issues.SearchEligibleAsync(query.ProjectId, query.Q!.Trim(), query.Limit ?? DefaultLimit, ct);
        return Result.Success(found);
    }
}

public sealed record GetIssueQuery(Guid ProjectId, Guid IssueId) : IQuery<IssueDetailsDto>;

/// <summary>An issue of the project that can be an analog: anything else is "not found" (the same answer for a foreign or unusable issue).</summary>
public sealed class GetIssueHandler : IQueryHandler<GetIssueQuery, IssueDetailsDto>
{
    public const string NotFoundCode = "issue.not_found";

    private readonly IProjectAccess _access;
    private readonly IIssueQueries _issues;

    public GetIssueHandler(IProjectAccess access, IIssueQueries issues)
    {
        _access = access;
        _issues = issues;
    }

    public async Task<Result<IssueDetailsDto>> HandleAsync(GetIssueQuery query, CancellationToken ct)
    {
        var member = await _access.RequireMemberAsync(query.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        var details = await _issues.GetDetailsAsync(query.ProjectId, query.IssueId, ct);
        return details is null ? Error.NotFound(NotFoundCode) : details;
    }
}
