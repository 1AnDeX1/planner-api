using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Application.Features.Analytics;
using Planner.Application.Features.Forecasts;
using Planner.Application.Features.Members;
using Planner.Application.Features.TrackerLinks;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Integrations;
using Planner.Domain.Issues;

namespace Planner.Infrastructure.Persistence.Seed;

public static class DemoFeedbackSeeding
{
    /// <summary>
    /// Fills the demo project with forecasts that have an actual time when <c>Seed:DemoFeedback</c> is true (plan 12). A separate step after
    /// <see cref="DemoSeeding.SeedDemoDataIfEnabledAsync"/>, which it does not change. Refuses to start in the Production environment.
    /// </summary>
    public static async Task SeedDemoFeedbackIfEnabledAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        var configuration = services.GetRequiredService<IConfiguration>();

        bool Flag(string name) => configuration.GetValue<bool>($"{DemoSeedOptions.SectionName}:{name}");

        if (!Flag(nameof(DemoSeedOptions.DemoFeedback)))
        {
            if (Flag(nameof(DemoSeedOptions.DemoFeedbackReset)) || Flag(nameof(DemoSeedOptions.DemoFeedbackLinkAccounts)))
            {
                DemoFeedbackSeeder.LogFlagsIgnored(services.GetRequiredService<ILoggerFactory>().CreateLogger<DemoFeedbackSeeder>());
            }

            return;
        }

        if (services.GetRequiredService<IHostEnvironment>().IsProduction())
        {
            throw new InvalidOperationException(
                "Seed:DemoFeedback is true in the Production environment. The demo forecasts are made up and must never exist there: set Seed:DemoFeedback to false.");
        }

        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<DemoFeedbackSeeder>().RunAsync(ct);
    }
}

/// <summary>What the feedback seed did, in numbers.</summary>
public sealed record DemoFeedbackReport(int Created, int Abstained, int AlreadyThere, int RemovedByReset, int AuthorsCreated, double Milliseconds);

/// <summary>
/// Fills <c>DEMO</c> with the forecasts of several authors over six months, each linked to the issue it was "for", so that "can I trust it"
/// and "my accuracy" have data (plan 12, ADR 0013). Every forecast is made by the same use cases as the API, as its author, with the clock
/// set to the day the issue was created: the engine sees only what was finished before that day, and the actual time is the issue's own.
/// Nothing is invented by hand. Every step looks at what is already there, so a second start changes nothing.
/// </summary>
/// <remarks>
/// A failure is a failure of the start (like <c>Seed:Demo</c>): the message names the place of the plan, never a person or a text.
/// Nothing is logged but numbers.
/// </remarks>
public sealed partial class DemoFeedbackSeeder
{
    public const string ProjectKey = "DEMO";

    /// <summary>The most refusals of the engine the seed puts up with (a refusal is a forecast too, and stays as a row).</summary>
    public const int MaxAbstained = 2;

    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _timeProvider;
    private readonly IOptions<DemoSeedOptions> _options;
    private readonly ILogger<DemoFeedbackSeeder> _logger;

    public DemoFeedbackSeeder(
        IServiceScopeFactory scopes,
        TimeProvider timeProvider,
        IOptions<DemoSeedOptions> options,
        ILogger<DemoFeedbackSeeder> logger)
    {
        _scopes = scopes;
        _timeProvider = timeProvider;
        _options = options;
        _logger = logger;
    }

    private sealed record World(Guid LeadId, Guid DeveloperId, Guid ConnectionId, Guid ProjectId, int GroupSize);

