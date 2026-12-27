using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Plugins.Pluggables;
using BetterGenshinImpact.GameTask.AutoPick;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoPickTests;

/// <summary>
/// 可插拔能力“拾取文字识别”的声明
/// </summary>
public class PickTextRecognizerTests
{
    /// <summary>
    /// 默认使用内置的 Paddle，滚轮拾取固定使用的标识与它的注册标识一致
    /// </summary>
    [Fact]
    public void DefaultImplementation_IsBuiltinPaddle()
    {
        var registry = new PluggableRegistry([typeof(IPickTextRecognizer).Assembly], new PluginConfig());

        var effective = registry.GetSelection<IPickTextRecognizer>().Effective;

        Assert.Equal(PaddlePickTextRecognizer.ImplementationId, effective.Id);
        Assert.Equal(typeof(PaddlePickTextRecognizer), effective.ImplementationType);
        Assert.True(effective.IsDefault);
    }
}
