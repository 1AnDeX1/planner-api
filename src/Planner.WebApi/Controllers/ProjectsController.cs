using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Planner.WebApi.Extensions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Planner.Application.Common;
using Planner.Application.Features.Projects;
using Planner.WebApi.Contracts.Projects;
using Planner.WebApi.Mapping;

namespace Planner.WebApi.Controllers;

/// <summary>Projects the caller belongs to, and the settings a team lead confirms right after linking one.</summary>
[Route("projects")]
public sealed class ProjectsController : ApiControllerBase
{
    /// <summary>Links a project of one of the caller's connections to Planner. The caller becomes its team lead.</summary>
    [HttpPost(Name = "createProject")]
    [ProducesResponseType<ProjectDto>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(
        [FromBody] CreateProjectRequest request,
        [FromServices] ICommandHandler<CreateProjectCommand, ProjectDto> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new CreateProjectCommand(request.ConnectionId, request.ExternalProjectId), ct)).ToCreatedResult(this);

    /// <summary>The projects the caller belongs to, by name.</summary>
    [HttpGet(Name = "listProjects")]
    [ProducesResponseType<PagedResult<ProjectDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromServices] IQueryHandler<ListProjectsQuery, PagedResult<ProjectDto>> handler,
        CancellationToken ct,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20)
        => (await handler.HandleAsync(new ListProjectsQuery(page, pageSize), ct)).ToActionResult(this);

    [HttpGet("{id:guid}", Name = "getProject")]
    [ProducesResponseType<ProjectDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(
        Guid id,
        [FromServices] IQueryHandler<GetProjectQuery, ProjectDto> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new GetProjectQuery(id), ct)).ToActionResult(this);

    /// <summary>The statuses of the project with their roles and the role suggested by the system. Team leads only.</summary>
    [TeamLeadOnly]
    [HttpGet("{id:guid}/statuses", Name = "listProjectStatuses")]
    [ProducesResponseType<IReadOnlyList<ProjectStatusDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListStatuses(
        Guid id,
        [FromServices] IQueryHandler<ListProjectStatusesQuery, IReadOnlyList<ProjectStatusDto>> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new ListProjectStatusesQuery(id), ct)).ToActionResult(this);

    /// <summary>Confirms or changes the role of some statuses. Team leads only; at least one status must stay <c>inWork</c>.</summary>
    [TeamLeadOnly]
    [HttpPut("{id:guid}/status-mapping", Name = "updateStatusMapping")]
    [ProducesResponseType<StatusMappingResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateStatusMapping(
        Guid id,
        [FromBody] UpdateStatusMappingRequest request,
        [FromServices] ICommandHandler<UpdateStatusMappingCommand, StatusMappingResult> handler,
        CancellationToken ct)
    {
        var changes = request.Statuses?.Select(status => new StatusRoleChange(status?.StatusId, status?.Role)).ToArray();
        return (await handler.HandleAsync(new UpdateStatusMappingCommand(id, changes), ct)).ToActionResult(this);
    }

    /// <summary>Replaces the working calendar of the project. Team leads only.</summary>
    [TeamLeadOnly]
    [HttpPut("{id:guid}/calendar", Name = "updateCalendar")]
    [ProducesResponseType<ProjectDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateCalendar(
        Guid id,
        [FromBody] UpdateCalendarRequest request,
        [FromServices] ICommandHandler<UpdateCalendarCommand, ProjectDto> handler,
        CancellationToken ct)
    {
        var hours = request.WorkHours?.Select(item => new WorkHoursInput(item?.From, item?.To)).ToArray();
        var command = new UpdateCalendarCommand(id, request.TimeZone, request.WorkDays, hours, request.Holidays);
        return (await handler.HandleAsync(command, ct)).ToActionResult(this);
    }

    /// <summary>
    /// Replaces the rules that turn story points into a complexity level 1..10 (source becomes <c>manual</c>). Team leads only. Gaps between
    /// ranges are allowed: story points outside every range have no complexity. The same rules again change nothing. A change raises
    /// <c>version</c> and the stored issues get their complexity again in the background (a <c>recompute</c> run of <c>GET /projects/{id}/sync-runs</c>);
    /// active time is not affected and the tracker is not called.
    /// </summary>
    [TeamLeadOnly]
    [HttpPut("{id:guid}/complexity-mapping", Name = "updateComplexityMapping")]
    [ProducesResponseType<ComplexityMappingUpdateDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateComplexityMapping(
        Guid id,
        [FromBody] UpdateComplexityMappingRequest request,
        [FromServices] ICommandHandler<UpdateComplexityMappingCommand, ComplexityMappingUpdateDto> handler,
        CancellationToken ct)
    {
        var rules = request.Rules?.Select(rule => rule is null ? new ComplexityRuleInput(null, null, null) : new ComplexityRuleInput(rule.From, rule.To, rule.Level)).ToArray();
        return (await handler.HandleAsync(new UpdateComplexityMappingCommand(id, rules), ct)).ToActionResult(this);
    }

    /// <summary>
    /// The forecast parameters of the project with what a settings screen needs. Team leads only. Read only: nothing is changed or recorded.
    /// Every map is keyed by the same flat keys, and the weights of <c>omega</c> are <c>omega.type</c>, <c>omega.labels</c>, … (the keys of
    /// validation errors; <c>PATCH</c> takes <c>omega</c> nested). <c>parameters</c> are the current values (<c>tauDays: null</c> is "no decay"),
    /// <c>defaults</c> the values of a new project, <c>activeInCurrentEngine</c> says per key whether the current <c>engine</c> reads it, and
    /// <c>bounds</c> are the limits <c>PATCH</c> enforces, taken from the same rules: <c>minExclusive</c>/<c>maxExclusive</c> say that the bound
    /// itself is refused, <c>mustBeLessThan</c> and <c>mustNotExceed</c> name another key the value is also compared with.
    /// </summary>
    [TeamLeadOnly]
    [HttpGet("{id:guid}/forecast-parameters", Name = "getForecastParameters")]
    [ProducesResponseType<ForecastParametersSettingsDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetForecastParameters(
        Guid id,
        [FromServices] IQueryHandler<GetForecastParametersQuery, ForecastParametersSettingsDto> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new GetForecastParametersQuery(id), ct)).ToActionResult(this);

    /// <summary>
    /// Changes some of the forecast parameters; the rest stay as they are. Send only the keys to change (see the parameters of the project):
    /// <c>omega</c> merges by its own keys, and <c>"tauDays": null</c> means "no decay" (a key that is absent is not touched). Team leads only.
    /// Every problem of the body is reported at once: <c>unknown</c> key, <c>invalid</c> type, <c>out_of_range</c>, <c>must_be_less_than_high</c>,
    /// <c>must_not_exceed_window</c>. Nothing changed means nothing is recorded. Forecasts already made keep the parameters they were made with.
    /// <c>activeInCurrentEngine</c> lists the keys the current engine reads; the others are stored for a later engine.
    /// </summary>
    [TeamLeadOnly]
    [HttpPatch("{id:guid}/forecast-parameters", Name = "updateForecastParameters")]
    [ProducesResponseType<ForecastParametersUpdateDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateForecastParameters(
        Guid id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] JsonObject? body,
        [FromServices] ICommandHandler<UpdateForecastParametersCommand, ForecastParametersUpdateDto> handler,
        CancellationToken ct)
    {
        // The kind of every value is kept (an explicit null is not the same as a missing key).
        var values = body?.ToDictionary(pair => pair.Key, pair => JsonSerializer.SerializeToElement(pair.Value), StringComparer.Ordinal)
                     ?? [];
        return (await handler.HandleAsync(new UpdateForecastParametersCommand(id, new ForecastParametersPatch(values)), ct)).ToActionResult(this);
    }

    /// <summary>
    /// Disconnects the project and <b>irreversibly deletes</b> everything Planner stored for it: issues and their history, forecasts, import
    /// runs, members and statuses. The connection and the tracker's people stay (the connection can be deleted afterwards if no other project
    /// uses it). Team leads only. <c>confirmKey</c> must be the tracker key of the project (any case), otherwise <c>400 confirmKey: mismatch</c>;
    /// a project with a queued or running import answers <c>409 sync.already_running</c>. The deletion stays in the audit log.
    /// </summary>
    [TeamLeadOnly]
    [HttpDelete("{id:guid}", Name = "deleteProject")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(
        Guid id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] DeleteProjectRequest? request,
        [FromServices] ICommandHandler<DeleteProjectCommand, Unit> handler,
        CancellationToken ct)
    {
        // Typed as the non-generic Result so that success is 204 No Content, not 200 with an empty body.
        Result result = await handler.HandleAsync(new DeleteProjectCommand(id, request?.ConfirmKey), ct);
        return result.ToActionResult(this);
    }
}
