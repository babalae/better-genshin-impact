using BetterGenshinImpact.GameTask.ResinPlan;
using BetterGenshinImpact.GameTask.ResinPlan.Calendar;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Infrastructure.Cache;
using Microsoft.Extensions.Logging.Abstractions;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ResinPlanTests;

/// <summary>体力活动日历：内置时间、爆发期推算、wiki 数据解析，以及只在附加调试器时生效的模拟时间。</summary>
public sealed class ResinEventCalendarTests
{
    /// <summary>wiki 查询结果的实际格式：一条新的地脉移涌、一条不认识的系列和一条缺少结束时间的记录。</summary>
    private const string WikiJson = """
        {"query":{"results":{
          "「地脉移涌」第二十三期":{"printouts":{"系列":["地脉移涌"],"开始时间":[{"timestamp":"1800244800","raw":"1/2027/1/18/4/0/0/0"}],"结束时间":[{"timestamp":"1800849540","raw":"1/2027/1/25/3/59/0/0"}]}},
          "其他活动":{"printouts":{"系列":["其他"],"开始时间":[{"timestamp":"1796616000"}],"结束时间":[{"timestamp":"1797220740"}]}},
          "「盛材移涌」未公布":{"printouts":{"系列":["盛材移涌"],"开始时间":[{"timestamp":"1800244800"}],"结束时间":[]}}
        }}}
        """;

    /// <summary>推算的爆发期与已公布的历次时间一致（5.7、6.8～7.2 版本），并给出下一期。</summary>
    [Theory]
    [InlineData("2025-06-25 10:00", "2025-06-25 10:00", "2025-07-05 03:59")]
    [InlineData("2026-06-01 12:00", "2026-05-27 10:00", "2026-06-06 03:59")]
    [InlineData("2026-08-20 12:00", "2026-08-19 10:00", "2026-08-29 03:59")]
    [InlineData("2026-10-10 03:58", "2026-09-30 10:00", "2026-10-10 03:59")]
    [InlineData("2026-10-10 03:59", "2026-11-11 10:00", "2026-11-21 03:59")]
    [InlineData("2026-12-19 12:00", "2026-12-23 10:00", "2027-01-02 03:59")]
    public void Burst_FollowsVersionCycle(string now, string start, string end)
        => Assert.Equal(new ResinEventWindow(ResinCalendarEvent.StygianBurst, DateTime.Parse(start), DateTime.Parse(end)),
            ResinEventCalendar.BuiltIn.FindCurrentOrNext(ResinCalendarEvent.StygianBurst, DateTime.Parse(now)));

    /// <summary>报告与活动页识别结果格式相同：开放中的移涌带每日 3 次双倍，边界时刻按 [开始, 结束) 判断。</summary>
    [Theory]
    [InlineData("2026-12-07 03:59", null, StygianBurstState.Ended)]
    [InlineData("2026-12-07 04:00", ResinPlanOverflowEvent.LeyLineOverflow, StygianBurstState.Ended)]
    [InlineData("2026-10-27 12:00", ResinPlanOverflowEvent.BlessingOverflow, StygianBurstState.Ended)]
    [InlineData("2026-09-15 12:00", ResinPlanOverflowEvent.MaterialOverflow, StygianBurstState.Ended)]
    [InlineData("2026-12-24 12:00", null, StygianBurstState.Active)]
    public void Report_DescribesEventsAtTime(string now, ResinPlanOverflowEvent? overflow, StygianBurstState burst)
    {
        var report = ResinEventCalendar.BuiltIn.CreateReport(DateTime.Parse(now));
        Assert.True(report.Recognized);
        Assert.Equal(burst, report.StygianBurst);
        Assert.Equal(overflow, report.Overflows.SingleOrDefault()?.Event);
        Assert.All(report.Overflows, item => Assert.Equal((3, 3), (item.RemainingClaims, item.DailyClaims)));
    }

    /// <summary>日历按天绘制：当天只要有一段时间开放就算开放，开始前一天和结束当天 04:00 之后不算。</summary>
    [Fact]
    public void IsOpen_ChecksWholeGameDay()
    {
        bool Open(ResinCalendarEvent kind, int month, int day)
        {
            var start = new DateTime(2026, month, day, 4, 0, 0);
            return ResinEventCalendar.BuiltIn.IsOpen(kind, start, start.AddDays(1));
        }

        Assert.Equal([false, true, true, false], new[] { 6, 7, 13, 14 }.Select(day => Open(ResinCalendarEvent.LeyLineOverflow, 12, day)));
        Assert.Equal([false, true], new[] { 22, 23 }.Select(day => Open(ResinCalendarEvent.StygianBurst, 12, day)));
        Assert.Equal([true, false], new[] { 20, 21 }.Select(day => Open(ResinCalendarEvent.StygianBurst, 11, day)));
    }

