using FluentValidation;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;

namespace Planner.Application.Features.Forecasts;

/// <summary>
/// The export of the caller's own forecasts. The filters are those of the page "my forecasts": <paramref name="Filter"/> is <c>all</c>
/// (the default), <c>withFact</c>, <c>unlinked</c> or <c>abstained</c>; <paramref name="Search"/> is looked for in the title and in the key
/// of the linked issue, whatever the case; <paramref name="From"/> (included) and <paramref name="To"/> (excluded) bound the moment of
/// creation. <paramref name="Format"/> is <c>csv</c>, the only one.
/// </summary>
public sealed record ExportForecastsQuery(
    Guid ProjectId,
    string? Format,
    string? Filter,
    string? Search,
    DateTimeOffset? From,
    DateTimeOffset? To) : IQuery<ForecastExportDto>;

/// <summary>The file and the name it should be saved under.</summary>
public sealed record ForecastExportDto(string FileName, byte[] Content);

/// <summary>The API spelling of <see cref="ForecastListFilter"/>.</summary>
public static class ForecastListFilters
{
    public static bool TryParse(string? text, out ForecastListFilter filter)
    {
        (var known, filter) = text switch
        {
            null or "all" => (true, ForecastListFilter.All),
            "withFact" => (true, ForecastListFilter.WithFact),
            "unlinked" => (true, ForecastListFilter.Unlinked),
            "abstained" => (true, ForecastListFilter.Abstained),
            _ => (false, default(ForecastListFilter)),
        };
        return known;
    }
}

public sealed class ExportForecastsValidator : AbstractValidator<ExportForecastsQuery>
{
    public const string CsvFormat = "csv";

    public const int MaxSearchLength = 200;

    public ExportForecastsValidator()
    {
        RuleFor(x => x.Format).Must(format => format is null or CsvFormat).WithErrorCode("invalid");
        RuleFor(x => x.Filter).Must(filter => ForecastListFilters.TryParse(filter, out _)).WithErrorCode("invalid");
        RuleFor(x => x.Search).Must(search => search is null || search.Trim().Length <= MaxSearchLength).WithErrorCode("too_long");
    }
}

/// <summary>The caller's own forecasts in the project as a file, newest first. The user comes from the token, never from the request.</summary>
public sealed class ExportForecastsHandler : IQueryHandler<ExportForecastsQuery, ForecastExportDto>
{
    private readonly IProjectAccess _access;
    private readonly IPredictionQueries _queries;
    private readonly TimeProvider _timeProvider;

    public ExportForecastsHandler(IProjectAccess access, IPredictionQueries queries, TimeProvider timeProvider)
    {
        _access = access;
        _queries = queries;
        _timeProvider = timeProvider;
    }

    public async Task<Result<ForecastExportDto>> HandleAsync(ExportForecastsQuery query, CancellationToken ct)
    {
        var member = await _access.RequireMemberAsync(query.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        if (!ForecastListFilters.TryParse(query.Filter, out var filter))
        {
            return Error.Validation("validation.failed", new Dictionary<string, string[]> { ["filter"] = ["invalid"] });
        }

        var search = query.Search?.Trim();
        var criteria = new ForecastExportCriteria(
            filter,
            string.IsNullOrEmpty(search) ? null : search,
            query.From?.ToUniversalTime(),
            query.To?.ToUniversalTime());
        var rows = await _queries.ListForExportAsync(query.ProjectId, member.Value.UserId, criteria, ct);

        var today = _timeProvider.GetUtcNow().UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        return new ForecastExportDto($"forecasts-{today}.csv", ForecastCsv.Write(rows));
    }
}
