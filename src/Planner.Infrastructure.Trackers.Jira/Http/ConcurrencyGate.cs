using System.Collections.Concurrent;

namespace Planner.Infrastructure.Trackers.Jira.Http;

/// <summary>Allows at most <c>MaxConcurrentRequests</c> requests at a time per host (Jira limits the load a client may cause).</summary>
internal sealed class ConcurrencyGate
{
    private readonly int _maxConcurrentRequests;

    public ConcurrencyGate(int maxConcurrentRequests)
    {
        _maxConcurrentRequests = maxConcurrentRequests;
    }

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.OrdinalIgnoreCase);

    public async Task<IDisposable> EnterAsync(Uri uri, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(uri);

        var gate = _gates.GetOrAdd(uri.Authority, _ => new SemaphoreSlim(_maxConcurrentRequests, _maxConcurrentRequests));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        return new Releaser(gate);
    }

    private sealed class Releaser : IDisposable
    {
        private readonly SemaphoreSlim _gate;

        public Releaser(SemaphoreSlim gate)
        {
            _gate = gate;
        }

        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                _gate.Release();
            }
        }
    }
}

/// <summary>The handler that applies the <see cref="ConcurrencyGate"/> to every attempt, inside the retry so that a pause between attempts holds no slot.</summary>
internal sealed class ConcurrencyGateHandler : DelegatingHandler
{
    private readonly ConcurrencyGate _gate;

    public ConcurrencyGateHandler(ConcurrencyGate gate)
    {
        _gate = gate;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var slot = await _gate.EnterAsync(request.RequestUri!, cancellationToken).ConfigureAwait(false);
        return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }
}
