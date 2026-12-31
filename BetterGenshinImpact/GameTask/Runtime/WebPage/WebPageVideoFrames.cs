using System;
using System.Diagnostics;
using System.Threading;
using BetterGenshinImpact.GameTask.KeyMacro;
using Fischless.GameCapture.Graphics.Helpers;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Runtime.WebPage;

/// <summary>
/// 与页面共享的画面内存：程序写下请求时间，页面把请求之后的下一帧写入并更新序号，可在任意线程读取。
/// 识图（后台进程，<see cref="Attach"/>）和启动页的预览（主程序，<see cref="Join"/>）可以同时读取同一块内存。
/// <para>
/// 双方只通过这块内存交换画面，不发消息：WebView2 的消息都要经过 UI 线程，UI 线程繁忙时会拖慢截图。
/// </para>
/// <para>
/// 内存布局（ys-video-stream.js 中有对应的定义）：文件头为 Int32 数组，[0] 请求时间，[1] 最新画面的序号（0 表示还没有画面），
/// [2] 和 [3] 合为 Int64，是请求时间的计时起点，页面不使用；
/// 从 [4] 开始每个槽位 4 个字段，依次为这一帧满足的请求时间、像素格式、宽、高。
/// 文件头之后是 <see cref="SlotCount"/> 个槽位，序号为 n 的画面写在第 n % SlotCount 个槽位。
/// </para>
/// </summary>
public sealed unsafe class WebPageVideoFrames
{
    /// <summary>文件头的字节数</summary>
    public const int HeaderBytes = 4096;

    /// <summary>每个槽位的字节数，可以放下 4K 的 YUV 或 1440P 的 BGRA。没有写到的部分不占用物理内存</summary>
    public const int SlotBytes = 2560 * 1440 * 4;

    /// <summary>槽位数。读取一帧期间页面还可以写完一帧，不会互相等待</summary>
    public const int SlotCount = 3;

    /// <summary>需要分配的总字节数</summary>
    public const int TotalBytes = HeaderBytes + SlotBytes * SlotCount;

    /// <summary>文件头中的下标：请求时间、最新序号、计时起点</summary>
    private const int RequestIndex = 0, SequenceIndex = 1, ClockIndex = 2;

    /// <summary>每个槽位的字段数，第一个槽位的字段从同样的下标开始</summary>
    private const int SlotFields = 4;

    /// <summary>等待新画面的最长时间。60 帧时通常 5～20 ms 就能等到，超过说明视频流卡住了</summary>
    private const int WaitTimeoutMs = 100;

    /// <summary>读取期间画面被覆盖时的重试次数</summary>
    private const int ReadAttempts = 3;

    /// <summary>保护共享内存的指针：读取期间不允许释放</summary>
    private readonly object _lock = new();

    /// <summary>共享内存的起始地址，未启用时为 null</summary>
    private int* _header;

    /// <summary>上次等待超时时的画面序号。序号没有变化就不再等待，避免视频流卡住时每次截图都阻塞</summary>
    private int _stalledSequence = -1;

    /// <summary>
    /// 是否已启用
    /// </summary>
    public bool IsAttached
    {
        get
        {
            lock (_lock)
            {
                return _header != null;
            }
        }
    }

    /// <summary>
    /// 是否已经收到画面
    /// </summary>
    public bool HasFrame => GetLatest().Sequence > 0;

    /// <summary>
    /// 启用共享内存
    /// </summary>
    /// <param name="memory">起始地址，长度不小于 <see cref="TotalBytes"/>，内容应全部为 0</param>
    public void Attach(nint memory)
    {
        lock (_lock)
        {
            _header = (int*)memory;
            _stalledSequence = -1;
            // 高精度时钟的读数在整台电脑上一致，两个进程可以共用一个起点
            *(long*)(_header + ClockIndex) = Stopwatch.GetTimestamp();
        }
    }

    /// <summary>
    /// 读取另一个进程已经启用的共享内存，沿用它的计时起点
    /// </summary>
    /// <param name="memory">本进程中的起始地址</param>
    public void Join(nint memory)
    {
        lock (_lock)
        {
            _header = (int*)memory;
            _stalledSequence = -1;
        }
    }

    /// <summary>
    /// 停用共享内存，返回后不会再访问
    /// </summary>
    public void Detach()
    {
        lock (_lock)
        {
            _header = null;
        }
    }

    /// <summary>
    /// 读取最新画面。画面比 <paramref name="maxAgeMs"/> 更早时先等待下一帧；视频流卡住时返回最后一帧，与 WGC 一致
    /// </summary>
    /// <returns>BGR 画面，由调用方释放；还没有画面时返回 null</returns>
    public Mat? Read(int maxAgeMs)
    {
        var previous = GetLatest();
        if (Request() is not { } now)
        {
            return null;
        }

        if (previous.Sequence <= 0 || now - previous.RequestTime > maxAgeMs)
        {
            WaitForFrame(now);
        }

        var frame = new Mat();
        for (var i = 0; i < ReadAttempts; i++)
        {
            switch (TryRead(frame, out _))
            {
                case ReadStatus.Success:
                    return frame;
                case ReadStatus.Overwritten:
                    continue;
            }

            break;
        }

        frame.Dispose();
        return null;
    }

