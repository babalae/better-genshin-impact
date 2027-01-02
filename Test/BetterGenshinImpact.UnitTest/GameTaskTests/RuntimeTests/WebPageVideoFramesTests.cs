using System.Diagnostics;
using System.Runtime.InteropServices;
using BetterGenshinImpact.GameTask.Runtime.WebPage;
using Fischless.GameCapture.Graphics.Helpers;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.RuntimeTests;

/// <summary>网页版云原神视频流的共享内存协议。用一个线程代替页面，按 ys-video-stream.js 的规则写入画面。</summary>
public sealed unsafe class WebPageVideoFramesTests : IDisposable
{
    /// <summary>测试画面的尺寸，等于真实画面，便于暴露读写冲突。</summary>
    private const int Width = 1920, Height = 1080;

    /// <summary>代替共享内存。</summary>
    private readonly int* _memory = (int*)NativeMemory.AllocZeroed((nuint)WebPageVideoFrames.TotalBytes);

    private readonly WebPageVideoFrames _frames = new();
    private readonly CancellationTokenSource _stop = new();
    private Thread? _page;

    /// <summary>画面中可以表示的帧号数量，超过后从 0 重新开始。</summary>
    private const int NumberCount = 200;

    /// <summary>页面收到的视频帧数、写入共享内存的帧数。</summary>
    private int _arrived, _copied;

    public WebPageVideoFramesTests() => _frames.Attach((nint)_memory);

    /// <summary>还没有画面时返回 null；超时一次后不再等待，直到出现新画面。</summary>
    [Fact]
    public void Read_WithoutFrames_WaitsOnlyOnce()
    {
        Assert.False(_frames.HasFrame);
        Assert.Null(_frames.Read(16));

        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 20; i++)
        {
            Assert.Null(_frames.Read(16));
        }

