using FluentValidation;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;

namespace Planner.Application.Features.Forecasts;

/// <summary>A forecast for a new issue. <paramref name="Title"/> and <paramref name="IssueType"/> are required: the type is a hard filter.</summary>
/// <param name="ConfidentInTask">
/// "I am confident in the task" (plan 20): true compares the new issue with the completed issues as they are now (variant <c>final</c>), false (the
/// default) with the issues as they were at creation (variant <c>creation</c>). No condition on the length of the description: the choice is the user's.
/// </param>
public sealed record CreateForecastCommand(
    Guid ProjectId,
    string? Title,
    string? Description,
    string? IssueType,
    IReadOnlyList<string>? Components,
    IReadOnlyList<string>? Labels,
    int? UserEstimateMinutes,
    bool ConfidentInTask = false) : ICommand<ForecastDto>;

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
/// Makes a forecast with the current history and the project's parameters and saves it with its analogs (<see cref="ForecastFactory"/>, the
/// same way as for an issue of the backlog). A refusal of the engine is a successful answer.
/// </summary>
public sealed class CreateForecastHandler : ICommandHandler<CreateForecastCommand, ForecastDto>
{
    private readonly IProjectAccess _access;
    private readonly ForecastFactory _forecasts;
    private readonly ForecastDtoMapper _mapper;

    public CreateForecastHandler(IProjectAccess access, ForecastFactory forecasts, ForecastDtoMapper mapper)
    {
        _access = access;
        _forecasts = forecasts;
        _mapper = mapper;
    }

    public async Task<Result<ForecastDto>> HandleAsync(CreateForecastCommand command, CancellationToken ct)
    {
        var member = await _access.RequireMemberAsync(command.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        var draft = new ForecastDraft(
            command.Title!,
            command.Description,
            command.IssueType,
            command.Components,
            command.Labels,
            command.UserEstimateMinutes,
            command.ConfidentInTask);

        var prepared = await _forecasts.PrepareAsync(command.ProjectId, member.Value.UserId, draft, ct);
        _forecasts.Save(prepared);

        return await _mapper.MapAsync(prepared.Prediction, ct);
    }
}
