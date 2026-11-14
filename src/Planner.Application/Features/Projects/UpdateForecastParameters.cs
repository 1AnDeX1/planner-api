using System.Text.Json;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Auditing;
using Planner.Domain.Projects;

namespace Planner.Application.Features.Projects;

/// <summary>
/// The keys of a partial update, as sent. A key that is absent stays as it is; a key that is present with <c>null</c> is a value
/// (only <c>tauDays: null</c> is one: no decay). So the values keep their JSON kind instead of being turned into a model with defaults.
/// </summary>
public sealed record ForecastParametersPatch(IReadOnlyDictionary<string, JsonElement> Values)
{
    public static ForecastParametersPatch Empty { get; } = new(new Dictionary<string, JsonElement>());
}

public sealed record UpdateForecastParametersCommand(Guid ProjectId, ForecastParametersPatch? Patch) : ICommand<ForecastParametersUpdateDto>;

/// <summary>All the parameters (docs/DATABASE.md 4.3.1) and, for information, the keys that change what the current engine does.</summary>
public sealed record ForecastParametersUpdateDto : ForecastParametersDto
{
    public ForecastParametersUpdateDto(ForecastParametersDto parameters, IReadOnlyList<string> activeInCurrentEngine)
        : base(parameters)
    {
        ActiveInCurrentEngine = activeInCurrentEngine;
    }

    public IReadOnlyList<string> ActiveInCurrentEngine { get; init; }
}

/// <summary>
/// Merges the keys sent into the parameters of the project. Every problem of the body is reported at once (unknown key, wrong type,
/// out of range, cross-field rules); nothing is applied unless all is well. No change means no version, no audit entry. A change raises
/// the index version (the history cache is dropped) and is audited as the changed keys with their old and new values.
/// Forecasts made before keep the parameters they were made with.
/// </summary>
public sealed class UpdateForecastParametersHandler(
    IProjectAccess access,
    IProjectRepository projects,
    IAuditLog audit,
    TimeProvider timeProvider) : ICommandHandler<UpdateForecastParametersCommand, ForecastParametersUpdateDto>
{
    private static readonly Dictionary<string, ParameterField> FlatByName =
        ForecastParameterFields.Flat.ToDictionary(field => field.Name, StringComparer.Ordinal);

    private static readonly Dictionary<string, ParameterField> OmegaByName =
        ForecastParameterFields.Omega.ToDictionary(field => field.Name, StringComparer.Ordinal);

    public async Task<Result<ForecastParametersUpdateDto>> HandleAsync(UpdateForecastParametersCommand command, CancellationToken ct)
    {
        var teamLead = await access.RequireTeamLeadAsync(command.ProjectId, ct);
        if (teamLead.IsFailure)
        {
            return teamLead.Error!;
        }

        var project = await projects.GetAsync(command.ProjectId, ct);
        if (project is null)
        {
            return Error.NotFound("project.not_found");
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
            return Error.Validation(
                "validation.failed",
                errors.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.Ordinal));
        }

        var changes = Diff(current, merged);
        if (changes.Count > 0 && project.ChangeForecastParameters(merged, timeProvider.GetUtcNow()))
        {
            audit.Record(new AuditRecord(
                AuditActions.ParametersChanged,
                project.Id,
                "project",
                project.Id.ToString(),
                new Dictionary<string, object?> { ["changes"] = changes }));
        }

        return new ForecastParametersUpdateDto(ForecastParametersDto.From(project.ForecastParameters), ForecastParameterFields.ActiveInCurrentEngine);
    }

    private static ForecastParameters Merge(
        ForecastParameters current,
        IReadOnlyDictionary<string, JsonElement> values,
        Dictionary<string, List<string>> errors)
    {
        var merged = current;

        foreach (var (key, value) in values)
        {
            if (key == ForecastParameterFields.OmegaKey)
            {
                merged = MergeOmega(merged, value, errors);
            }
            else if (!FlatByName.TryGetValue(key, out var field))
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

    private static ForecastParameters MergeOmega(ForecastParameters merged, JsonElement value, Dictionary<string, List<string>> errors)
    {
        // "omega": null (or anything but an object) would erase the weights; it is a wrong value, not a request to reset them.
        if (value.ValueKind != JsonValueKind.Object)
        {
            AddError(errors, ForecastParameterFields.OmegaKey, "invalid");
            return merged;
        }

        foreach (var property in value.EnumerateObject())
        {
            var path = $"{ForecastParameterFields.OmegaKey}.{property.Name}";
            if (!OmegaByName.TryGetValue(property.Name, out var field))
            {
                AddError(errors, path, "unknown");
            }
            else if (TryRead(field.Kind, property.Value, out var parsed))
            {
                merged = field.Set(merged, parsed);
            }
            else
            {
                AddError(errors, path, "invalid");
            }
        }

        return merged;
    }

    private static bool TryRead(ParameterKind kind, JsonElement value, out object? parsed)
    {
        parsed = null;
        switch (kind)
        {
            case ParameterKind.NullableInteger when value.ValueKind == JsonValueKind.Null:
                return true;
            case ParameterKind.Integer or ParameterKind.NullableInteger
                when value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var integer):
                parsed = integer;
                return true;
            case ParameterKind.Number when value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number):
                parsed = number;
                return true;
            default:
                return false;
        }
    }

    private static List<Dictionary<string, object?>> Diff(ForecastParameters before, ForecastParameters after)
    {
        var changes = new List<Dictionary<string, object?>>();

        foreach (var field in ForecastParameterFields.Flat)
        {
            AddChange(changes, field.Name, field.Get(before), field.Get(after));
        }

        foreach (var field in ForecastParameterFields.Omega)
        {
            AddChange(changes, $"{ForecastParameterFields.OmegaKey}.{field.Name}", field.Get(before), field.Get(after));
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