        Assert.True(watch.ElapsedMilliseconds < 80, $"{watch.ElapsedMilliseconds} ms");
    }

    /// <summary>拿到的画面不早于调用时刻，且只复制需要的帧。</summary>
    [Fact]
    public void Read_ReturnsFrameAfterRequest_AndCopiesOnDemand()
    {
        StartPage(intervalMs: 5);
        using (_frames.Read(16))
        {
        }

        const int reads = 10;
        var copiedBefore = Volatile.Read(ref _copied);
        for (var i = 0; i < reads; i++)
        {
            Thread.Sleep(60);
            var arrived = Volatile.Read(ref _arrived);
            using var frame = _frames.Read(16);
            Assert.NotNull(frame);
            // 帧号循环使用，差值落在后半圈说明画面早于调用时刻
            Assert.True((ReadNumber(frame) - arrived % NumberCount + NumberCount) % NumberCount < NumberCount / 2, "拿到了调用之前的画面");
        }

        Assert.InRange(Volatile.Read(ref _copied) - copiedBefore, reads, reads + 2);
    }

    /// <summary>视频流卡住后返回最后一帧，恢复后继续取到新画面。</summary>
    [Fact]
    public void Read_AfterStall_ReturnsLastFrameThenRecovers()
    {
        WriteFrame(60);
        Thread.Sleep(30);
        using var last = _frames.Read(16);
        Assert.Equal(60, ReadNumber(last!));

        StartPage(intervalMs: 5);
        var recovered = SpinWait.SpinUntil(() =>
        {
            using var frame = _frames.Read(16);
            return Volatile.Read(ref _copied) > 3 && frame != null;
        }, 2000);
        Assert.True(recovered);
    }

    /// <summary>多个线程同时读取、页面写入比读取还快时，每一帧都是完整的同一幅画面。</summary>
    [Fact]
    public void Read_WhilePageKeepsWriting_NeverReturnsTornFrame()
    {
        StartPage(intervalMs: null);
        var received = 0;
        Parallel.For(0, 4, _ =>
        {
            for (var i = 0; i < 60; i++)
            {
                using var frame = _frames.Read(16);
                if (frame == null)
                {
                    continue;
                }

                Interlocked.Increment(ref received);
                using var channel = frame.ExtractChannel(0);
                channel.MinMaxLoc(out double min, out double max);
                Assert.Equal(min, max);
            }
        });
        Assert.True(received > 20, $"只收到 {received} 帧");
    }

    /// <summary>预览沿用识图的计时起点，持续读取时两边都能拿到新画面，识图仍然不会得到调用之前的画面。</summary>
    [Fact]
    public void ReadNext_WhileAnotherReaderIsWaiting_BothGetNewFrames()
    {
        // 起点不一致时，后加入的一方会写入更小的请求时间
        Thread.Sleep(100);
        var preview = new WebPageVideoFrames();
        preview.Join((nint)_memory);
        StartPage(intervalMs: 5);

        var shown = 0;
        using var stop = new CancellationTokenSource();
        var showing = Task.Run(() =>
        {
            using var frame = new Mat();
            var sequence = 0;
            while (!stop.IsCancellationRequested)
            {
                if (preview.ReadNext(frame, ref sequence))
                {
                    shown++;
                }

                Thread.Sleep(10);
            }
        });

        for (var i = 0; i < 10; i++)
        {
            Thread.Sleep(20);
            var arrived = Volatile.Read(ref _arrived);
            using var frame = _frames.Read(0);
            Assert.NotNull(frame);
            Assert.True((ReadNumber(frame) - arrived % NumberCount + NumberCount) % NumberCount < NumberCount / 2, "拿到了调用之前的画面");
        }

        stop.Cancel();
        showing.Wait();
        preview.Detach();
        Assert.True(shown > 5, $"预览只收到 {shown} 帧");
    }

    /// <summary>页面给出的数值不合法时不读取，避免越界。</summary>
    [Theory]
    [InlineData(0, 100000, 100000)]
    [InlineData(2, 2561, 1440)]
    [InlineData(0, int.MaxValue, int.MaxValue)]
    [InlineData(0, -1920, 1080)]
    [InlineData(0, 0, 0)]
    [InlineData(9, 1920, 1080)]
    public void Read_RejectsInvalidFields(int format, int width, int height)
    {
        Publish(format, width, height);
        Assert.Null(_frames.Read(1000));
    }

    /// <summary>读取期间停用共享内存不会访问已释放的内存，之后返回 null。</summary>
    [Fact]
    public void Detach_WhileReading_StopsAccess()
    {
        StartPage(intervalMs: 5);
        var reader = Task.Run(() =>
        {
            for (var i = 0; i < 200; i++)
            {
                _frames.Read(16)?.Dispose();
            }
        });
        Thread.Sleep(50);
        _frames.Detach();

        Assert.True(reader.Wait(2000));
        Assert.False(_frames.IsAttached);
        Assert.False(_frames.HasFrame);
        Assert.Null(_frames.Read(16));
    }

    public void Dispose()
    {
        _stop.Cancel();
        _page?.Join();
        _frames.Detach();
        NativeMemory.Free(_memory);
        _stop.Dispose();
    }

    /// <summary>
    /// 按固定间隔产生视频帧，有新请求时才写入，与页面脚本相同。
    /// 间隔为 null 时不管有没有请求都写入，并随机停顿 0～3 ms，使写入经常与读取重叠
    /// </summary>
    private void StartPage(int? intervalMs)
    {
        _page = new Thread(() =>
        {
            var random = new Random(1);
            var served = -1;
            while (!_stop.IsCancellationRequested)
            {
                var arrived = Interlocked.Increment(ref _arrived);
                if (Volatile.Read(ref _memory[0]) != served || intervalMs == null)
                {
                    served = WriteFrame(arrived % NumberCount);
                    Interlocked.Increment(ref _copied);
                }

                if (intervalMs is { } interval)
                {
                    _stop.Token.WaitHandle.WaitOne(interval);
                }
                else
                {
                    var pause = random.NextDouble() * 3;
                    var watch = Stopwatch.StartNew();
                    SpinWait.SpinUntil(() => watch.Elapsed.TotalMilliseconds >= pause);
                }
            }
        });
        _page.Start();
    }

    /// <summary>从画面的灰度还原帧号。</summary>
    private static int ReadNumber(Mat frame) => (int)Math.Round(frame.Get<Vec3b>(0, 0).Item0 / 1.164384);

    /// <summary>写入一帧纯灰画面，亮度表示帧号，返回它满足的请求时间。</summary>
    private int WriteFrame(int number)
    {
        var slot = (_memory[1] + 1) % WebPageVideoFrames.SlotCount;
        var data = (byte*)_memory + WebPageVideoFrames.HeaderBytes + (long)slot * WebPageVideoFrames.SlotBytes;
        new Span<byte>(data, Width * Height).Fill((byte)(16 + number));
        new Span<byte>(data + Width * Height, Width * Height / 2).Fill(128);
        return Publish((int)VideoFrameFormat.Nv12, Width, Height);
    }

    /// <summary>写入字段并更新序号。</summary>
    private int Publish(int format, int width, int height)
    {
        var sequence = _memory[1] + 1;
        var served = Volatile.Read(ref _memory[0]);
        var fields = _memory + 4 + sequence % WebPageVideoFrames.SlotCount * 4;
        (fields[0], fields[1], fields[2], fields[3]) = (served, format, width, height);
        Volatile.Write(ref _memory[1], sequence);
        return served;
    }
}
