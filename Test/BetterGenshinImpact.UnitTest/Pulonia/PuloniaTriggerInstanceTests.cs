using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.Pulonia;

/// <summary>
/// 旧版触发器里的执行实例仍能读取，以及实例目录名与实例键的转换。
/// </summary>
public sealed class PuloniaTriggerInstanceTests
{
    /// <summary>旧计划的触发器带有执行实例：能读取，再次保存时去掉。</summary>
    [Fact]
    public void OldTriggerInstances_AreIgnored()
    {
        var plan = new PuloniaTaskPlan { Name = "旧计划", RootTask = new PuloniaTask { Name = "根" }, Triggers = [new PuloniaTaskTrigger()] };
        var document = JObject.Parse(PuloniaTaskJson.WritePlan(plan));
        document["triggers"]![0]!["instances"] = new JArray("primary", "webview:a");

        var read = PuloniaTaskJson.ReadPlan(document.ToString());

        Assert.Equal(plan.Triggers[0].Id, Assert.Single(read.Triggers).Id);
        Assert.Null(JObject.Parse(PuloniaTaskJson.WritePlan(read))["triggers"]![0]!["instances"]);
    }

    /// <summary>实例目录名与实例键互相转换；无法识别或不合法的目录名返回 null。</summary>
    [Theory]
    [InlineData("primary", "primary")]
    [InlineData("child_session", "child_session")]
    [InlineData("webview-小号a", "webview:小号a")]
    [InlineData("webview-", null)]
    [InlineData("webview-ABC", null)]
    [InlineData("webview:abc", null)]
    [InlineData("other", null)]
    public void InstanceKeyFromDirectoryName(string directoryName, string? expected)
    {
        Assert.Equal(expected, PuloniaInstanceKey.TryFromDirectoryName(directoryName));
        if (expected is not null)
            Assert.Equal(directoryName, PuloniaInstanceKey.ToDirectoryName(expected));
    }
}
