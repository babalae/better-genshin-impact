using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.GuideRoute.Capture;
using BetterGenshinImpact.GuideRoute.Locating;
using BetterGenshinImpact.GuideRoute.Routes;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using LogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace BetterGenshinImpact.GuideRoute;

/// <summary>
/// 识别线程：逐帧定位视频画面，更新当前视频的路线。
/// 单线程、低于正常优先级，不与玩家自己的小地图定位抢时间。待处理的画面数由共享内存的槽位数限制
/// </summary>
/// <param name="locator">视频小地图定位</param>
/// <param name="logger">日志</param>
public sealed class VideoRouteRecognizer(VideoMiniMapLocator locator, ILogger<VideoRouteRecognizer> logger) : IDisposable
{
    /// <summary>待处理的工作：识别一帧画面，或通知前面的画面已经识别完</summary>
    private readonly BlockingCollection<Action> _works = [];

    /// <summary>当前视频的样本，按视频时间保存，只在识别线程上使用</summary>
    private readonly Dictionary<double, RouteSample> _samples = [];

    /// <summary>识别线程，首次收到画面时创建</summary>
    private Thread? _thread;

    /// <summary>是否已经记录过识别异常。每秒会识别多帧，只有第一次写警告</summary>
    private bool _hasWarned;

    /// <summary>当前路线</summary>
    private VideoRoute _route = VideoRoute.Empty;

    /// <summary>
    /// 当前路线，任意线程可读
    /// </summary>
    public VideoRoute Route => Volatile.Read(ref _route);

    /// <summary>
    /// 路线有更新，在识别线程上触发
    /// </summary>
    public event Action? RouteChanged;

    /// <summary>
    /// 加入一帧画面，在界面线程调用。处理完后由识别线程释放
    /// </summary>
    public void Enqueue(GuideVideoFrame frame)
    {
        AddWork(() =>
        {
            using (frame)
            {
                Process(frame);
            }

            RouteChanged?.Invoke();
        });
    }

    /// <summary>
    /// 等已经加入的画面全部识别完，返回此时的路线，在界面线程调用
    /// </summary>
    public Task<VideoRoute> FlushAsync()
    {
        var completion = new TaskCompletionSource<VideoRoute>(TaskCreationOptions.RunContinuationsAsynchronously);
        AddWork(() => completion.SetResult(Route));
        return completion.Task;
    }

    /// <summary>
    /// 交给识别线程，首次使用时启动线程
    /// </summary>
    private void AddWork(Action work)
    {
        if (_thread == null)
        {
            _thread = new Thread(Run) { IsBackground = true, Name = "GuideRoute", Priority = ThreadPriority.BelowNormal };
            _thread.Start();
        }

        _works.Add(work);
    }

    /// <summary>
    /// 识别线程主循环，单帧出错不影响后面的画面
    /// </summary>
    private void Run()
    {
        foreach (var work in _works.GetConsumingEnumerable())
        {
            try
            {
                work();
            }
            catch (Exception e)
            {
                logger.Log(_hasWarned ? LogLevel.Debug : LogLevel.Warning, e, "视频跟跑：识别画面失败");
                _hasWarned = true;
            }
        }
    }

    /// <summary>
    /// 定位一帧并更新路线。视频变化时清空上一个视频的结果
    /// </summary>
    private void Process(GuideVideoFrame frame)
    {
        if (frame.VideoId != Route.VideoId)
        {
            _samples.Clear();
            locator.Reset(frame.VideoId);
        }

        using var bgra = frame.AsMat();
        using var bgr = bgra.CvtColor(ColorConversionCodes.BGRA2BGR);
        _samples[frame.Time] = locator.Locate(bgr, frame.Time);
        Volatile.Write(ref _route, VideoRoute.Create(frame.VideoId, _samples.Values));
    }

    /// <summary>
    /// 结束识别线程
    /// </summary>
    public void Dispose() => _works.CompleteAdding();
}