    public async Task<DemoFeedbackReport> RunAsync(CancellationToken ct)
    {
        var started = _timeProvider.GetTimestamp();
        var clock = _timeProvider as DemoClock
                    ?? throw new InvalidOperationException("The clock of the application is not the demo clock: Seed:DemoFeedback has to be set before the application is built.");
        var settings = _options.Value;

        var world = await LoadWorldAsync(settings, ct);
        var candidates = await LoadCandidatesAsync(world.ProjectId, ct);
        if (candidates.Count == 0)
        {
            throw new InvalidOperationException($"The demo project {ProjectKey} has no usable completed issues: import it first (Seed:Demo).");
        }

        var plan = DemoFeedbackSpec.Build(world.GroupSize, DemoMonth.Of(candidates.Max(candidate => candidate.CreatedAt)));
        var authors = Authors(settings, plan.AuthorCount);

        var removed = settings.DemoFeedbackReset ? await ResetAsync(world, authors, settings.DemoFeedbackLinkAccounts, ct) : 0;
        var authorsCreated = await EnsureAuthorsAsync(world, authors, ct);
        var authorIds = await ResolveAuthorIdsAsync(authors, ct);
        var personByAccount = await ResolvePeopleAsync(world.ConnectionId, authors, ct);

        var existing = await LoadExistingAsync(world.ProjectId, authorIds.Values, candidates, ct);
        var pool = new DemoCandidatePool(candidates, existing.UsedKeys);

        var created = 0;
        var abstained = 0;
        var alreadyThere = 0;
        for (var month = 0; month < plan.Months.Count; month++)
        {
            foreach (var author in authors)
            {
                var planned = plan.Count(month, author.Index);
                var have = existing.OkByAuthorAndMonth.GetValueOrDefault((authorIds[author.Index], plan.Months[month]));
                alreadyThere += Math.Min(have, planned);

                var cell = new DemoCell(plan.Months[month], author.Index);
                for (var made = have; made < planned;)
                {
                    var candidate = pool.Next(cell, personByAccount.TryGetValue(author.AccountId, out var person) ? person : null);
                    if (await MakeForecastAsync(clock, world, authorIds[author.Index], candidate, cell, ct))
                    {
                        made++;
                        created++;
                    }
                    else if (++abstained + existing.Abstained > MaxAbstained)
                    {
                        throw new InvalidOperationException(
                            $"The engine refused more than {MaxAbstained} of the demo forecasts (at {cell}): the history of the demo project is not what the seed expects.");
                    }
                }
            }
        }

        if (settings.DemoFeedbackLinkAccounts)
        {
            await LinkAccountsAsync(world, authors, authorIds, personByAccount, ct);
        }

        await VerifyAsync(clock, world, plan, ct);

        var report = new DemoFeedbackReport(created, abstained, alreadyThere, removed, authorsCreated, _timeProvider.GetElapsedTime(started).TotalMilliseconds);
        LogFinished(_logger, report.Created, report.Abstained, report.AlreadyThere, report.RemovedByReset, report.AuthorsCreated, (long)report.Milliseconds);
        return report;
    }

    // The team lead, the developer, then the invented ones, in the order the plan counts them.
    private static List<DemoAuthor> Authors(DemoSeedOptions settings, int count)
    {
        var authors = new List<DemoAuthor>
        {
            new(0, settings.LeadEmail, "Demo Team Lead"),
            new(1, settings.DevEmail, "Demo Developer"),
        };
        for (var ghost = 0; authors.Count < count; ghost++)
        {
            authors.Add(new DemoAuthor(authors.Count, DemoFeedbackSpec.GhostAuthors[ghost].Email, DemoFeedbackSpec.GhostAuthors[ghost].DisplayName));
        }

        return authors;
    }

