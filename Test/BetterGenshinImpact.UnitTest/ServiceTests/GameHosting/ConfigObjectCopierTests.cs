using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service;

namespace BetterGenshinImpact.UnitTest.ServiceTests.GameHosting;

/// <summary>后台进程重新读取设置：内容更新到正在使用的对象上，监听和绑定不中断。</summary>
public class ConfigObjectCopierTests
{
    /// <summary>只通知不同的项，嵌套对象不替换，复制后两份内容相同。</summary>
    [Fact]
    public void Copy_ShouldUpdateInPlace()
    {
        var source = new AccountConfig();
        source.AutoPickConfig.Enabled = !source.AutoPickConfig.Enabled;
        source.AutoFightConfig.StrategyName = "新的策略";
        var target = new AccountConfig();
        var pick = target.AutoPickConfig;
        List<string?> changes = [];
        pick.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        var expected = System.Text.Json.JsonSerializer.Serialize(source, ConfigService.JsonOptions);

        ConfigObjectCopier.Copy(source, target);

        Assert.Same(pick, target.AutoPickConfig);
        Assert.Equal([nameof(pick.Enabled)], changes);
        Assert.Equal(expected, System.Text.Json.JsonSerializer.Serialize(target, ConfigService.JsonOptions));
    }
}
