using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Vanara.PInvoke;

namespace BetterGenshinImpact.GameTask.Runtime.WebPage;

/// <summary>
/// 网页版云原神页面的视频流取帧桥：注入取帧脚本，分配共享内存并交给页面。画面从 <see cref="Frames"/> 读取。
/// 除 <see cref="Frames"/> 外，只能在 WebView2 所在的 UI 线程上使用
/// </summary>
public sealed class WebPageVideoBridge : IDisposable
{
    /// <summary>取帧脚本的嵌入资源名</summary>
    private const string ScriptResourceName = "BetterGenshinImpact.Resources.JavaScript.ys-video-stream.js";

    /// <summary>与页面通信的频道，与 ys-video-stream.js 一致</summary>
    private const string Channel = "bgi.video";

    /// <summary>承载页面的 WebView2</summary>
    private readonly CoreWebView2 _core;

    /// <summary>日志，使用宿主窗口的类别</summary>
    private readonly ILogger _logger;

    /// <summary>共享内存，未开始取帧时为 null</summary>
    private CoreWebView2SharedBuffer? _buffer;

    /// <summary>
    /// 由 <see cref="InstallAsync"/> 创建
    /// </summary>
    private WebPageVideoBridge(CoreWebView2 core, ILogger logger)
    {
        _core = core;
        _logger = logger;
        _core.WebMessageReceived += OnWebMessageReceived;
    }

    /// <summary>
    /// 与页面共享的画面
    /// </summary>
    public WebPageVideoFrames Frames { get; } = new();

    /// <summary>
    /// 注入取帧脚本（对之后的每次导航生效），必须在首次导航之前调用。开始取帧前脚本不做任何事
    /// </summary>
    public static async Task<WebPageVideoBridge> InstallAsync(CoreWebView2 core, ILogger logger)
    {
        await using var stream = typeof(WebPageVideoBridge).Assembly.GetManifestResourceStream(ScriptResourceName)
                                 ?? throw new InvalidOperationException($"找不到嵌入资源 {ScriptResourceName}");
        using var reader = new StreamReader(stream);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(await reader.ReadToEndAsync());
        return new WebPageVideoBridge(core, logger);
    }

    /// <summary>
    /// 开始取帧。WebView2 版本过旧、不支持共享内存时抛出异常
    /// </summary>
    public void Open()
    {
        Close();
        _buffer = _core.Environment.CreateSharedBuffer(WebPageVideoFrames.TotalBytes);
        Frames.Attach(_buffer.Buffer);
        PostBuffer();
    }

    /// <summary>
    /// 把共享内存交给另一个进程直接读取，用于主程序的预览。由本进程复制句柄，不会与 <see cref="Close"/> 冲突
    /// </summary>
    /// <param name="processId">对方的进程标识</param>
    /// <returns>在对方进程中有效的句柄，由对方关闭；没有开始取帧时为 0</returns>
    /// <exception cref="Win32Exception">无法交给对方</exception>
    public nint ShareWith(int processId)
    {
        if (_buffer is not { } buffer)
        {
            return 0;
        }

        using var target = Kernel32.OpenProcess(new ACCESS_MASK(Kernel32.ProcessAccess.PROCESS_DUP_HANDLE), false, (uint)processId);
        if (target.IsInvalid || !Kernel32.DuplicateHandle(Kernel32.GetCurrentProcess(), buffer.FileMappingHandle.DangerousGetHandle(),
                target, out var section, 0, false, Kernel32.DUPLICATE_HANDLE_OPTIONS.DUPLICATE_SAME_ACCESS))
        {
            throw new Win32Exception();
        }

        return section;
    }

    /// <summary>
    /// 停止取帧并释放共享内存。页面持有自己的映射，这里释放后仍可以安全地写完当前画面
    /// </summary>
    public void Close()
    {
        if (_buffer is not { } buffer)
        {
            return;
        }

        _buffer = null;
        Frames.Detach();
        buffer.Dispose();
        try
        {
            _core.PostWebMessageAsJson(JsonConvert.SerializeObject(new { channel = Channel, type = "stop" }));
        }
        catch (Exception e) when (e is COMException or InvalidOperationException)
        {
            // 页面已崩溃或正在关闭，不需要通知
            _logger.LogDebug(e, "通知网页版云原神页面停止取帧失败");
        }
    }

    /// <summary>
    /// 宿主窗口关闭时调用。网页随后就会释放，不需要取消订阅；网页进程崩溃时取消订阅反而会抛出异常
    /// </summary>
    public void Dispose() => Close();

    /// <summary>
    /// 把共享内存交给当前页面
    /// </summary>
    private void PostBuffer()
    {
        _core.PostSharedBufferToScript(_buffer, CoreWebView2SharedBufferAccess.ReadWrite, JsonConvert.SerializeObject(new
        {
            channel = Channel,
            headerBytes = WebPageVideoFrames.HeaderBytes,
            slotBytes = WebPageVideoFrames.SlotBytes,
            slotCount = WebPageVideoFrames.SlotCount
        }));
    }

    /// <summary>
    /// 处理页面消息
    /// </summary>
    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            if (JToken.Parse(e.WebMessageAsJson) is not JObject message || message["channel"]?.ToString() != Channel)
            {
                return;
            }

            switch (message["type"]?.ToString())
            {
                // 页面重新加载后需要重新交付共享内存
                case "ready" when _buffer != null:
                    PostBuffer();
                    break;
                case "error":
                    _logger.LogWarning("网页版云原神视频流取帧失败：{Error}", message["message"]?.ToString());
                    break;
            }
        }
        catch (Exception exception) when (exception is JsonException or COMException or InvalidOperationException)
        {
            _logger.LogDebug(exception, "处理网页版云原神视频流消息失败");
        }
    }
}
