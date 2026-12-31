using BetterGenshinImpact.Pulonia.Services;

namespace BetterGenshinImpact.UnitTest.Pulonia;

/// <summary>简单日程与 Cron 的双向转换和普通话描述。</summary>
public sealed class PuloniaSimpleScheduleTests
{
    /// <summary>简单设置生成的 Cron 能原样识别回来，描述符合直觉。</summary>
    [Theory]
    [InlineData("0 4 * * *", "每天 04:00")]
    [InlineData("10 4 * * 1", "每周一 04:10")]
    [InlineData("0 9 * * 1-5", "每周一至周五 09:00")]
    [InlineData("30 20 * * 0,6", "每周六、周日 20:30")]
    [InlineData("0 4 * * 1,3,5", "每周一、周三、周五 04:00")]
    [InlineData("0 4 16 * *", "每月 16 日 04:00")]
    [InlineData("0 4/6 * * *", "每 6 小时（04:00、10:00、16:00、22:00）")]
    [InlineData("0 */12 * * *", "每 12 小时（00:00、12:00）")]
    [InlineData("15 * * * *", "每小时的 15 分")]
    [InlineData("0 */2 * * *", "每 2 小时（从 00:00 起）")]
    public void SimpleCron_RoundTripsAndDescribes(string cron, string description)
    {
        Assert.True(PuloniaSimpleSchedule.TryParse(cron, out var schedule));
        Assert.Equal(cron, schedule.ToCron());
        Assert.Equal(description, schedule.Describe());
        Assert.Equal(description, PuloniaCronDescriber.Describe(cron));
    }

    /// <summary>等价写法会被识别并规范化：7 视为周日，七天全选视为每天。</summary>
    [Theory]
    [InlineData("0 4 * * 7", "0 4 * * 0")]
    [InlineData("0 4 * * 0-6", "0 4 * * *")]
    [InlineData("0 * * * *", "0 * * * *")]
    public void SimpleCron_NormalizesEquivalentForms(string cron, string normalized)
    {
        Assert.True(PuloniaSimpleSchedule.TryParse(cron, out var schedule));
        Assert.Equal(normalized, schedule.ToCron());
    }

    /// <summary>简单设置无法无损表示的 Cron 保持 Cron 模式，描述仍可读且不抛出。</summary>
    [Theory]
    [InlineData("*/15 4,20 * * *", "每天 4点、20点，每 15 分钟")]
    [InlineData("*/30 * * * *", "每 30 分钟")]
    [InlineData("0 4,16 * * *", "每天 04:00、16:00")]
    [InlineData("0 4 1 * 1", "每月1日 且为周一 04:00")]
    [InlineData("0 10/6 * * *", "每天 从 10点起每 6 小时，第 0 分")]
    public void ComplexCron_StaysAdvancedButIsDescribed(string cron, string description)
    {
        Assert.False(PuloniaSimpleSchedule.TryParse(cron, out _));
        Assert.Equal(description, PuloniaCronDescriber.Describe(cron));
    }

    /// <summary>每周未选择任何一天时拒绝生成表达式。</summary>
    [Fact]
    public void Weekly_RequiresAtLeastOneDay()
        => Assert.Throws<FormatException>(() => new PuloniaSimpleSchedule { Repeat = PuloniaSimpleRepeat.Weekly, Weekdays = [] }.ToCron());
}
