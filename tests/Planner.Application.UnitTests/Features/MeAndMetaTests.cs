using Microsoft.Extensions.Options;
using Planner.Application.Common;
using Planner.Application.Features.Me;
using Planner.Application.Features.Meta;
using Planner.Application.UnitTests.Fakes;
using Planner.Domain.Projects;

namespace Planner.Application.UnitTests.Features;

[Trait("UC", "UC-08")]
public class MeAndMetaTests
{
    private readonly FakeIdentityService _identity = new();

    [Fact]
    public async Task GetMe_WithMemberships_ReturnsThem()
    {
        var user = _identity.AddUser("a@b.co", "pw", "Ann");
        var memberships = new[]
        {
            new MembershipDto(Guid.NewGuid(), "Alpha", ProjectRole.TeamLead),
            new MembershipDto(Guid.NewGuid(), "Beta", ProjectRole.Developer),
        };
        var handler = new GetMeHandler(new FakeCurrentUser(user.Id), _identity, new FakeMeQueries(memberships));

        var result = await handler.HandleAsync(new GetMeQuery(), CancellationToken.None);

        result.Value.Id.ShouldBe(user.Id);
        result.Value.DisplayName.ShouldBe("Ann");
        result.Value.Memberships.ShouldBe(memberships);
    }

    [Fact]
    public async Task GetMe_WithoutMemberships_ReturnsEmptyList()
    {
        var user = _identity.AddUser("a@b.co", "pw");
        var handler = new GetMeHandler(new FakeCurrentUser(user.Id), _identity, new FakeMeQueries());

        var result = await handler.HandleAsync(new GetMeQuery(), CancellationToken.None);

        result.Value.Memberships.ShouldBeEmpty();
    }

    [Fact]
    public async Task GetMe_InactiveUser_IsUnauthorized()
    {
        var user = _identity.AddUser("a@b.co", "pw", isActive: false);
        var handler = new GetMeHandler(new FakeCurrentUser(user.Id), _identity, new FakeMeQueries());

        var result = await handler.HandleAsync(new GetMeQuery(), CancellationToken.None);

        result.Error!.Code.ShouldBe("auth.unauthorized");
        result.Error.Type.ShouldBe(ErrorType.Unauthorized);
    }

    [Fact]
    public async Task GetMe_UnknownUser_IsUnauthorized()
    {
        var handler = new GetMeHandler(new FakeCurrentUser(Guid.NewGuid()), _identity, new FakeMeQueries());

        var result = await handler.HandleAsync(new GetMeQuery(), CancellationToken.None);

        result.Error!.Code.ShouldBe("auth.unauthorized");
    }

    [Fact]
    public async Task GetMe_NotAuthenticated_IsUnauthorized()
    {
        var handler = new GetMeHandler(new FakeCurrentUser(), _identity, new FakeMeQueries());

        var result = await handler.HandleAsync(new GetMeQuery(), CancellationToken.None);

        result.Error!.Code.ShouldBe("auth.unauthorized");
    }

    private static GetMetaHandler MetaHandler(bool allowRegistration, string engine = "cluster", FakeTrackerCatalog? catalog = null, bool claudeAvailable = false)
        => new(
            Opts.Auth(allowRegistration),
            Options.Create(new ForecastingOptions { Engine = engine }),
            catalog ?? FakeTrackerCatalog.Default(),
            new FakeConceptExtractor { IsConfigured = claudeAvailable });

    [Fact]
    public async Task GetMeta_ReturnsVersionEngineCalibrationDefaultsAndTrackers()
    {
        var result = await MetaHandler(allowRegistration: true).HandleAsync(new GetMetaQuery(), CancellationToken.None);

        var meta = result.Value;
        meta.Version.ShouldNotBeNullOrEmpty();
        meta.Version.ShouldNotContain("+");
        meta.Engine.ShouldBe("cluster");
        meta.AvailableTextModes.ShouldBe(["words"]);
        meta.Calibration.Enabled.ShouldBeFalse();
        meta.ForecastParameterDefaults.ShouldBe(ForecastParameters.Default);
        meta.Trackers.Count.ShouldBe(2);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetMeta_RegistrationEnabled_FollowsConfiguration(bool allowRegistration)
    {
        var result = await MetaHandler(allowRegistration).HandleAsync(new GetMetaQuery(), CancellationToken.None);

        result.Value.RegistrationEnabled.ShouldBe(allowRegistration);
    }

    [Fact]
    public async Task GetMeta_AvailableTextModes_IncludeClaudeOnlyWhenAKeyIsConfigured()
    {
        (await MetaHandler(allowRegistration: false, claudeAvailable: true).HandleAsync(new GetMetaQuery(), CancellationToken.None)).Value.AvailableTextModes.ShouldBe(["words", "claude"]);
        (await MetaHandler(allowRegistration: false, claudeAvailable: false).HandleAsync(new GetMetaQuery(), CancellationToken.None)).Value.AvailableTextModes.ShouldBe(["words"]);
    }

    [Fact]
    public async Task GetMeta_Engine_FollowsConfiguration()
    {
        var result = await MetaHandler(allowRegistration: false, engine: "other").HandleAsync(new GetMetaQuery(), CancellationToken.None);

        result.Value.Engine.ShouldBe("other");
    }
}
