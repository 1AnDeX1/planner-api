using FluentValidation;
using Planner.Application.Abstractions.Forecasting;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Auditing;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Issues;
using Planner.Domain.Predictions;

namespace Planner.Application.Features.Forecasts;

/// <summary>A forecast for a new issue. <paramref name="Title"/> and <paramref name="IssueType"/> are required: the type is a hard filter.</summary>
public sealed record CreateForecastCommand(
    Guid ProjectId,
    string? Title,
    string? Description,
    string? IssueType,
    IReadOnlyList<string>? Components,
    IReadOnlyList<string>? Labels,
    int? UserEstimateMinutes) : ICommand<ForecastDto>;

public sealed class CreateForecastValidator : AbstractValidator<CreateForecastCommand>
{
    public const int MaxTitleLength = 300;
    public const int MaxDescriptionLength = 20_000;
    public const int MaxIssueTypeLength = 100;
    public const int MaxItems = 20;
    public const int MaxItemLength = 100;
    public const int MaxEstimateMinutes = 600_000;

    public CreateForecastValidator()
    {
        RuleFor(x => x.Title)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithErrorCode("required")
            .MaximumLength(MaxTitleLength).WithErrorCode("too_long");

        RuleFor(x => x.Description).MaximumLength(MaxDescriptionLength).WithErrorCode("too_long");
        RuleFor(x => x.IssueType)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithErrorCode("required")
            .MaximumLength(MaxIssueTypeLength).WithErrorCode("too_long");

        RuleFor(x => x.Components).Must(HaveFewItems).WithErrorCode("too_many");
        RuleFor(x => x.Components).Must(HaveShortItems).WithErrorCode("item_too_long");
        RuleFor(x => x.Labels).Must(HaveFewItems).WithErrorCode("too_many");
        RuleFor(x => x.Labels).Must(HaveShortItems).WithErrorCode("item_too_long");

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
public sealed class CreateForecastHandler : ICommandHandler<CreateForecastCommand, ForecastDto>
{
    private readonly IProjectAccess _access;
    private readonly IProjectQueries _projects;
    private readonly IHistoryProvider _history;
    private readonly ForecastCalculator _calculator;
    private readonly IPredictionRepository _predictions;
    private readonly ForecastDtoMapper _mapper;
    private readonly IAuditLog _audit;
    private readonly TimeProvider _timeProvider;

    public CreateForecastHandler(
        IProjectAccess access,
        IProjectQueries projects,
        IHistoryProvider history,
        ForecastCalculator calculator,
        IPredictionRepository predictions,
        ForecastDtoMapper mapper,
        IAuditLog audit,
        TimeProvider timeProvider)
    {
        _access = access;
        _projects = projects;
        _history = history;
        _calculator = calculator;
        _predictions = predictions;
        _mapper = mapper;
        _audit = audit;
        _timeProvider = timeProvider;
    }

    public async Task<Result<ForecastDto>> HandleAsync(CreateForecastCommand command, CancellationToken ct)
    {
        var member = await _access.RequireMemberAsync(command.ProjectId, ct);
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
            command.UserEstimateMinutes);

        var now = Prediction.ToStoredPrecision(_timeProvider.GetUtcNow());
        var parameters = await _projects.GetForecastParametersAsync(command.ProjectId, ct);
        var snapshot = await _history.GetAsync(command.ProjectId, ct);

        var result = await _calculator.CalculateAsync(
            snapshot,
            input,
            parameters,
            now,
            excluded: new HashSet<Guid>(),
            forced: new HashSet<Guid>(),
            storedConcepts: null,
            mayAskTheService: true,
            storedFallback: null,
            ct);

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
        _predictions.Add(prediction);

        _audit.Record(new AuditRecord(
            AuditActions.PredictionCreated,
            command.ProjectId,
            "prediction",
            prediction.Id.ToString(),
            Details(result)));

        return await _mapper.MapAsync(prediction, ct);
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
