using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Features.Auth;
using Planner.Application.Features.Me;
using Planner.Domain.Integrations;

namespace Planner.Application.UnitTests.Fakes;

internal sealed class FakeCurrentUser : ICurrentUser
{
    public FakeCurrentUser(Guid? userId = null)
    {
        UserId = userId;
    }

    public Guid? UserId { get; }

    public bool IsAuthenticated => UserId is not null;

    public Guid RequireUserId() => UserId ?? throw new InvalidOperationException("Not authenticated.");
}

internal sealed class FakeMeQueries : IMeQueries
{
    private readonly MembershipDto[] _memberships;

    public FakeMeQueries(params MembershipDto[] memberships)
    {
        _memberships = memberships;
    }

    public Task<IReadOnlyList<MembershipDto>> GetMembershipsAsync(Guid userId, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<MembershipDto>>(_memberships);
}

internal sealed class FakeTrackerCatalog : ITrackerCatalog
{
    private readonly TrackerDescriptor[] _trackers;

    public FakeTrackerCatalog(params TrackerDescriptor[] trackers)
    {
        _trackers = trackers;
    }

    public IReadOnlyList<TrackerDescriptor> List() => _trackers;

    public static FakeTrackerCatalog Default() => new(
        new TrackerDescriptor(TrackerType.Jira, false),
        new TrackerDescriptor(TrackerType.Fake, true));
}

internal static class Opts
{
    public static IOptions<AuthOptions> Auth(bool allowRegistration) => Options.Create(new AuthOptions { AllowRegistration = allowRegistration });
}