    // The project is found the way the demo seed finds it: through the connection of the team lead to the demo tracker, never by its key alone
    // (a database may hold other projects with the key DEMO).
    private async Task<World> LoadWorldAsync(DemoSeedOptions settings, CancellationToken ct)
    {
        const string firstStep = " Run the application once with Seed:Demo=true first.";

        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var leadId = await FindUserAsync(db, settings.LeadEmail, ct)
                     ?? throw new InvalidOperationException("The demo team lead does not exist." + firstStep);
        var developerId = await FindUserAsync(db, settings.DevEmail, ct)
                          ?? throw new InvalidOperationException("The demo developer does not exist." + firstStep);

        var baseUrl = TrackerConnection.NormalizeBaseUrl(DemoSeeder.DemoConnectionUrl);
        var connectionId = await db.TrackerConnections.AsNoTracking()
            .Where(connection => connection.OwnerUserId == leadId && connection.Type == TrackerType.Fake && connection.BaseUrl == baseUrl)
            .Select(connection => (Guid?)connection.Id)
            .FirstOrDefaultAsync(ct) ?? throw new InvalidOperationException("The team lead has no connection to the demo tracker." + firstStep);

        var project = await db.Projects.AsNoTracking()
            .Where(candidate => candidate.ConnectionId == connectionId && candidate.ExternalKey == ProjectKey)
            .Select(candidate => new { candidate.Id, candidate.LastFullSyncAt })
            .FirstOrDefaultAsync(ct) ?? throw new InvalidOperationException($"The project {ProjectKey} does not exist for the demo connection." + firstStep);
        if (project.LastFullSyncAt is null)
        {
            throw new InvalidOperationException($"The project {ProjectKey} has not been imported yet." + firstStep);
        }

        var parameters = await scope.ServiceProvider.GetRequiredService<IProjectQueries>().GetForecastParametersAsync(project.Id, ct);
        return new World(leadId, developerId, connectionId, project.Id, AnalyticsRules.GroupSize(parameters.KMinGroup));
    }

    private static async Task<Guid?> FindUserAsync(AppDbContext db, string email, CancellationToken ct)
    {
        var normalized = email.ToUpperInvariant();
        return await db.Users.AsNoTracking()
            .Where(user => user.NormalizedEmail == normalized)
            .Select(user => (Guid?)user.Id)
            .FirstOrDefaultAsync(ct);
    }

    private async Task<List<DemoCandidate>> LoadCandidatesAsync(Guid projectId, CancellationToken ct)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var rows = await db.Issues.AsNoTracking()
            .Where(issue => issue.ProjectId == projectId && issue.IsEligible && !issue.DeletedInTracker && issue.CompletedAt != null && issue.TargetMinutes != null && issue.TargetSource == TargetSource.Worklog)
            .Select(issue => new
            {
                issue.Id,
                issue.ExternalKey,
                issue.Summary,
                issue.Description,
                Features = issue.Features,
                issue.OriginalEstimateMinutes,
                issue.CreatedAt,
                CompletedAt = issue.CompletedAt!.Value,
                issue.PrimaryPersonId,
            })
            .ToListAsync(ct);

        // The input of a forecast is what the issue was when it was made (its features), cut to what the use case accepts. The complexity is used
        // only when its story points are those of the creation: a value set later would leak (ADR 0014).
        return [.. rows.Select(row => new DemoCandidate(
            row.Id,
            row.ExternalKey,
            Cut(row.Summary, CreateForecastValidator.MaxTitleLength)!,
            string.IsNullOrWhiteSpace(row.Description) ? null : Cut(row.Description, CreateForecastValidator.MaxDescriptionLength),
            Cut(row.Features?.IssueType, CreateForecastValidator.MaxIssueTypeLength),
            Items(row.Features?.Components),
            Items(row.Features?.Labels),
            row.Features is { StoryPointsOrigin: StoryPointsOrigin.Creation } ? row.Features.Complexity : null,
            row.OriginalEstimateMinutes,
            row.CreatedAt,
            row.CompletedAt,
            row.PrimaryPersonId))];

        static string? Cut(string? text, int max) => text is null ? null : text.Length <= max ? text : text[..max];