    /// <summary>解析 wiki 数据：时间戳按服务器时间还原，不认识的系列与不完整的记录忽略；没有结果时 results 为空数组。</summary>
    [Fact]
    public void Parse_ReadsWikiResults()
    {
        var window = Assert.Single(ResinEventCalendarService.Parse(WikiJson));
        Assert.Equal(new ResinEventWindow(ResinCalendarEvent.LeyLineOverflow, new DateTime(2027, 1, 18, 4, 0, 0), new DateTime(2027, 1, 25, 3, 59, 0)), window);
        Assert.Empty(ResinEventCalendarService.Parse("""{"query":{"results":[]}}"""));
        Assert.Empty(ResinEventCalendarService.Parse("""{"error":{"code":"x"}}"""));

        // 合并后内置的往期仍在，新的一期成为下一期
        var merged = ResinEventCalendar.BuiltIn.Merge([window]);
        var now = new DateTime(2026, 12, 19);
        Assert.Null(ResinEventCalendar.BuiltIn.FindCurrentOrNext(ResinCalendarEvent.LeyLineOverflow, now));
        Assert.Equal(window, merged.FindCurrentOrNext(ResinCalendarEvent.LeyLineOverflow, now));
        Assert.Equal(new DateTime(2026, 12, 7, 4, 0, 0), merged.FindPrevious(ResinCalendarEvent.LeyLineOverflow, now)?.Start);
    }

    /// <summary>服务：错误页面不写入缓存并沿用内置数据；取得有效数据后更新日历；网络失败不抛出异常。</summary>
    [Theory]
    [InlineData(WikiJson, true)]
    [InlineData("<html></html>", false)]
    [InlineData("""{"query":{"results":[]}}""", false)]
    [InlineData(null, false)]
    public async Task Service_FallsBackToBuiltInData(string? content, bool updated)
    {
        var cache = new PassThroughCache();
        var service = new ResinEventCalendarService(new StubClientFactory(content), cache, NullLogger<ResinEventCalendarService>.Instance);
        var calendar = await service.LoadAsync();
        Assert.Equal(updated, service.IsUpdated);
        Assert.Equal(updated, cache.Stored);
        Assert.Same(calendar, service.Current);
        Assert.Equal(updated, calendar.FindCurrentOrNext(ResinCalendarEvent.LeyLineOverflow, new DateTime(2026, 12, 19)) is not null);
        Assert.NotNull(calendar.FindPrevious(ResinCalendarEvent.LeyLineOverflow, new DateTime(2026, 12, 19)));
    }

    /// <summary>模拟时间只在附加调试器时生效；分离调试器或清除后恢复真实的服务器时间。</summary>
    [Fact]
    public void Clock_SimulatesOnlyWithDebugger()
    {
        var attached = true;
        var clock = new ResinPlanClock(new FixedServerTime(), () => attached) { SimulatedTime = new DateTime(2026, 9, 30, 12, 0, 0) };
        Assert.Equal(new DateTime(2026, 9, 30, 12, 0, 0), clock.Now);
        attached = false;
        Assert.Null(clock.SimulatedTime);
        Assert.Equal(new DateTime(2026, 12, 19, 8, 0, 0), clock.Now);
        attached = true;
        clock.SimulatedTime = null;
        Assert.Equal(new DateTime(2026, 12, 19, 8, 0, 0), clock.Now);
    }

    /// <summary>固定的服务器时间。</summary>
    internal sealed class FixedServerTime : IServerTimeProvider
    {
        /// <inheritdoc />
        public DateTimeOffset GetServerTimeNow() => new(2026, 12, 19, 8, 0, 0, GetServerTimeOffset());

        /// <inheritdoc />
        public TimeSpan GetServerTimeOffset() => TimeSpan.FromHours(8);
    }

    /// <summary>不落盘的缓存，只记录内容是否会被保存。</summary>
    internal sealed class PassThroughCache : IFileCache
    {
        /// <summary>是否取得了可以缓存的内容。</summary>
        public bool Stored { get; private set; }

        /// <inheritdoc />
        public async Task<byte[]?> GetOrAddBytesAsync(CachePartition partition, string key,
            Func<CancellationToken, Task<byte[]?>> factory, CancellationToken ct = default)
        {
            var bytes = await factory(ct);
            Stored = bytes is { Length: > 0 };
            return bytes;
        }

        /// <inheritdoc />
        public void Remove(CachePartition partition, string key)
        {
        }

        /// <inheritdoc />
        public void RetainOnly(CachePartition partition, IReadOnlyCollection<string> keys)
        {
        }
    }

    /// <summary>返回固定内容的客户端工厂；内容为 null 时模拟断网。</summary>
    /// <param name="content">响应内容。</param>
    internal sealed class StubClientFactory(string? content) : IHttpClientFactory
    {
        /// <inheritdoc />
        public HttpClient CreateClient(string name) => new(new StubHandler(content));
    }

    /// <summary>不访问网络的消息处理器。</summary>
    /// <param name="content">响应内容。</param>
    private sealed class StubHandler(string? content) : HttpMessageHandler
    {
        /// <inheritdoc />
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => content is null
                ? throw new HttpRequestException("断网")
                : Task.FromResult(new HttpResponseMessage { Content = new StringContent(content) });
    }
}
