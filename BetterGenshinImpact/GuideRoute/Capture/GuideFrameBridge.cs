using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.GuideRoute.Capture;

/// <summary>
/// 页面脚本 guide-stream.js 的程序侧：分配共享内存、接收画面和播放位置（见 Docs/design/guide-route.md 第 6 节）。
/// 只在界面线程使用，画面的释放除外
/// </summary>
/// <param name="logger">日志</param>
public sealed class GuideFrameBridge(ILogger logger) : IGuideFrameSource, IDisposable
{
    /// <summary>
    /// 页面脚本，需要在站点适配脚本之后注入
    /// </summary>
    public const string ScriptResource = "BetterGenshinImpact.GuideRoute.guide-stream.js";

    /// <summary>界面线程的调度器，归还槽位时使用</summary>
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;

    /// <summary>网页核心，未初始化或已释放时为 null</summary>
    private CoreWebView2? _core;

    /// <summary>当前的共享内存，画质提高时更换</summary>
    private SharedFrames? _shared;

    /// <summary>共享内存编号</summary>
    private int _bufferSerial;

    /// <summary>是否需要提前识别播放位置附近的画面</summary>
    private bool _isCapturing;

    /// <summary>是否需要播放位置</summary>
    private bool _isTracking;

    /// <summary>是否正在离线生成</summary>
    private bool _isGenerating;

    /// <summary>
    /// 共享内存。仍有画面在识别线程上使用时，等它们归还后再释放
    /// </summary>
    /// <param name="Id">编号</param>
    /// <param name="Buffer">WebView2 共享内存</param>
    /// <param name="Address">起始地址</param>
    /// <param name="SlotBytes">每个槽位的字节数</param>
    private sealed record SharedFrames(int Id, CoreWebView2SharedBuffer Buffer, nint Address, int SlotBytes)
    {
        /// <summary>正在使用的画面数</summary>
        public int InUse { get; set; }

        /// <summary>已被替换，不再接收画面</summary>
        public bool IsRetired { get; set; }

        /// <summary>
        /// 不再使用时释放
        /// </summary>
        public void DisposeIfUnused()
        {
            if (!IsRetired || InUse > 0)
            {
                return;
            }

            try
            {
                Buffer.Dispose();
            }
            catch (Exception e) when (e is COMException or InvalidOperationException)
            {
                // 网页进程已经退出，不需要再处理
            }
        }
    }

    /// <inheritdoc />
    public event Action<GuideVideoFrame>? FrameArrived;

    /// <inheritdoc />
    public event Action<GuidePlayhead>? PlayheadChanged;

    /// <inheritdoc />
    public event Action<GuideAvatar>? AvatarReceived;

    /// <inheritdoc />
    public event Action<string>? Failed;

    /// <inheritdoc />
    public GuideVideoInfo? Video { get; private set; }

    /// <inheritdoc />
    public event Action? VideoChanged;

    /// <inheritdoc />
    public event Action<GuideGenerateProgress>? GenerateProgressed;

    /// <inheritdoc />
    public bool IsTracking
    {
        get => _isTracking;
        set
        {
            if (_isTracking != value)
            {
                _isTracking = value;
                PostCapture();
            }
        }
    }

    /// <inheritdoc />
    public bool IsCapturing
    {
        get => _isCapturing;
        set
        {
            if (_isCapturing != value)
            {
                _isCapturing = value;
                PostCapture();
            }
        }
    }

    /// <inheritdoc />
    public void StartGenerating(string videoId)
    {
        _isGenerating = true;
        Post(new { type = "routeGenerate", videoId, enabled = true });
    }

    /// <inheritdoc />
    public void StopGenerating()
    {
        _isGenerating = false;
        Post(new { type = "routeGenerate", enabled = false });
    }

    /// <summary>
    /// 读取页面脚本
    /// </summary>
    public static string ReadScript()
    {
        using var stream = typeof(GuideFrameBridge).Assembly.GetManifestResourceStream(ScriptResource)
                           ?? throw new InvalidOperationException($"找不到嵌入资源 {ScriptResource}");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// 网页初始化后调用，开始接收消息
    /// </summary>
    public void Attach(CoreWebView2 core)
    {
        _core = core;
        core.WebMessageReceived += OnWebMessageReceived;
    }

    /// <summary>
    /// 处理页面消息，只接受本功能的几类消息
    /// </summary>
    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        JObject message;
        try
        {
            message = JObject.Parse(e.WebMessageAsJson);
        }
        catch (JsonException)
        {
            return;
        }

        switch (message["type"]?.ToString())
        {
            case "routeReady":
                // 页面重新加载，之前的共享内存对新页面无效
                Retire();
                PostCapture();
                SetVideo(null);
                break;
            case "routeVideo":
                // 刚换视频时只有标识，信息读到后再发一次
                SetVideo(GuideVideoInfo.Parse(message));
                break;
            case "routeGenerate" when _isGenerating && GuideGenerateProgress.Parse(message) is { } progress:
                _isGenerating = progress.State == GuideGenerateState.Running;
                GenerateProgressed?.Invoke(progress);
                break;
            case "routeBuffer" when IsCapturing || _isGenerating:
                Allocate(GuideFrameMessage.ReadInt(message, "bytes") ?? 0);
                break;
            case "routeFrame":
                OnFrame(message);
                break;
            case "routePlayhead" when GuideFrameMessage.ReadTime(message) is { } time:
                OnPlayhead(message, time);
                break;
            case "routeAvatar" when GuideAvatar.Parse(message) is { } avatar:
                AvatarReceived?.Invoke(avatar);
                break;
            case "routeError":
                var reason = $"{message["reason"]}：{message["detail"]}";
                logger.LogWarning("视频跟跑：当前视频无法提前识别，{Reason}", reason.Length > 300 ? reason[..300] : reason);
                Failed?.Invoke(reason);
                break;
        }
    }

