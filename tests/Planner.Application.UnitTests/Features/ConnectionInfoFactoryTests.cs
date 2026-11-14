using System.Security.Cryptography;
using Planner.Application.Abstractions.Security;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;
using Planner.Application.Features.Connections;
using Planner.Application.UnitTests.Fakes;

namespace Planner.Application.UnitTests.Features;

/// <summary>The decrypted connection of a tracker, and what happens when it cannot be decrypted (the Data Protection keys are gone).</summary>
public class ConnectionInfoFactoryTests
{
    /// <summary>What Data Protection does with a payload that its current keys cannot open.</summary>
    private sealed class LostKeysProtector : ISecretProtector
    {
        public string Protect(string plainText) => plainText;

        public string Unprotect(string protectedText) => throw new CryptographicException("The key {guid} was not found in the key ring.");
    }

    [Fact]
    public void Create_WithTheKeysAtHand_GivesTheCredentials()
    {
        var world = new TrackerWorld();
        var connection = world.AddConnection(token: "the-token");

        var info = world.Infos.Create(connection);

        info.IsSuccess.ShouldBeTrue();
        info.Value.Credentials.ShouldBeOfType<ApiTokenCredentials>().Token.ShouldBe("the-token");
    }

    [Fact]
    public void Create_WhenTheKeysAreLost_IsAConflictWithItsOwnCode_AndNeverTheCauseOrTheValue()
    {
        var world = new TrackerWorld();
        var connection = world.AddConnection(token: "the-token");

        var info = new ConnectionInfoFactory(new LostKeysProtector()).Create(connection);

        info.IsFailure.ShouldBeTrue();
        info.Error!.Code.ShouldBe("connection.credentials_unreadable");
        info.Error.Type.ShouldBe(ErrorType.Conflict);
        (info.Error.Message ?? string.Empty).ShouldNotContain("key ring", Case.Insensitive);
    }

    [Fact]
    public async Task TestConnection_WhenTheKeysAreLost_SaysSoAsAResult_AndRecordsNothing()
    {
        var world = new TrackerWorld();
        var connection = world.AddConnection();
        var before = (connection.Status, connection.LastCheckedAt);
        var handler = new TestConnectionHandler(world.CurrentUser, world.Connections, world.Adapters, new ConnectionInfoFactory(new LostKeysProtector()), world.Time);

        var result = await handler.HandleAsync(new TestConnectionCommand(connection.Id), TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Ok.ShouldBeFalse();
        result.Value.ErrorCode.ShouldBe("connection.credentials_unreadable");
        (connection.Status, connection.LastCheckedAt).ShouldBe(before, "nothing was checked, so nothing is recorded");
    }
}
