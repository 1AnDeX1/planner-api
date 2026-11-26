namespace Planner.Application.Features.Forecasts;

/// <summary>
/// Lets one creation at a time run for a forecast, so that a double click does not make two issues (plan 15). Nobody waits: a request that
/// finds the forecast taken is turned away at once. A request that waited would find the forecast still unlinked after an unclear outcome of
/// the first one and send the issue again.
/// <para>It holds in this process only: with several instances of the API two requests for one forecast could still both reach the tracker
/// (that would need an advisory lock in the database; docs/adr/0016).</para>
/// The key includes the caller, so that a member who names someone else's forecast learns nothing about it and holds nothing back.
/// </summary>
public sealed class ForecastIssueGate
{
    private readonly HashSet<(Guid ForecastId, Guid UserId)> _held = [];

    /// <summary>How many creations run now (for tests).</summary>
    public int Count
    {
        get
        {
            lock (_held)
            {
                return _held.Count;
            }
        }
    }

    /// <summary>Takes the forecast if it is free; dispose the result to free it. Null: a creation for it is running.</summary>
    public IDisposable? TryEnter(Guid forecastId, Guid userId)
    {
        var key = (forecastId, userId);
        lock (_held)
        {
            return _held.Add(key) ? new Releaser(this, key) : null;
        }
    }

    private void Leave((Guid, Guid) key)
    {
        lock (_held)
        {
            _held.Remove(key);
        }
    }

    private sealed class Releaser : IDisposable
    {
        private readonly ForecastIssueGate _gate;
        private readonly (Guid, Guid) _key;
        private int _released;

        public Releaser(ForecastIssueGate gate, (Guid, Guid) key)
        {
            _gate = gate;
            _key = key;
        }

        public void Dispose()
        {
            // Once only: a second call must not free what someone else has taken since.
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                _gate.Leave(_key);
            }
        }
    }
}
