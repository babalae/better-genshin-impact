using BetterGenshinImpact.Service.ChildSession;

namespace BetterGenshinImpact.UnitTest.CoreTests.ChildSessionTests;

public class ChildSessionOwnershipTests
{
    [Fact]
    public void ExistingSession_IsNotOwnedEvenAfterConnecting()
    {
        var ownership = new ChildSessionOwnership();
        ownership.Update(7, connected: false);
        Assert.Null(ownership.OwnedSessionId);

        ownership.BeginConnection(7);
        ownership.Update(7, connected: true);
        Assert.Null(ownership.OwnedSessionId);
    }

    [Fact]
    public void CreatedSession_RemainsOwnedAcrossDisconnectAndReconnect()
    {
        var ownership = new ChildSessionOwnership();
        ownership.BeginConnection(null);
        ownership.Update(7, connected: false);
        Assert.Null(ownership.OwnedSessionId);

        ownership.Update(7, connected: true);
        Assert.Equal(7u, ownership.OwnedSessionId);
        ownership.Update(7, connected: false);
        Assert.Equal(7u, ownership.OwnedSessionId);
        ownership.BeginConnection(7);
        ownership.Update(7, connected: true);
        Assert.Equal(7u, ownership.OwnedSessionId);
    }

    [Fact]
    public void FailedConnection_DoesNotClaimExternalSessionOnRetry()
    {
        var ownership = new ChildSessionOwnership();
        ownership.BeginConnection(null);
        ownership.CancelConnection();
        ownership.Update(7, connected: true);
        Assert.Null(ownership.OwnedSessionId);

        ownership.BeginConnection(7);
        ownership.Update(7, connected: true);
        Assert.Null(ownership.OwnedSessionId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(8u)]
    public void SessionEndedOrReplaced_ClearsOwnershipEvenIfIdIsReused(uint? nextSessionId)
    {
        var ownership = new ChildSessionOwnership();
        ownership.BeginConnection(null);
        ownership.Update(7, connected: true);

        ownership.Update(nextSessionId, connected: true);
        Assert.Null(ownership.OwnedSessionId);
        ownership.Update(7, connected: true);
        Assert.Null(ownership.OwnedSessionId);
    }
}
