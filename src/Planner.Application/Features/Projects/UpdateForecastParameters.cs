using System.Text.Json;
using Planner.Application.Abstractions.Forecasting;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Auditing;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;

namespace Planner.Application.Features.Projects;

/// <summary>
/// The keys of a partial update, as sent. A key that is absent stays as it is; a key that is present with <c>null</c> is a wrong value.
/// So the values keep their JSON kind instead of being turned into a model with defaults.
/// </summary>
public sealed record ForecastParametersPatch(IReadOnlyDictionary<string, JsonElement> Values)
{
    public static ForecastParametersPatch Empty { get; } = new(new Dictionary<string, JsonElement>());
}

/// <remarks>Not transactional by the decorator: the handler runs its own unit of work, so that the extraction job is queued only after the change is committed.</remarks>
public sealed record UpdateForecastParametersCommand(Guid ProjectId, ForecastParametersPatch? Patch) : ICommand<ForecastParametersUpdateDto>, INonTransactionalCommand;

/// <summary>All the parameters (docs/DATABASE.md 4.3.1); every one of them changes what the engine does.</summary>
public sealed record ForecastParametersUpdateDto : ForecastParametersDto
{
    public ForecastParametersUpdateDto(ForecastParametersDto parameters)
        : base(parameters)
    {
    }
}

/// <summary>
/// Merges the keys sent into the parameters of the project. Every problem of the body is reported at once (unknown key, wrong type,
/// out of range, cross-field rules); nothing is applied unless all is well. No change means no version, no audit entry. A change raises
/// the index version (the history cache is dropped) and is audited as the changed keys with their old and new values.
/// Forecasts made before keep the parameters they were made with.
/// </summary>
public sealed class UpdateForecastParametersHandler : ICommandHandler<UpdateForecastParametersCommand, ForecastParametersUpdateDto>
{
    /// <summary>The code of the refusal to switch to <c>claude</c> while no key is configured.</summary>
    public const string TextModeUnavailableCode = "project.text_mode_unavailable";

    private static readonly Dictionary<string, ParameterField> ByName =
        ForecastParameterFields.All.ToDictionary(field => field.Name, StringComparer.Ordinal);

    private readonly IProjectAccess _access;
    private readonly IProjectRepository _projects;
    private readonly IAuditLog _audit;
    private readonly TimeProvider _timeProvider;
    private readonly ITextConceptExtractor _concepts;
    private readonly IConceptIndexScheduler _conceptIndex;
    private readonly IForecastModelWarmer _modelWarmer;
    private readonly IUnitOfWork _unitOfWork;

