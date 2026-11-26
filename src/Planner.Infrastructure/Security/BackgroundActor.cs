using Planner.Application.Abstractions.Security;

namespace Planner.Infrastructure.Security;

/// <summary>Scoped holder of "on whose behalf" code without a request acts (the demo seeder). Nothing impersonates anybody by default.</summary>
public sealed class BackgroundActor : IBackgroundActor
{
    private Guid? _userId;

    public Guid? UserId => _userId;

    public IDisposable Impersonate(Guid userId)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("The user id must not be empty.", nameof(userId));
        }

        var previous = _userId;
        _userId = userId;
        return new Restore(() => _userId = previous);
    }

    private sealed class Restore : IDisposable
    {
        public Restore(Action restore)
        {
            _restore = restore;
        }

        private Action? _restore;

        public void Dispose()
        {
            _restore?.Invoke();
            _restore = null;
        }
    }
}