    /// <summary>
    /// 更新当前视频的信息
    /// </summary>
    private void SetVideo(GuideVideoInfo? video)
    {
        if (Video != video)
        {
            Video = video;
            VideoChanged?.Invoke();
        }
    }

    /// <summary>
    /// 收到画面：包装成对象交给订阅方，没有订阅方时直接归还
    /// </summary>
    private void OnFrame(JObject json)
    {
        if (_shared is not { } shared || GuideFrameMessage.Parse(json, shared.SlotBytes) is not { } message
                                      || message.BufferId != shared.Id)
        {
            return;
        }

        shared.InUse++;
        var frame = new GuideVideoFrame(message.VideoId, message.Time, message.Width, message.Height,
            shared.Address + message.Slot * (nint)shared.SlotBytes,
            () => _dispatcher.BeginInvoke(() => Release(shared, message.Slot)));
        // 刚停止识别时仍在途中的画面也照常处理：页面已经把所在的分片记为完成，不会再送
        if (FrameArrived is { } handler)
        {
            handler(frame);
        }
        else
        {
            frame.Dispose();
        }
    }

    /// <summary>
    /// 收到播放位置
    /// </summary>
    private void OnPlayhead(JObject message, double time)
    {
        var rate = message["rate"] is { Type: JTokenType.Integer or JTokenType.Float } token ? token.Value<double>() : 1;
        PlayheadChanged?.Invoke(new GuidePlayhead(
            GuideFrameMessage.ReadVideoId(message),
            time,
            message["paused"] is not { Type: JTokenType.Boolean } paused || paused.Value<bool>(),
            double.IsFinite(rate) ? Math.Clamp(rate, 0, 16) : 1,
            Environment.TickCount64));
    }

    /// <summary>
    /// 归还槽位，通知页面可以继续写入
    /// </summary>
    private void Release(SharedFrames shared, int slot)
    {
        shared.InUse--;
        if (shared.IsRetired)
        {
            shared.DisposeIfUnused();
            return;
        }

        Post(new { type = "routeSlot", buffer = shared.Id, slot });
    }

    /// <summary>
    /// 按画面大小分配共享内存并交给页面
    /// </summary>
    private void Allocate(int frameBytes)
    {
        if (_core is not { } core || frameBytes is <= 0 or > GuideFrameMessage.MaxFrameBytes)
        {
            return;
        }

        Retire();
        try
        {
            var buffer = core.Environment.CreateSharedBuffer((ulong)frameBytes * GuideFrameMessage.SlotCount);
            _shared = new SharedFrames(++_bufferSerial, buffer, buffer.Buffer, frameBytes);
            core.PostSharedBufferToScript(buffer, CoreWebView2SharedBufferAccess.ReadWrite, JsonConvert.SerializeObject(
                new { type = "routeBuffer", id = _shared.Id, slotBytes = frameBytes, slotCount = GuideFrameMessage.SlotCount }));
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or NotImplementedException)
        {
            logger.LogWarning(e, "视频跟跑：分配共享内存失败");
            Failed?.Invoke(e.Message);
        }
    }

    /// <summary>
    /// 停用当前的共享内存
    /// </summary>
    private void Retire()
    {
        if (_shared is { } shared)
        {
            _shared = null;
            shared.IsRetired = true;
            shared.DisposeIfUnused();
        }
    }

    /// <summary>
    /// 告诉页面是否需要播放位置和画面
    /// </summary>
    private void PostCapture() => Post(new { type = "routeCapture", tracking = _isTracking, enabled = _isCapturing });

    /// <summary>
    /// 发送消息到页面
    /// </summary>
    private void Post(object message)
    {
        try
        {
            _core?.PostWebMessageAsJson(JsonConvert.SerializeObject(message));
        }
        catch (Exception e) when (e is COMException or InvalidOperationException)
        {
            // 网页进程崩溃或正在关闭，页面恢复后会重新发送 routeReady
            logger.LogDebug(e, "视频跟跑：发送消息失败");
        }
    }

    /// <summary>
    /// 网页释放前调用。网页随后就会释放，不需要取消订阅；网页进程崩溃时取消订阅反而会抛出异常
    /// </summary>
    public void Dispose()
    {
        _core = null;
        _isCapturing = false;
        _isTracking = false;
        _isGenerating = false;
        Retire();
    }
}
