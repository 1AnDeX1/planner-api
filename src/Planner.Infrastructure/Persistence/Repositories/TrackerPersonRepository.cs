using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Domain.Common;
using Planner.Domain.Integrations;

namespace Planner.Infrastructure.Persistence.Repositories;

public sealed class TrackerPersonRepository(AppDbContext db) : ITrackerPersonRepository
{
    public async Task<IReadOnlyDictionary<string, TrackerPerson>> GetOrCreateAsync(
        Guid connectionId,
        IReadOnlyCollection<string> externalIds,
        IReadOnlyCollection<string> botExternalIds,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var wanted = externalIds.Distinct(StringComparer.Ordinal).ToArray();
        if (wanted.Length == 0)
        {
            return new Dictionary<string, TrackerPerson>();
        }

        var known = await db.TrackerPeople
            .AsNoTracking()
            .Where(person => person.ConnectionId == connectionId && wanted.Contains(person.ExternalAccountId))
            .Select(person => person.ExternalAccountId)
            .ToListAsync(ct);

        var bots = botExternalIds.ToHashSet(StringComparer.Ordinal);
        var utc = now.ToUniversalTime();
        foreach (var accountId in wanted.Except(known, StringComparer.Ordinal))
        {
            // Another import of the same connection may be creating this person right now: the unique index decides, nobody fails.
            // (A person is never created with the entity API for this reason; the table name cannot be a parameter.)
            await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO planner.tracker_person (id, connection_id, external_account_id, is_bot, is_active, created_at)
                VALUES ({Ids.New()}, {connectionId}, {accountId}, {bots.Contains(accountId)}, TRUE, {utc})
                ON CONFLICT (connection_id, external_account_id) DO NOTHING
                """,
                ct);
        }

        var people = await db.TrackerPeople
            .Where(person => person.ConnectionId == connectionId && wanted.Contains(person.ExternalAccountId))
            .ToListAsync(ct);
        return people.ToDictionary(person => person.ExternalAccountId, StringComparer.Ordinal);
    }

    public Task<TrackerPerson?> GetLinkedAsync(Guid connectionId, Guid userId, CancellationToken ct)
        => db.TrackerPeople.SingleOrDefaultAsync(person => person.ConnectionId == connectionId && person.LinkedUserId == userId, ct);

    public async Task<IReadOnlySet<Guid>> ListBotIdsAsync(Guid connectionId, CancellationToken ct)
        => (await db.TrackerPeople
            .AsNoTracking()
            .Where(person => person.ConnectionId == connectionId && person.IsBot)
            .Select(person => person.Id)
            .ToListAsync(ct)).ToHashSet();
}
