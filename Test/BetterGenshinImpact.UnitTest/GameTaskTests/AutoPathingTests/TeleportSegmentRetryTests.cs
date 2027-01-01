using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.GameTask.AutoPathing;
using BetterGenshinImpact.GameTask.AutoTrackPath;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoPathingTests;

/// <summary>覆盖地图追踪在传送边界交给路径段重试的异常类型。</summary>
public sealed class TeleportSegmentRetryTests
{
    /// <summary>传送因开图重试耗尽失败时，路径段收到可重试异常，原始异常链保留。</summary>
    [Fact]
    public async Task ExhaustedMapOpen_RetriesSegment()
    {
        var mapOpenFailure = new TpTask.BigMapOpenException();
        var teleportFailure = new InvalidOperationException("传送失败", mapOpenFailure);

        var retry = await Assert.ThrowsAsync<RetryException>(
            () => PathExecutor.TeleportForSegment(() => Task.FromException<(double, double)>(teleportFailure)));

        Assert.Equal(mapOpenFailure.Message, retry.Message);
        Assert.Same(teleportFailure, retry.InnerException);
    }

    /// <summary>一直打不开地图时，传送超时也能重试当前段，并保留超时和取消的原因。</summary>
    [Fact]
    public async Task MapOpenTimeout_RetriesSegment()
    {
        var cancellation = new TaskCanceledException();
        var timeout = new TpTask.BigMapOpenTimeoutException(cancellation);

        var retry = await Assert.ThrowsAsync<RetryException>(
            () => PathExecutor.TeleportForSegment(() => Task.FromException<(double, double)>(timeout)));

        Assert.Same(timeout, retry.InnerException);
        Assert.Same(cancellation, timeout.InnerException);
    }

    /// <summary>超时在等待中或等待前触发时都能识别，主动停止优先于超时。</summary>
    [Fact]
    public void MapOpenTimeout_RequiresDeadlineWithoutCallerCancellation()
    {
        var canceled = new CancellationToken(canceled: true);
        var running = CancellationToken.None;
        Exception[] interruptions = [new TaskCanceledException(), new NormalEndException("取消自动任务")];
        foreach (var error in interruptions)
        {
            Assert.True(TpTask.IsMapOpenTimeout(error, canceled, running));
            Assert.False(TpTask.IsMapOpenTimeout(error, running, running));
            Assert.False(TpTask.IsMapOpenTimeout(error, canceled, canceled));
        }

        Assert.False(TpTask.IsMapOpenTimeout(new TimeoutException(), canceled, running));
    }

    /// <summary>同样文本的通用传送失败和其他可重试原因仍按原样传给调用方。</summary>
    [Fact]
    public async Task OtherTeleportFailures_PassThrough()
    {
        var unmarkedMapOpenFailure = new RetryException(new TpTask.BigMapOpenException().Message);
        var failures = new[]
        {
            new InvalidOperationException("传送失败"),
            new InvalidOperationException("传送失败", unmarkedMapOpenFailure),
            new InvalidOperationException("传送失败", new RetryException("大地图范围识别失败"))
        };

        foreach (var failure in failures)
        {
            var propagated = await Assert.ThrowsAsync<InvalidOperationException>(
                () => PathExecutor.TeleportForSegment(() => Task.FromException<(double, double)>(failure)));
            Assert.Same(failure, propagated);
        }
    }

    /// <summary>传送取消和普通传送超时按原样传给调用方。</summary>
    [Fact]
    public async Task CancellationAndTimeout_PassThrough()
    {
        var cancellation = new OperationCanceledException();
        var timeout = new TimeoutException("单次传送超时", cancellation);

        Assert.Same(cancellation, await Assert.ThrowsAsync<OperationCanceledException>(
            () => PathExecutor.TeleportForSegment(() => Task.FromException<(double, double)>(cancellation))));
        Assert.Same(timeout, await Assert.ThrowsAsync<TimeoutException>(
            () => PathExecutor.TeleportForSegment(() => Task.FromException<(double, double)>(timeout))));
    }
}
