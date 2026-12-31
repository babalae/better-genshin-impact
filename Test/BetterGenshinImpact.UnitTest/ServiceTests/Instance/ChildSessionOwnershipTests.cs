using BetterGenshinImpact.Service.ChildSession;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Instance;

/// <summary>判断桌面分身是否由本程序创建：只有自己创建的才能注销。</summary>
public class ChildSessionOwnershipTests
{
    /// <summary>主程序重启后接回上一次创建的分身；会话被替换后不再算自己的。</summary>
    [Fact]
    public void Adopt_ShouldOwnUntilSessionChanges()
    {
        var ownership = new ChildSessionOwnership();
        ownership.BeginConnection(existingSessionId: 3);
        ownership.Update(3, connected: true);
        Assert.Null(ownership.OwnedSessionId);

        ownership.Adopt(3);
        ownership.Update(3, connected: false);
        Assert.Equal(3u, ownership.OwnedSessionId);

        ownership.Update(4, connected: true);
        Assert.Null(ownership.OwnedSessionId);
    }
}
