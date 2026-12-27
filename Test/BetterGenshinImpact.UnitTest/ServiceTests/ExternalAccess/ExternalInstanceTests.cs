using BetterGenshinImpact.Service.ExternalAccess;
using BetterGenshinImpact.Service.ExternalAccess.Instances;
using BetterGenshinImpact.Service.Instance;

namespace BetterGenshinImpact.UnitTest.ServiceTests.ExternalAccess;

/// <summary>检查实例身份、状态推导和多实例共用的令牌。</summary>
public class ExternalInstanceTests
{
    /// <summary>固定的当前时间。</summary>
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);

    /// <summary>云原神实例的 ID 只含 ASCII 字符，忽略大小写，不同实例不同。</summary>
    [Fact]
    public void WebViewIdentity_ShouldBeStable()
    {
        var identity = ExternalInstanceIdentity.ForWebView("小号A");
        Assert.Matches("^webview-[0-9a-f]{8}$", identity.Id);
        Assert.Equal(identity.Id, ExternalInstanceIdentity.ForWebView("小号a").Id);
        Assert.NotEqual(identity.Id, ExternalInstanceIdentity.ForWebView("小号B").Id);
        Assert.Equal($"http://127.0.0.1:30649/i/{identity.Id}/api/v1", identity.GetBaseUrl(30649));
        Assert.Equal("http://127.0.0.1:30648/api/v1", ExternalInstanceIdentity.Primary.GetBaseUrl(30648));
    }

    /// <summary>按事实推导状态：只有上报了端口才是就绪，等待超过两分钟视为不可用。</summary>
    [Theory]
    [InlineData(false, null, null, null, null, ExternalInstanceState.Stopped)]
    [InlineData(true, null, null, 10, null, ExternalInstanceState.Starting)]
    [InlineData(true, null, null, 121, null, ExternalInstanceState.Unavailable)]
    [InlineData(true, 30649, null, 10, null, ExternalInstanceState.Ready)]
    [InlineData(true, null, "没有启用 HTTP API。", 10, null, ExternalInstanceState.Unavailable)]
    [InlineData(false, null, null, null, "登录失败", ExternalInstanceState.Unavailable)]
    public void State_ShouldFollowFacts(bool isRunning, int? port, string? message, int? startingSeconds, string? failure,
        ExternalInstanceState expected)
    {
        var report = port is null && message is null ? null : new ExternalAccessReport { Port = port, Message = message };
        var instance = new ExternalInstanceFacts(isRunning, report,
                startingSeconds is { } seconds ? Now.AddSeconds(-seconds) : null, failure)
            .Resolve(ExternalInstanceIdentity.ChildSession, Now);

        Assert.Equal(expected, instance.State);
        Assert.Equal(port is not null, instance.BaseUrl is not null);
        Assert.Equal(expected == ExternalInstanceState.Unavailable, instance.Message is not null);
    }

    /// <summary>任一实例重新生成令牌后，其他实例读取到新令牌，旧令牌失效。</summary>
    [Fact]
    public void Token_ShouldBeSharedByFile()
    {
        var directory = Path.Combine(Path.GetTempPath(), "bgi-token-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(directory, "token.json");
            var primary = new ExternalAccessTokenService(path);
            var child = new ExternalAccessTokenService(path);
            Assert.False(primary.IsValid(null));
            var oldToken = primary.EnsureToken();
            Assert.True(child.IsAuthorized($"Bearer {oldToken}"));

            // 文件时间精度有限，明确改为不同的时间
            var newToken = primary.RegenerateToken();
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));
            Assert.False(child.IsValid(oldToken));
            Assert.True(child.IsValid(newToken));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}