    public UpdateForecastParametersHandler(
        IProjectAccess access,
        IProjectRepository projects,
        IAuditLog audit,
        TimeProvider timeProvider,
        ITextConceptExtractor concepts,
        IConceptIndexScheduler conceptIndex,
        IForecastModelWarmer modelWarmer,
        IUnitOfWork unitOfWork)
    {
        _access = access;
        _projects = projects;
        _audit = audit;
        _timeProvider = timeProvider;
        _concepts = concepts;
        _conceptIndex = conceptIndex;
        _modelWarmer = modelWarmer;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<ForecastParametersUpdateDto>> HandleAsync(UpdateForecastParametersCommand command, CancellationToken ct)
    {
        var switchedToClaude = false;
        var changed = false;
        var result = await _unitOfWork.ExecuteAsync(
            async token =>
            {
                var updated = await UpdateAsync(command, token);
                switchedToClaude = updated.Switched;
                changed = updated.Changed;
                return updated.Result;
            },
            ct);

        // Switching to claude starts the extraction of the concepts of the history; the change is committed by now.
        if (result.IsSuccess && switchedToClaude)
        {
            _conceptIndex.Request(command.ProjectId);
        }

        // Any change of the parameters raises the index version, so the cached model is no longer the one a forecast needs: build the new one now.
        if (result.IsSuccess && changed)
        {
            _modelWarmer.Request(command.ProjectId);
        }

        return result;
    }

    private async Task<(Result<ForecastParametersUpdateDto> Result, bool Switched, bool Changed)> UpdateAsync(UpdateForecastParametersCommand command, CancellationToken ct)
    {
        var teamLead = await _access.RequireTeamLeadAsync(command.ProjectId, ct);
        if (teamLead.IsFailure)
        {
            return (teamLead.Error!, false, false);
        }

        var project = await _projects.GetAsync(command.ProjectId, ct);
        if (project is null)
        {
            return (Error.NotFound("project.not_found"), false, false);
        }

        var current = project.ForecastParameters;
        var errors = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var merged = Merge(current, (command.Patch ?? ForecastParametersPatch.Empty).Values, errors);

        // The merged value is validated even when some keys were rejected (they keep their current, valid value), so that all problems come at once.
        foreach (var violation in merged.Validate())
        {
            AddError(errors, violation.Field, violation.Code);
        }

        if (errors.Count > 0)
        {
            return (
                Error.Validation(
                    "validation.failed",
                    errors.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.Ordinal)),
                false,
                false);
        }

        // The mode of the text is switched on only when it can work: without a key there is nothing to extract the concepts with.
        if (merged.TextMode == TextMode.Claude && current.TextMode != TextMode.Claude && !_concepts.IsConfigured)
        {
            return (
                Error.Validation(TextModeUnavailableCode, new Dictionary<string, string[]> { ["textMode"] = ["unavailable"] }),
                false,
                false);
        }

        var changes = Diff(current, merged);
        var changed = changes.Count > 0 && project.ChangeForecastParameters(merged, _timeProvider.GetUtcNow());
        if (changed)
        {
            _audit.Record(new AuditRecord(
                AuditActions.ParametersChanged,
                project.Id,
                "project",
                project.Id.ToString(),
                new Dictionary<string, object?> { ["changes"] = changes }));
        }

        return (
            new ForecastParametersUpdateDto(ForecastParametersDto.From(project.ForecastParameters)),
            current.TextMode != TextMode.Claude && merged.TextMode == TextMode.Claude,
            changed);
    }

    private static ForecastParameters Merge(
        ForecastParameters current,
        IReadOnlyDictionary<string, JsonElement> values,
        Dictionary<string, List<string>> errors)
    {
        var merged = current;

        foreach (var (key, value) in values)
        {
            if (!ByName.TryGetValue(key, out var field))
            {
                AddError(errors, key, "unknown");
            }
            else if (TryRead(field.Kind, value, out var parsed))
            {
                merged = field.Set(merged, parsed);
            }
            else
            {
                AddError(errors, key, "invalid");
            }
        }

        return merged;
    }

    private static bool TryRead(ParameterKind kind, JsonElement value, out object? parsed)
    {
        parsed = null;
        switch (kind)
        {
            case ParameterKind.Integer when value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var integer):
                parsed = integer;
                return true;
            case ParameterKind.Long when value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var big):
                parsed = big;
                return true;
            case ParameterKind.Number when value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number):
                parsed = number;
                return true;
            case ParameterKind.TextMode when value.ValueKind == JsonValueKind.String:
                foreach (var candidate in Enum.GetValues<TextMode>())
                {
                    if (string.Equals(ForecastParameters.TextModeName(candidate), value.GetString(), StringComparison.Ordinal))
                    {
                        parsed = candidate;
                        return true;
                    }
                }

                return false;
            default:
                return false;
        }
    }

    private static List<Dictionary<string, object?>> Diff(ForecastParameters before, ForecastParameters after)
    {
        var changes = new List<Dictionary<string, object?>>();

        foreach (var field in ForecastParameterFields.All)
        {
            AddChange(changes, field.Name, field.Get(before), field.Get(after));
        }

        return changes;
    }

    private static void AddChange(List<Dictionary<string, object?>> changes, string key, object? from, object? to)
    {
        if (!Equals(from, to))
        {
            changes.Add(new Dictionary<string, object?> { ["key"] = key, ["from"] = from, ["to"] = to });
        }
    }

    private static void AddError(Dictionary<string, List<string>> errors, string field, string code)
    {
        if (!errors.TryGetValue(field, out var codes))
        {
            errors[field] = codes = [];
        }

        if (!codes.Contains(code))
        {
            codes.Add(code);
        }
    }
}
