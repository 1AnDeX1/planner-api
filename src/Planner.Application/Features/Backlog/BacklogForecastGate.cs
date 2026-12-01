namespace Planner.Application.Features.Backlog;

/// <summary>
/// Lets one request at a time look for, and make, the forecast of a user for an issue of the backlog, so that a double click gives one forecast
/// and not two (plan 17). Unlike <c>ForecastIssueGate</c> the second request waits and then finds the forecast of the first one: nothing is
/// written to a tracker, so waiting is safe.
/// <para>It holds in this process only: with several instances of the API two requests could still both make a forecast.</para>
/// </summary>
public sealed class BacklogForecastGate
{
    private readonly Dictionary<(Guid ProjectId, Guid UserId, string Key), Slot> _slots = [];

    /// <summary>How many issues are held or waited for now (for tests).</summary>
    public int Count
    {
        get
        {
            lock (_slots)
            {
                return _slots.Count;
            }
        }
    }

    /// <summary>Waits for the issue to be free and takes it; dispose the result to free it.</summary>
    public async Task<IDisposable> EnterAsync(Guid projectId, Guid userId, string issueKey, CancellationToken ct)
    {
        var key = (projectId, userId, issueKey);
        Slot? slot;
        lock (_slots)
        {
            if (!_slots.TryGetValue(key, out slot))
            {
                _slots[key] = slot = new Slot();
            }

            slot.Users++;
        }

        try
        {
            await slot.Semaphore.WaitAsync(ct);
        }
        catch
        {
            Leave(key, slot);
            throw;
        }

        return new Releaser(this, key, slot);
    }

    // The slot goes with the last request that holds or waits for it.
    private void Leave((Guid, Guid, string) key, Slot slot)
    {
        lock (_slots)
        {
            if (--slot.Users == 0)
            {
                _slots.Remove(key);
                slot.Semaphore.Dispose();
            }
        }
    }

    private sealed class Slot
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);

        public int Users { get; set; }
    }

    private sealed class Releaser : IDisposable
    {
        private readonly BacklogForecastGate _gate;
        private readonly (Guid, Guid, string) _key;
        private readonly Slot _slot;
        private int _released;

        public Releaser(BacklogForecastGate gate, (Guid, Guid, string) key, Slot slot)
        {
            _gate = gate;
            _key = key;
            _slot = slot;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                _slot.Semaphore.Release();
                _gate.Leave(_key, _slot);
            }
        }
    }
}
