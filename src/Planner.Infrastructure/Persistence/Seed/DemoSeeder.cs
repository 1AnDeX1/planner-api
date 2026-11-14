using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Application.Features.Connections;
using Planner.Application.Features.Projects;
using Planner.Application.Features.Sync;
using Planner.Domain.Integrations;
using Planner.Domain.Projects;
using Planner.Domain.Sync;

namespace Planner.Infrastructure.Persistence.Seed;

public static class DemoSeeding
{
    /// <summary>
    /// Creates the demo data when <c>Seed:Demo</c> is true. Refuses to start in the Production environment: the demo accounts are
    /// known to everybody who has read the documentation. Called once, after the migrations.
    /// </summary>
    public static async Task SeedDemoDataIfEnabledAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        if (!services.GetRequiredService<IConfiguration>().GetValue<bool>($"{DemoSeedOptions.SectionName}:{nameof(DemoSeedOptions.Demo)}"))
        {
            return;
        }

        if (services.GetRequiredService<IHostEnvironment>().IsProduction())
        {
            throw new InvalidOperationException(
                "Seed:Demo is true in the Production environment. The demo data creates accounts with a known name and must never exist there: set Seed:Demo to false.");
        }

        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<DemoSeeder>().RunAsync(ct);
    }
}

/// <summary>
/// The demo data: two users, a connection to the demo tracker, the projects <c>DEMO</c> and <c>SMALL</c> with their issues imported.
/// Everything the system can do itself is done by its own use cases (as the team lead), so that the seed cannot drift from the
/// behaviour of the API; only what has no use case (creating the two users, adding a developer, queueing the first run) is done directly.
/// Every step checks what already exists: a second start changes nothing.
/// </summary>
public sealed partial class DemoSeeder(
    AppDbContext db,
    IIdentityService identity,
    IBackgroundActor actor,
    ICommandHandler<CreateConnectionCommand, ConnectionDto> createConnection,
    IQueryHandler<ListConnectionProjectsQuery, IReadOnlyList<ConnectionProjectDto>> listConnectionProjects,
    ICommandHandler<CreateProjectCommand, ProjectDto> createProject,
    IQueryHandler<ListProjectStatusesQuery, IReadOnlyList<ProjectStatusDto>> listStatuses,
    ICommandHandler<UpdateStatusMappingCommand, StatusMappingResult> updateStatusMapping,
    IProjectRepository projects,
    ISyncRunRepository runs,
    IUnitOfWork unitOfWork,
    RunSyncHandler runSync,
    IOptions<DemoSeedOptions> options,
    TimeProvider timeProvider,
    ILogger<DemoSeeder> logger)
{
    public const string DemoConnectionUrl = "https://demo.fake.local";

    private static readonly string[] ProjectKeys = ["DEMO", "SMALL"];

    public async Task RunAsync(CancellationToken ct)
    {
        var settings = options.Value;
        if (string.IsNullOrEmpty(settings.Password))
        {
            throw new InvalidOperationException("Seed:Password must be set when Seed:Demo is true, and it has no default. With docker compose put SEED_PASSWORD=<password> into the .env file (see .env.example); "
                + "for dotnet run set the Seed__Password environment variable or run: dotnet user-secrets set Seed:Password <password> --project src/Planner.WebApi.");
        }

        var leadId = await EnsureUserAsync(settings.LeadEmail, "Demo Team Lead", settings.Password, ct);
        var developerId = await EnsureUserAsync(settings.DevEmail, "Demo Developer", settings.Password, ct);

        using (actor.Impersonate(leadId))
        {
            var connectionId = await EnsureConnectionAsync(leadId, ct);
            var available = Unwrap(await listConnectionProjects.HandleAsync(new ListConnectionProjectsQuery(connectionId, null), ct));

            foreach (var key in ProjectKeys)
            {
                var external = available.FirstOrDefault(project => project.Key == key)
                               ?? throw new InvalidOperationException($"The demo tracker has no project {key}.");
                await EnsureProjectAsync(connectionId, external, leadId, developerId, ct);
            }
        }
    }

    private async Task<Guid> EnsureUserAsync(string email, string displayName, string password, CancellationToken ct)
    {
        var normalized = email.ToUpperInvariant();
        var existing = await db.Users.AsNoTracking()
            .Where(user => user.NormalizedEmail == normalized)
            .Select(user => (Guid?)user.Id)
            .FirstOrDefaultAsync(ct);
        if (existing is { } id)
        {
            return id;
        }

        var created = await identity.CreateUserAsync(email, password, displayName, ct);
        if (created.IsFailure)
        {
            throw new InvalidOperationException($"The demo user {email} could not be created: {created.Error!.Code}.");
        }

        LogUserCreated(logger, email);
        return created.Value.Id;
    }

    private async Task<Guid> EnsureConnectionAsync(Guid leadId, CancellationToken ct)
    {
        var baseUrl = TrackerConnection.NormalizeBaseUrl(DemoConnectionUrl);
        var existing = await db.TrackerConnections.AsNoTracking()
            .Where(connection => connection.OwnerUserId == leadId && connection.Type == TrackerType.Fake && connection.BaseUrl == baseUrl)
            .Select(connection => (Guid?)connection.Id)
            .FirstOrDefaultAsync(ct);
        if (existing is { } id)
        {
            return id;
        }

        var created = Unwrap(await createConnection.HandleAsync(
            new CreateConnectionCommand(TrackerType.Fake, "Demo tracker", DemoConnectionUrl, AuthMode.None, null),
            ct));
        return created.Id;
    }

    private async Task EnsureProjectAsync(Guid connectionId, ConnectionProjectDto external, Guid leadId, Guid developerId, CancellationToken ct)
    {
        var existing = await db.Projects.AsNoTracking()
            .Where(project => project.ConnectionId == connectionId && project.ExternalKey == external.Key)
            .Select(project => new { project.Id, project.LastFullSyncAt })
            .FirstOrDefaultAsync(ct);

        Guid projectId;
        if (existing is null)
        {
            projectId = Unwrap(await createProject.HandleAsync(new CreateProjectCommand(connectionId, external.ExternalId), ct)).Id;
            await ConfirmWorkflowRolesAsync(projectId, ct);
        }
        else
        {
            projectId = existing.Id;
        }

        await EnsureDeveloperAsync(projectId, developerId, leadId, ct);

        if (existing?.LastFullSyncAt is not null)
        {
            return;
        }

        await ImportAsync(projectId, leadId, external.Key, ct);
    }

    // The team lead confirms the roles the system suggested for the statuses of the workflow. The historical status "In Testing" is
    // not in the workflow, does not exist yet and stays unconfirmed on purpose: the data quality report warns about it.
    private async Task ConfirmWorkflowRolesAsync(Guid projectId, CancellationToken ct)
    {
        var statuses = Unwrap(await listStatuses.HandleAsync(new ListProjectStatusesQuery(projectId), ct));
        var changes = statuses
            .Where(status => status.InWorkflow)
            .Select(status => new StatusRoleChange(status.Id, status.SuggestedRole))
            .ToArray();

        Unwrap(await updateStatusMapping.HandleAsync(new UpdateStatusMappingCommand(projectId, changes), ct));
    }

    private async Task EnsureDeveloperAsync(Guid projectId, Guid developerId, Guid leadId, CancellationToken ct)
    {
        var added = await unitOfWork.ExecuteAsync(
            async token =>
            {
                var project = await projects.GetAsync(projectId, token) ?? throw new InvalidOperationException("The demo project disappeared.");
                if (project.Members.All(member => member.UserId != developerId))
                {
                    project.AddMember(developerId, ProjectRole.Developer, leadId, timeProvider.GetUtcNow());
                }

                return Result.Success(Unit.Value);
            },
            ct);
        Unwrap(added);
    }

    // The first import runs here, synchronously and without Hangfire: when the API starts answering, the data is there.
    private async Task ImportAsync(Guid projectId, Guid leadId, string key, CancellationToken ct)
    {
        if (await runs.HasActiveAsync(projectId, ct))
        {
            return;
        }

        var queued = Unwrap(await unitOfWork.ExecuteAsync(
            _ =>
            {
                var run = SyncRun.Queue(projectId, SyncKind.Full, leadId, timeProvider.GetUtcNow());
                runs.Add(run);
                return Task.FromResult(Result.Success(run.Id));
            },
            ct));

        await runSync.RunAsync(queued, ct);

        var status = await db.SyncRuns.AsNoTracking().Where(run => run.Id == queued).Select(run => run.Status).SingleAsync(ct);
        if (status != SyncStatus.Succeeded)
        {
            throw new InvalidOperationException($"The import of the demo project {key} did not succeed ({status}); see the sync run {queued}.");
        }

        LogProjectImported(logger, key);
    }

    private static T Unwrap<T>(Result<T> result)
        => result.IsSuccess
            ? result.Value
            : throw new InvalidOperationException($"A step of the demo seed failed: {result.Error!.Code}.");

    [LoggerMessage(EventId = 400, Level = LogLevel.Information, Message = "Demo user {Email} created")]
    private static partial void LogUserCreated(ILogger logger, string email);

    [LoggerMessage(EventId = 401, Level = LogLevel.Information, Message = "Demo project {Key} imported")]
    private static partial void LogProjectImported(ILogger logger, string key);
}
