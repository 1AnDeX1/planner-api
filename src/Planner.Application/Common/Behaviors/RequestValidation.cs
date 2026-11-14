using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;

namespace Planner.Application.Common.Behaviors;

/// <summary>Shared by the command and query validation decorators.</summary>
internal static class RequestValidation
{
    public const string FailedCode = "validation.failed";

    /// <summary>Runs all validators; returns null when the request is valid.</summary>
    public static async Task<Error?> ValidateAsync<TRequest>(
        IReadOnlyCollection<IValidator<TRequest>> validators,
        TRequest request,
        CancellationToken ct)
    {
        if (validators.Count == 0)
        {
            return null;
        }

        var failures = new List<ValidationFailure>();
        foreach (var validator in validators)
        {
            var result = await validator.ValidateAsync(request, ct);
            failures.AddRange(result.Errors);
        }

        if (failures.Count == 0)
        {
            return null;
        }

        // Field names are camelCase; values are error codes set via .WithErrorCode(...), never texts.
        var fields = failures
            .GroupBy(f => ToCamelCasePath(f.PropertyName))
            .ToDictionary(
                g => g.Key,
                g => g.Select(f => f.ErrorCode).Distinct().ToArray());

        return Error.Validation(FailedCode, fields);
    }

    /// <summary>"Items[0].Name" becomes "items[0].name" (the same convention as the JSON serializer).</summary>
    internal static string ToCamelCasePath(string propertyName)
        => string.Join('.', propertyName.Split('.').Select(JsonNamingPolicy.CamelCase.ConvertName));
}
