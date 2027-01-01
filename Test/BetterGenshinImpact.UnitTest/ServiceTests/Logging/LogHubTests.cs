using System.Text;
using System.Text.Json;
using BetterGenshinImpact.GameTask.QuestVoice.Features.Diagnostics;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.Instance;
using BetterGenshinImpact.Service.Logging;
using Newtonsoft.Json.Linq;
using Serilog;
using Serilog.Events;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Logging;

/// <summary>日志汇总：各实例分开保留、按范围筛选、分批读取。</summary>
public class LogHubTests
{
    /// <summary>日志的起始时间。</summary>
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>日志中心。</summary>
    private readonly LogHub _hub = new();

    /// <summary>发布一条日志。</summary>
    private void Publish(string instanceId, int second, LogEventLevel level = LogEventLevel.Information)
        => _hub.Publish(new InstanceLogEntry(Start.AddSeconds(second), level, null, $"{instanceId}-{second}", null, "process", true), instanceId);

    /// <summary>一个实例的大量日志不会挤掉另一个实例的；合并后按时间排列，不受到达先后影响。</summary>
    [Fact]
    public void Replay_ShouldKeepEachInstanceAndSortByTime()
    {
        Publish("webview-a", 1000);
        for (var second = 0; second < LogHub.ReplayCapacity + 100; second++)
        {
            Publish("primary", second);
        }

        Publish("webview-a", 250);
        var logs = _hub.GetRecent(new LogFilter(LogEventLevel.Debug));
        Assert.Equal(LogHub.ReplayCapacity + 2, logs.Count);
        Assert.Equal(logs.OrderBy(log => log.TimestampUtc), logs);
        Assert.Equal(["webview-a-250", "webview-a-1000"],
            _hub.GetRecent(new LogFilter(LogEventLevel.Debug, "webview-a")).Select(log => log.Message));
    }

    /// <summary>转发的一批日志经实例通信后内容不变，最大的一批也不超过通信的大小限制。</summary>
    [Fact]
    public void Batch_ShouldFitInstanceMessage()
    {
        var text = new string('测', LogForwarder.MaxTextLength);
        var entry = new InstanceLogEntry(Start, LogEventLevel.Error, "Source", text, text, "process", true);
        var batch = JObject.FromObject(new InstanceLogBatch(Enumerable.Repeat(entry, LogForwarder.BatchSize).ToArray()), InstanceIpcProtocol.Serializer);
        Assert.InRange(Encoding.UTF8.GetByteCount(batch.ToString()), 1, InstanceIpcProtocol.MaxPayloadLength);
        Assert.Equal(entry, batch.ToObject<InstanceLogBatch>(InstanceIpcProtocol.Serializer)!.Entries[^1]);
    }

    /// <summary>主程序替账号写的日志（助手的操作）记在那个账号下，与它自己的日志一起显示。</summary>
    [Fact]
    public void AccountProperty_ShouldRouteLog()
    {
        using var logger = new LoggerConfiguration().WriteTo.Sink(new LogHubSink(_hub, null, "process")).CreateLogger();
        logger.ForContext(LogHubSink.AccountProperty, "webview-a").Information("AI 助手：{Text}", "点击 (960, 540)");
        logger.Information("主程序");
        Assert.Equal("AI 助手：点击 (960, 540)", _hub.FindLatest("webview-a", Start)?.Message);
        Assert.Equal("主程序", _hub.FindLatest(null, Start)?.Message);
        Assert.Null(_hub.FindLatest("webview-a", DateTimeOffset.UtcNow.AddMinutes(1)));
    }

    /// <summary>日志可以输出为对外 JSON，不含只供内部筛选的字段。</summary>
    [Fact]
    public void Log_ShouldBeSerializable()
    {
        Publish("webview-a", 1);
        var log = JsonSerializer.SerializeToNode(_hub.GetRecent(new LogFilter(LogEventLevel.Debug)), ExternalAccessJson.WriteOptions)![0]!;
        Assert.Equal(("webview-a", "Information"), ((string?)log["account"], (string?)log["level"]));
        Assert.Null(log["levelValue"]);
        Assert.Null(log["isUserVisible"]);
    }

    /// <summary>订阅只收到范围内的日志，并可以一次取出多条。</summary>
    [Fact]
    public async Task Subscription_ShouldFilterAndReadBatch()
    {
        var subscription = _hub.Subscribe(new LogFilter(LogEventLevel.Warning, "webview-a"));
        Publish("webview-a", 1);
        Publish("primary", 2, LogEventLevel.Error);
        for (var second = 3; second < 8; second++)
        {
            Publish("webview-a", second, LogEventLevel.Error);
        }

        Assert.Equal(3, (await subscription.ReadBatchAsync(3, default)).Count);
        Assert.Equal(["webview-a-6", "webview-a-7"], (await subscription.ReadBatchAsync(3, default)).Select(log => log.Message));
        _hub.Unsubscribe(subscription.Id);
        Assert.Empty(await subscription.ReadBatchAsync(3, default));
    }

    /// <summary>给用户看的日志与遮罩范围相同：不含自动配音的诊断日志，文字参数不加引号。</summary>
    [Fact]
    public void Sink_ShouldMarkUserVisibleLogs()
    {
        using var logger = new LoggerConfiguration().WriteTo.Sink(new LogHubSink(_hub, "acc", "process")).CreateLogger();
        logger.Information("交互或拾取：{Name}", "霜仙花");
        QuestVoiceLog.ForDiagnostic(logger).Information("诊断");

        var filter = new LogFilter(LogEventLevel.Information, "acc");
        Assert.Equal(2, _hub.GetRecent(filter).Count);
        Assert.Equal("交互或拾取：霜仙花", Assert.Single(_hub.GetRecent(filter with { UserVisibleOnly = true })).Message);
    }
}