        static IReadOnlyList<string> Items(IReadOnlyList<string>? values)
            => [.. (values ?? []).Where(value => value.Length is > 0 and <= CreateForecastValidator.MaxItemLength).Take(CreateForecastValidator.MaxItems)];
    }

    // ---- The authors

    private async Task<int> EnsureAuthorsAsync(World world, IReadOnlyList<DemoAuthor> authors, CancellationToken ct)
    {
        var createdUsers = 0;
        foreach (var author in authors.Where(author => author.Index >= 2))
        {
            await using var scope = _scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (await FindUserAsync(db, author.Email, ct) is null)
            {
                // Nobody can sign in as an invented author: the password is made here, never stored or written anywhere.
                var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
                var user = await scope.ServiceProvider.GetRequiredService<IIdentityService>().CreateUserAsync(author.Email, password, author.DisplayName, ct);
                if (user.IsFailure)
                {
                    throw new InvalidOperationException($"An invented author of the demo forecasts (author {author.Index + 1}) could not be created: {user.Error!.Code}.");
                }

                createdUsers++;
            }
        }

        foreach (var author in authors.Where(author => author.Index >= 2))
        {
            await using var scope = _scopes.CreateAsyncScope();
            var sp = scope.ServiceProvider;
            var db = sp.GetRequiredService<AppDbContext>();
            var userId = (await FindUserAsync(db, author.Email, ct))!.Value;

            var members = await sp.GetRequiredService<IProjectQueries>().ListMembersAsync(world.ProjectId, ct);
            if (members.Any(member => member.UserId == userId))
            {
                continue;
            }

            using var acting = sp.GetRequiredService<IBackgroundActor>().Impersonate(world.LeadId);
            var added = await sp.GetRequiredService<ICommandHandler<AddMemberCommand, MemberDto>>()
                .HandleAsync(new AddMemberCommand(world.ProjectId, author.Email, "developer"), ct);
            if (added.IsFailure && added.Error!.Code != MemberErrors.AlreadyExistsCode)
            {
                throw new InvalidOperationException($"An invented author (author {author.Index + 1}) could not be added to the project: {added.Error.Code}.");
            }
        }

        return createdUsers;
    }

    private async Task<Dictionary<int, Guid>> ResolveAuthorIdsAsync(IReadOnlyList<DemoAuthor> authors, CancellationToken ct)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var ids = new Dictionary<int, Guid>();
        foreach (var author in authors)
        {
            ids[author.Index] = await FindUserAsync(db, author.Email, ct)
                                ?? throw new InvalidOperationException($"The demo author {author.Index + 1} does not exist.");
        }

        return ids;
    }

    // The accounts of the demo tracker the authors are matched to (acc-1 for the first, ...). An author without such an account has none to prefer.
    private async Task<Dictionary<string, Guid>> ResolvePeopleAsync(Guid connectionId, IReadOnlyList<DemoAuthor> authors, CancellationToken ct)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var accounts = authors.Select(author => author.AccountId).ToArray();
        var people = await db.TrackerPeople.AsNoTracking()
            .Where(person => person.ConnectionId == connectionId && accounts.Contains(person.ExternalAccountId))
            .Select(person => new { person.Id, person.ExternalAccountId })
            .ToListAsync(ct);
        return people.ToDictionary(person => person.ExternalAccountId, person => person.Id, StringComparer.Ordinal);
    }

    // ---- What an earlier run left

    private sealed record Existing(Dictionary<(Guid Author, DemoMonth Month), int> OkByAuthorAndMonth, HashSet<string> UsedKeys, int Abstained);

    // The forecasts of the seed are those of its authors made no later than the newest completion of the project: a real forecast is made "now",
    // after every completion of the data, so this never reaches one (docs/analytics.md, "Demo data").
    private async Task<Existing> LoadExistingAsync(Guid projectId, IEnumerable<Guid> authorIds, IReadOnlyList<DemoCandidate> candidates, CancellationToken ct)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var ids = authorIds.ToArray();
        var newest = await NewestCompletionAsync(db, projectId, ct);
        var rows = await db.Predictions.AsNoTracking()
            .Where(prediction => prediction.ProjectId == projectId
                                 && prediction.CreatedAt <= newest
                                 && prediction.CreatedByUserId != null
                                 && ids.Contains(prediction.CreatedByUserId.Value))
            .Select(prediction => new
            {
                Author = prediction.CreatedByUserId!.Value,
                prediction.CreatedAt,
                prediction.Status,
                prediction.LinkedExternalKey,
                prediction.ActualEffortMinutes,
            })
            .ToListAsync(ct);

        var usable = candidates.Select(candidate => candidate.Key).ToHashSet(StringComparer.Ordinal);
        var ok = new Dictionary<(Guid, DemoMonth), int>();
        foreach (var row in rows.Where(row => row.Status == ForecastStatus.Ok && row.ActualEffortMinutes is not null && row.LinkedExternalKey is { } key && usable.Contains(key)))
        {
            var cell = (row.Author, DemoMonth.Of(row.CreatedAt));
            ok[cell] = ok.GetValueOrDefault(cell) + 1;
        }

        return new Existing(
            ok,
            [.. rows.Select(row => row.LinkedExternalKey).OfType<string>()],
            rows.Count(row => row.Status == ForecastStatus.Abstained));
    }

    private static async Task<DateTimeOffset> NewestCompletionAsync(AppDbContext db, Guid projectId, CancellationToken ct)
        => await db.Issues.AsNoTracking()
            .Where(issue => issue.ProjectId == projectId && issue.CompletedAt != null)
            .MaxAsync(issue => issue.CompletedAt!.Value, ct);

    // ---- Reset

    private async Task<int> ResetAsync(World world, IReadOnlyList<DemoAuthor> authors, bool linkAccounts, CancellationToken ct)
    {
        int removed;
        await using (var scope = _scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var emails = authors.Select(author => author.Email.ToUpperInvariant()).ToArray();
            var ids = await db.Users.AsNoTracking()
                .Where(user => user.NormalizedEmail != null && emails.Contains(user.NormalizedEmail))
                .Select(user => user.Id)
                .ToArrayAsync(ct);
            var newest = await NewestCompletionAsync(db, world.ProjectId, ct);

            // The analogs go with their forecast (cascade); users, members, the audit log stay.
            removed = await db.Predictions
                .Where(prediction => prediction.ProjectId == world.ProjectId
                                     && prediction.CreatedAt <= newest
                                     && prediction.CreatedByUserId != null
                                     && ids.Contains(prediction.CreatedByUserId.Value))
                .ExecuteDeleteAsync(ct);
        }

        if (linkAccounts)
        {
            await UnlinkAccountsAsync(world, authors, ct);
        }

        return removed;
    }

    // Only the claims that are the ones the seed makes (acc-N for the author N); an account somebody picked themselves is theirs.
    private async Task UnlinkAccountsAsync(World world, IReadOnlyList<DemoAuthor> authors, CancellationToken ct)
    {
        foreach (var author in authors)
        {
            await using var scope = _scopes.CreateAsyncScope();
            var sp = scope.ServiceProvider;
            var db = sp.GetRequiredService<AppDbContext>();
            if (await FindUserAsync(db, author.Email, ct) is not { } userId)
            {
                continue;
            }

            var claimed = await db.TrackerPeople.AsNoTracking()
                .AnyAsync(person => person.ConnectionId == world.ConnectionId && person.LinkedUserId == userId && person.ExternalAccountId == author.AccountId, ct);
            if (!claimed)
            {
                continue;
            }

            using var acting = sp.GetRequiredService<IBackgroundActor>().Impersonate(userId);
            Unwrap(await sp.GetRequiredService<ICommandHandler<DeleteTrackerLinkCommand, Unit>>().HandleAsync(new DeleteTrackerLinkCommand(world.ProjectId), ct), $"author {author.Index + 1}");
        }
    }

    // ---- One forecast: made as of the day the issue was created, linked once it was completed

    // False when the engine refused (the forecast is a row all the same, linked like the others, so that a second start knows the issue is used).
    private async Task<bool> MakeForecastAsync(DemoClock clock, World world, Guid authorId, DemoCandidate candidate, DemoCell cell, CancellationToken ct)
    {
        ForecastDto created;
        await using (var scope = _scopes.CreateAsyncScope())
        {
            var sp = scope.ServiceProvider;
            using var acting = sp.GetRequiredService<IBackgroundActor>().Impersonate(authorId);
            using var at = clock.At(candidate.CreatedAt);
            created = Unwrap(
                await sp.GetRequiredService<ICommandHandler<CreateForecastCommand, ForecastDto>>().HandleAsync(
                    new CreateForecastCommand(
                        world.ProjectId,
                        candidate.Title,
                        candidate.Description,
                        candidate.IssueType,
                        candidate.Components,
                        candidate.Labels,
                        DemoFeedbackSelection.EstimateFor(candidate)),
                    ct),
                cell.ToString());
        }

        // Nothing of the future in it: the forecast is as of the day the issue was created, before the issue was completed.
        if (created.AsOf >= candidate.CompletedAt || created.CreatedAt != created.AsOf)
        {
            throw new InvalidOperationException($"A demo forecast ({cell}) was not made as of the day its issue was created.");
        }

        var systemNow = TimeProvider.System.GetUtcNow();
        var linkedAt = candidate.CompletedAt + DemoFeedbackSelection.LinkDelay(candidate);
        if (linkedAt > systemNow)
        {
            linkedAt = systemNow;
        }

        ForecastDto linked;
        await using (var scope = _scopes.CreateAsyncScope())
        {
            var sp = scope.ServiceProvider;
            using var acting = sp.GetRequiredService<IBackgroundActor>().Impersonate(authorId);
            using var at = clock.At(linkedAt);
            linked = Unwrap(
                await sp.GetRequiredService<ICommandHandler<LinkForecastCommand, ForecastDto>>().HandleAsync(
                    new LinkForecastCommand(world.ProjectId, created.Id, candidate.Key),
                    ct),
                cell.ToString());
        }

        if (linked.Actual is null)
        {
            throw new InvalidOperationException($"A demo forecast ({cell}) has no actual time after it was linked to its issue.");
        }

        return created.Status == ForecastStatus.Ok;
    }

    // ---- Tracker accounts (Seed:DemoFeedbackLinkAccounts)

    private async Task LinkAccountsAsync(
        World world,
        IReadOnlyList<DemoAuthor> authors,
        Dictionary<int, Guid> authorIds,
        Dictionary<string, Guid> personByAccount,
        CancellationToken ct)
    {
        foreach (var author in authors)
        {
            // An account the demo tracker does not know (the fifth author onward may be beyond its six) is not made up.
            if (!personByAccount.ContainsKey(author.AccountId))
            {
                continue;
            }

            await using var scope = _scopes.CreateAsyncScope();
            var sp = scope.ServiceProvider;
            using var acting = sp.GetRequiredService<IBackgroundActor>().Impersonate(authorIds[author.Index]);

            // What the person chose themselves is theirs: one who has an account is left alone.
            if (await sp.GetRequiredService<ITrackerLinkQueries>().HasLinkAsync(world.ConnectionId, authorIds[author.Index], ct))
            {
                continue;
            }

            var put = await sp.GetRequiredService<ICommandHandler<PutTrackerLinkCommand, TrackerLinkDto>>()
                .HandleAsync(new PutTrackerLinkCommand(world.ProjectId, author.AccountId), ct);
            if (put.IsFailure)
            {
                if (put.Error!.Code != TrackerLinkErrors.AccountTakenCode)
                {
                    throw new InvalidOperationException($"The tracker account of demo author {author.Index + 1} could not be confirmed: {put.Error.Code}.");
                }

                LogAccountTaken(_logger, author.Index + 1);
            }
        }
    }

    // ---- The check at the end

    // The same use cases the API calls, as the team lead, with the clock at the end of the last month of the plan (so that the answer does not
    // depend on the day the seed runs). A mismatch between the plan and what the pages say is a failure, not a quietly empty page.
    private async Task VerifyAsync(DemoClock clock, World world, DemoFeedbackPlan plan, CancellationToken ct)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        using var acting = sp.GetRequiredService<IBackgroundActor>().Impersonate(world.LeadId);

        TrustDto trust;
        using (clock.At(plan.Months[^1].End.AddSeconds(-1)))
        {
            trust = Unwrap(
                await sp.GetRequiredService<IQueryHandler<GetTrustQuery, TrustDto>>().HandleAsync(new GetTrustQuery(world.ProjectId, DemoFeedbackSpec.MonthCount), ct),
                "the trust page");
        }

        var hidden = trust.Months.Where(month => month.Hidden).Select(month => month.Month).ToArray();
        var shown = trust.Months.Count(month => !month.Hidden);
        if (hidden.Length == 0)
        {
            throw new InvalidOperationException("The trust page hides no month: a threshold of the analytics has moved from what the plan of the demo feedback assumes.");
        }

        if (hidden.Length != 1 || hidden[0] != plan.Months[plan.HiddenMonth].ToString())
        {
            throw new InvalidOperationException("The trust page hides another month than the one the plan of the demo feedback means to hide.");
        }

        if (shown < 3)
        {
            throw new InvalidOperationException($"The trust page shows only {shown} months; the plan of the demo feedback needs at least 3.");
        }

        if (!trust.OverallExcludesHiddenGroups)
        {
            throw new InvalidOperationException("The trust page does not say that its total leaves hidden months out.");
        }

        var profile = Unwrap(
            await sp.GetRequiredService<IQueryHandler<GetMyAccuracyQuery, AccuracyProfileDto>>().HandleAsync(new GetMyAccuracyQuery(world.ProjectId), ct),
            "the profile of the team lead");
        if (profile.Forecasts.Status != AccuracyStatus.Ok)
        {
            throw new InvalidOperationException("The profile of accuracy of the team lead has too few forecasts to be shown.");
        }

        LogVerified(_logger, shown, hidden.Length, profile.Forecasts.Count ?? 0);
    }

    private static T Unwrap<T>(Result<T> result, string where)
        => result.IsSuccess
            ? result.Value
            : throw new InvalidOperationException($"A step of the demo feedback seed failed at {where}: {result.Error!.Code}.");

    [LoggerMessage(EventId = 410, Level = LogLevel.Information,
        Message = "Demo feedback seed done: {Created} forecasts made, {Abstained} refused by the engine, {AlreadyThere} already there, {Removed} removed by the reset, {AuthorsCreated} authors created, {Milliseconds} ms")]
    private static partial void LogFinished(ILogger logger, int created, int abstained, int alreadyThere, int removed, int authorsCreated, long milliseconds);

    [LoggerMessage(EventId = 411, Level = LogLevel.Warning,
        Message = "Seed:DemoFeedbackReset or Seed:DemoFeedbackLinkAccounts is set without Seed:DemoFeedback: nothing is done")]
    internal static partial void LogFlagsIgnored(ILogger logger);

    [LoggerMessage(EventId = 412, Level = LogLevel.Warning, Message = "The tracker account of demo author {Author} is taken by another user and was left as it is")]
    private static partial void LogAccountTaken(ILogger logger, int author);

    [LoggerMessage(EventId = 413, Level = LogLevel.Information, Message = "Demo feedback seed checked: {Shown} months shown, {Hidden} hidden, {Forecasts} forecasts of the team lead")]
    private static partial void LogVerified(ILogger logger, int shown, int hidden, int forecasts);
}
