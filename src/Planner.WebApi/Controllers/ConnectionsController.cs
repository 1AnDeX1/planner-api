using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Planner.Application.Common;
using Planner.Application.Features.Connections;
using Planner.WebApi.Contracts.Connections;
using Planner.WebApi.Mapping;

namespace Planner.WebApi.Controllers;

/// <summary>The caller's own tracker connections. Nobody else sees or changes them.</summary>
[Route("connections")]
public sealed class ConnectionsController : ApiControllerBase
{
    /// <summary>The caller's connections. Credentials are never returned, only whether they are stored.</summary>
    [HttpGet(Name = "listConnections")]
    [ProducesResponseType<IReadOnlyList<ConnectionDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromServices] IQueryHandler<ListConnectionsQuery, IReadOnlyList<ConnectionDto>> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new ListConnectionsQuery(), ct)).ToActionResult(this);

    /// <summary>Checks the connection with the tracker first and stores it only if the check succeeds.</summary>
    [HttpPost(Name = "createConnection")]
    [ProducesResponseType<ConnectionDto>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(
        [FromBody] CreateConnectionRequest request,
        [FromServices] ICommandHandler<CreateConnectionCommand, ConnectionDto> handler,
        CancellationToken ct)
    {
        var credentials = request.Credentials is null ? null : new CredentialsInput(request.Credentials.Email, request.Credentials.Token);
        var command = new CreateConnectionCommand(request.TrackerType, request.DisplayName, request.BaseUrl, request.AuthMode, credentials);
        return (await handler.HandleAsync(command, ct)).ToCreatedResult(this);
    }

    /// <summary>Checks the connection now. A tracker failure is reported in the body (<c>ok: false</c>), not as an error.</summary>
    [HttpPost("{id:guid}/test", Name = "testConnection")]
    [ProducesResponseType<ConnectionTestResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Test(
        Guid id,
        [FromServices] ICommandHandler<TestConnectionCommand, ConnectionTestResult> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new TestConnectionCommand(id), ct)).ToActionResult(this);

    /// <summary>Replaces the credentials after checking the new ones; on failure the old ones stay.</summary>
    [HttpPut("{id:guid}/credentials", Name = "replaceConnectionCredentials")]
    [ProducesResponseType<ConnectionDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ReplaceCredentials(
        Guid id,
        [FromBody] ReplaceCredentialsRequest request,
        [FromServices] ICommandHandler<ReplaceCredentialsCommand, ConnectionDto> handler,
        CancellationToken ct)
    {
        var credentials = request.Credentials is null ? null : new CredentialsInput(request.Credentials.Email, request.Credentials.Token);
        return (await handler.HandleAsync(new ReplaceCredentialsCommand(id, credentials), ct)).ToActionResult(this);
    }

    /// <summary>
    /// What Planner may do with the connection. <c>allowIssueCreation</c> (off at first) lets the members of its projects create issues in
    /// the tracker from their forecasts, in your name and with your token.
    /// </summary>
    [HttpPut("{id:guid}/settings", Name = "updateConnectionSettings")]
    [EndpointDescription("The settings of your own connection. allowIssueCreation (false at first) lets every member of the projects of this connection create issues in the tracker from their own forecasts; the issues are made in your name, with your token. Switching it on for a tracker that cannot create issues is refused (tracker.unsupported). Only the owner can call it; a change is written to the audit log.")]
    [ProducesResponseType<ConnectionDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateSettings(
        Guid id,
        [FromBody] UpdateConnectionSettingsRequest request,
        [FromServices] ICommandHandler<UpdateConnectionSettingsCommand, ConnectionDto> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new UpdateConnectionSettingsCommand(id, request.AllowIssueCreation), ct)).ToActionResult(this);

    /// <summary>Deletes the connection. Refused while a project uses it.</summary>
    [HttpDelete("{id:guid}", Name = "deleteConnection")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(
        Guid id,
        [FromServices] ICommandHandler<DeleteConnectionCommand, Unit> handler,
        CancellationToken ct)
    {
        // Typed as the non-generic Result so that success is 204 No Content, not 200 with an empty body.
        Result result = await handler.HandleAsync(new DeleteConnectionCommand(id), ct);
        return result.ToActionResult(this);
    }

    /// <summary>The tracker's projects (at most 200, filtered by key or name with <c>q</c>), marking those already linked to Planner.</summary>
    [HttpGet("{id:guid}/projects", Name = "listConnectionProjects")]
    [ProducesResponseType<IReadOnlyList<ConnectionProjectDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListProjects(
        Guid id,
        [FromQuery] string? q,
        [FromServices] IQueryHandler<ListConnectionProjectsQuery, IReadOnlyList<ConnectionProjectDto>> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new ListConnectionProjectsQuery(id, q), ct)).ToActionResult(this);
}
