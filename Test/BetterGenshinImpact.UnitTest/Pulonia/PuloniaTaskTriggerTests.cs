using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.Pulonia;

/// <summary>Cron 的计算规则，以及只运行计划中一个任务时的准备范围。</summary>
public sealed class PuloniaTaskTriggerTests : IDisposable
{
    /// <summary>本测试独占临时目录。</summary>
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bgi-" + BetterGenshinImpact.Helpers.ShortId.Create(null, 8));

    /// <summary>常见日周月和数字 Cron 的下次发生采用明确时区。</summary>
    [Theory]
    [InlineData("0 4 * * *", "2026-10-04T03:59:00+08:00", "2026-10-04T04:00:00+08:00")]
    [InlineData("0 4 * * 1", "2026-10-04T04:00:00+08:00", "2026-10-05T04:00:00+08:00")]
    [InlineData("0 4 31 * *", "2026-04-01T00:00:00+08:00", "2026-05-31T04:00:00+08:00")]
    [InlineData("*/15 4,20 * * *", "2026-10-04T04:45:00+08:00", "2026-10-04T20:00:00+08:00")]
    [InlineData("0 4 * * 7", "2026-10-03T12:00:00+08:00", "2026-10-04T04:00:00+08:00")]
    public void Cron_NextUsesCalendarAndTimezone(string cron, string after, string expected)
        => Assert.Equal(DateTimeOffset.Parse(expected).ToUniversalTime(), new PuloniaCronExpression(cron)
            .Next(DateTimeOffset.Parse(after), TimeSpan.FromHours(8)));

    /// <summary>不接受 Quartz、越界字段及零步长。</summary>
    [Theory]
    [InlineData("0 0 4 * * *")]
    [InlineData("60 4 * * *")]
    [InlineData("0 24 * * *")]
    [InlineData("*/0 4 * * *")]
    [InlineData("0 4 ? * 1")]
    [InlineData("0 4 L * *")]
    [InlineData("0 4 * * MON")]
    [InlineData("0, 4 * * *")]
    public void Cron_RejectsUnsupportedDialect(string cron) => Assert.Throws<FormatException>(() => new PuloniaCronExpression(cron));

    /// <summary>服务器时区是固定偏移：美服在美国夏令时切换日也按 UTC-5 计算，每天恰好一次，Latest 与 Next 解释一致。</summary>
    [Fact]
    public void Cron_FixedOffsetIgnoresDaylightSaving()
    {
        var offset = PuloniaTaskSchedule.GetUtcOffset(PuloniaTaskServerTimeZone.America);
        var cron = new PuloniaCronExpression("30 2 * * *");
        var first = DateTimeOffset.Parse("2026-03-08T07:30:00Z");
        Assert.Equal(first, cron.Next(DateTimeOffset.Parse("2026-03-08T05:00:00Z"), offset));
        Assert.Equal(first.AddDays(1), cron.Next(first, offset));
        Assert.Equal(first, cron.Latest(first.AddHours(1), first.AddHours(-2), offset));
    }

    /// <summary>日与星期限制取交集，不把“月1号且周一”解释成每周一。</summary>
    [Fact]
    public void Cron_DayAndWeekdayUseIntersection()
        => Assert.Equal(DateTimeOffset.Parse("2026-06-01T04:00:00Z"), new PuloniaCronExpression("0 4 1 * 1")
            .Next(DateTimeOffset.Parse("2026-04-02T00:00:00Z"), TimeSpan.Zero));

    /// <summary>子树范围不准备被排除资源，同时保留目标稳定地址。</summary>
    [Fact]
    public async Task Builder_SubtreeDoesNotReadOtherResources()
    {
        using var store = new PuloniaTaskStore(_directory);
        var plan = Plan();
        var target = plan.RootTask.Children[0];
        plan.RootTask.Children.Add(new PuloniaTask { Name = "无关资源", TaskType = "pathing", Path = "User/AutoPathing/not-found.json" });
        var snapshot = await new PuloniaTaskBuilder(store).BuildAsync(plan, new PuloniaTaskBuildOptions
        { TargetTaskId = target.Id, Definitions = new PuloniaTestTaskExecutor(new PuloniaTestTaskRegistry()).Definitions.ToList() });
        Assert.True(snapshot.RootTask.Children[0].IsEnabled);
        Assert.False(snapshot.RootTask.Children[1].IsEnabled);
        Assert.EndsWith("/" + target.Id, snapshot.RootTask.Children[0].TaskAddress);
    }

    /// <summary>只清理本测试生成且校验过的独占临时目录。</summary>
    public void Dispose()
    {
        var path = Path.GetFullPath(_directory);
        if (!path.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileName(path).StartsWith("bgi-", StringComparison.Ordinal))
            throw new InvalidOperationException("测试清理目标越界。");
        if (Directory.Exists(path)) Directory.Delete(path, true);
    }

    /// <summary>建立不依赖游戏的可运行计划。</summary>
    private static PuloniaTaskPlan Plan(string operation = "sample.sum") => new()
    { Name = "触发测试", RootTask = new PuloniaTask { Name = "根", Children = [new PuloniaTask
        { Name = "计算", TaskType = PuloniaTestTaskExecutor.TaskType, Parameters = new JObject { ["operation"] = operation, ["values"] = new JArray(1, 2) } }] } };
}