    /// <summary>
    /// 读取上次之后的新画面，再请求下一帧，不等待。用于持续显示
    /// </summary>
    /// <param name="frame">写入 BGR 画面，尺寸不同时重新分配</param>
    /// <param name="sequence">上次读到的序号，第一次为 0；读到新画面后更新</param>
    /// <returns>是否读到新画面；为 false 时 <paramref name="frame"/> 的内容不能使用</returns>
    public bool ReadNext(Mat frame, ref int sequence)
    {
        var isNew = false;
        if (GetLatest().Sequence != sequence && TryRead(frame, out var latest) == ReadStatus.Success)
        {
            sequence = latest;
            isNew = true;
        }

        Request();
        return isNew;
    }

    /// <summary>
    /// 请求下一帧，返回请求时间；没有启用时为 null
    /// </summary>
    private int? Request()
    {
        lock (_lock)
        {
            if (_header == null)
            {
                return null;
            }

            var now = (int)Stopwatch.GetElapsedTime(*(long*)(_header + ClockIndex)).TotalMilliseconds;
            // 另一个进程也在写，保证写入的值只增不减，先到的请求不会被漏掉
            int previous;
            while ((previous = Volatile.Read(ref _header[RequestIndex])) < now
                   && Interlocked.CompareExchange(ref _header[RequestIndex], now, previous) != previous)
            {
            }

            return now;
        }
    }

    /// <summary>
    /// 最新画面的序号，以及它满足的请求时间。画面不会早于这个时间，所以可以用来判断新旧
    /// </summary>
    private (int Sequence, int RequestTime) GetLatest()
    {
        lock (_lock)
        {
            if (_header == null)
            {
                return default;
            }

            var sequence = Volatile.Read(ref _header[SequenceIndex]);
            return sequence <= 0 ? default : (sequence, GetSlotFields(sequence)[0]);
        }
    }

    /// <summary>
    /// 等待满足请求的画面。页面在另一个进程里，这里用高精度计时器每毫秒检查一次
    /// </summary>
    private void WaitForFrame(int requestTime)
    {
        var startedAt = Stopwatch.GetTimestamp();
        try
        {
            while (true)
            {
                var latest = GetLatest();
                if (!IsAttached || latest.Sequence == _stalledSequence || latest.Sequence > 0 && latest.RequestTime >= requestTime)
                {
                    return;
                }

                if (Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds >= WaitTimeoutMs)
                {
                    _stalledSequence = latest.Sequence;
                    return;
                }

                PreciseDelay.Wait(1, CancellationToken.None, static () => true);
            }
        }
        finally
        {
            PreciseDelay.ReleaseThreadTimer();
        }
    }

    /// <summary>
    /// 读取一次画面的结果
    /// </summary>
    private enum ReadStatus
    {
        /// <summary>没有可用的画面</summary>
        None,

        /// <summary>读取期间画面被覆盖，需要重试</summary>
        Overwritten,

        /// <summary>已得到完整的画面</summary>
        Success
    }

    /// <summary>
    /// 读取并转换最新画面
    /// </summary>
    /// <param name="bgr">写入 BGR 画面，尺寸不同时重新分配</param>
    /// <param name="sequence">画面的序号</param>
    private ReadStatus TryRead(Mat bgr, out int sequence)
    {
        sequence = 0;
        lock (_lock)
        {
            if (_header == null)
            {
                return ReadStatus.None;
            }

            sequence = Volatile.Read(ref _header[SequenceIndex]);
            if (sequence <= 0)
            {
                return ReadStatus.None;
            }

            // 页面给出的数值不可信，先取出再检查，避免读到共享内存之外
            var fields = GetSlotFields(sequence);
            var format = (VideoFrameFormat)fields[1];
            int width = fields[2], height = fields[3];
            if (!Enum.IsDefined(format) || width <= 0 || height <= 0
                || VideoFrameConverter.GetByteSize(format, width, height) > SlotBytes)
            {
                return ReadStatus.None;
            }

            bgr.Create(height, width, MatType.CV_8UC3);
            VideoFrameConverter.ToBgr(format, (byte*)_header + HeaderBytes + (long)(sequence % SlotCount) * SlotBytes, bgr);

            // 页面写完第 n + SlotCount - 1 帧后就会开始覆盖第 n 帧
            return Volatile.Read(ref _header[SequenceIndex]) - sequence >= SlotCount - 1
                ? ReadStatus.Overwritten
                : ReadStatus.Success;
        }
    }

    /// <summary>
    /// 画面所在槽位的字段
    /// </summary>
    private int* GetSlotFields(int sequence) => _header + SlotFields + sequence % SlotCount * SlotFields;
}
