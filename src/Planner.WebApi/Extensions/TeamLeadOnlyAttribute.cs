namespace Planner.WebApi.Extensions;

/// <summary>
/// Marks an operation that only a team lead of the project may call. It changes nothing at run time (the role is checked in the use case,
/// see docs/architecture.md); it is metadata for the OpenAPI document, which then lists <c>403</c> for the operation.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class TeamLeadOnlyAttribute : Attribute;
