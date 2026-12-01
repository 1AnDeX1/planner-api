using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Domain.Predictions;

namespace Planner.Infrastructure.Persistence.Repositories;

public sealed class PredictionRepository : IPredictionRepository
{
    private readonly AppDbContext _db;

    public PredictionRepository(AppDbContext db)
    {
        _db = db;
    }

    public async Task<Prediction?> GetOwnedAsync(Guid projectId, Guid predictionId, Guid userId, bool track, CancellationToken ct)
    {
        IQueryable<Prediction> query = _db.Predictions.Include(p => p.Analogs);
        if (!track)
        {
            query = query.AsNoTracking();
        }

        // The author is part of the query, not only of the use case (rule 7 of the project): a forecast of somebody else is never loaded.
        return await query.SingleOrDefaultAsync(
            p => p.Id == predictionId && p.ProjectId == projectId && p.CreatedByUserId == userId,
            ct);
    }

    public async Task<IReadOnlyList<LinkedForecastRef>> ListOwnedLinkedAsync(Guid projectId, Guid userId, string issueKey, CancellationToken ct)
        => await _db.Predictions.AsNoTracking()
            .Where(p => p.ProjectId == projectId && p.CreatedByUserId == userId && p.LinkedExternalKey == issueKey)
            .OrderByDescending(p => p.CreatedAt)
            .ThenByDescending(p => p.Id)
            .Select(p => new LinkedForecastRef(p.Id, p.ActualEffortMinutes))
            .ToListAsync(ct);

    public void Add(Prediction prediction) => _db.Predictions.Add(prediction);

    public async Task ReplaceAnalogsAsync(Guid predictionId, IReadOnlyCollection<PredictionAnalog> analogs, CancellationToken ct)
    {
        var replacement = analogs.ToHashSet();

        // The aggregate already holds the new rows in place of the old ones. Change detection would see the old rows as removed and the new
        // ones, which have the same keys, as added, and refuse to track two rows with one key. So the old rows are forgotten first
        // (without change detection, which would trip on the same thing), deleted by a statement of their own, and the new ones are
        // inserted with the rest of the changes.
        var detection = _db.ChangeTracker.AutoDetectChangesEnabled;
        _db.ChangeTracker.AutoDetectChangesEnabled = false;
        try
        {
            foreach (var entry in _db.ChangeTracker.Entries<PredictionAnalog>().Where(e => e.Entity.PredictionId == predictionId).ToList())
            {
                if (!replacement.Contains(entry.Entity))
                {
                    entry.State = EntityState.Detached;
                }
            }

            await _db.Set<PredictionAnalog>().Where(a => a.PredictionId == predictionId).ExecuteDeleteAsync(ct);

            foreach (var analog in analogs)
            {
                if (_db.Entry(analog).State == EntityState.Detached)
                {
                    _db.Add(analog);
                }
            }
        }
        finally
        {
            _db.ChangeTracker.AutoDetectChangesEnabled = detection;
        }
    }
}
