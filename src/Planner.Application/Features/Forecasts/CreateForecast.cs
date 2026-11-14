using FluentValidation;
using Planner.Application.Abstractions.Forecasting;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Auditing;
using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Issues;
using Planner.Domain.Predictions;

namespace Planner.Application.Features.Forecasts;

/// <summary>A forecast for a new issue. Only <paramref name="Title"/> is required.</summary>
public sealed record CreateForecastCommand(
    Guid ProjectId,
    string? Title,
    string? Description,
    string? IssueType,
    IReadOnlyList<string>? Components,
    IReadOnlyList<string>? Labels,
    int? Complexity,
    int? UserEstimateMinutes) : ICommand<ForecastDto>;

public sealed class CreateForecastValidator : AbstractValidator<CreateForecastCommand>
{
    public const int MaxTitleLength = 300;
    public const int MaxDescriptionLength = 20_000;
    public const int MaxIssueTypeLength = 100;
    public const int MaxItems = 20;
    public const int MaxItemLength = 100;
    public const int MinComplexity = 1;
    public const int MaxComplexity = 10;
    public const int MaxEstimateMinutes = 600_000;

    public CreateForecastValidator()
    {
        RuleFor(x => x.Title)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithErrorCode("required")
            .MaximumLength(MaxTitleLength).WithErrorCode("too_long");

        RuleFor(x => x.Description).MaximumLength(MaxDescriptionLength).WithErrorCode("too_long");
        RuleFor(x => x.IssueType).MaximumLength(MaxIssueTypeLength).WithErrorCode("too_long");

        RuleFor(x => x.Components).Must(HaveFewItems).WithErrorCode("too_many");
        RuleFor(x => x.Components).Must(HaveShortItems).WithErrorCode("item_too_long");
        RuleFor(x => x.Labels).Must(HaveFewItems).WithErrorCode("too_many");
        RuleFor(x => x.Labels).Must(HaveShortItems).WithErrorCode("item_too_long");

        RuleFor(x => x.Complexity).InclusiveBetween(MinComplexity, MaxComplexity).WithErrorCode("out_of_range");
        RuleFor(x => x.UserEstimateMinutes).InclusiveBetween(1, MaxEstimateMinutes).WithErrorCode("out_of_range");
    }

    private static bool HaveFewItems(IReadOnlyList<string>? items) => items is null || items.Count <= MaxItems;

    private static bool HaveShortItems(IReadOnlyList<string>? items)
        => items is null || items.All(item => item is null || item.Length <= MaxItemLength);
}

/// <summary>
/// Makes a forecast with the current history and the project's parameters and saves it with its analogs. A refusal of the engine is
/// a successful answer. The audit log gets the outcome and never the text of the issue.
/// </summary>
public sealed class CreateForecastHandler(
    IProjectAccess access,
    IProjectQueries projects,
    IHistoryProvider history,
    IForecastEngine engine,
    IPredictionRepository predictions,
    ForecastDtoMapper mapper,
    IAuditLog audit,
    TimeProvider timeProvider) : ICommandHandler<CreateForecastCommand, ForecastDto>
{
    public async Task<Result<ForecastDto>> HandleAsync(CreateForecastCommand command, CancellationToken ct)
    {
        var member = await access.RequireMemberAsync(command.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        var input = new PredictionInput(
            command.Title!.Trim(),
            string.IsNullOrWhiteSpace(command.Description) ? null : command.Description,
            FeatureNormalizer.NormalizeType(command.IssueType),
            ForecastSupport.Sorted(FeatureNormalizer.NormalizeSet(command.Components)),
            ForecastSupport.Sorted(FeatureNormalizer.NormalizeSet(command.Labels)),
            command.Complexity,
            command.UserEstimateMinutes);

        var now = Prediction.ToStoredPrecision(timeProvider.GetUtcNow());
        var parameters = await projects.GetForecastParametersAsync(command.ProjectId, ct);
        var snapshot = await history.GetAsync(command.ProjectId, ct);

        var result = engine.Run(ForecastSupport.RequestFor(input, now), snapshot, parameters);

        var prediction = Prediction.Create(
            command.ProjectId,
            member.Value.UserId,
            input,
            parameters,
            snapshot.IndexVersion,
            now,
            result,
            new Dictionary<Guid, ExclusionInfo>(),
            now);
        predictions.Add(prediction);

        audit.Record(new AuditRecord(
            AuditActions.PredictionCreated,
            command.ProjectId,
            "prediction",
            prediction.Id.ToString(),
            Details(result)));

        return await mapper.MapAsync(prediction, ct);
    }

    // The outcome only: never the title, the description or the input (the domain refuses such keys).
    private static Dictionary<string, object?> Details(ForecastResult result)
    {
        var details = new Dictionary<string, object?>
        {
            ["status"] = ForecastSupport.Camel(result.Status),
            ["engine"] = result.Engine,
        };

        if (result.Status == ForecastStatus.Ok)
        {
            details["p50Minutes"] = result.P50Minutes;
        }
        else
        {
            details["abstainReason"] = ForecastSupport.Camel(result.AbstainReason!.Value);
        }

        return details;
    }
}
