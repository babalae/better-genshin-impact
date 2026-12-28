using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>截图器状态。</summary>
public enum RuntimeState
{
    /// <summary>没有启动。</summary>
    Stopped,

    /// <summary>正在启动，包括启动游戏、等待登录和排队。</summary>
    Starting,

    /// <summary>正在运行。</summary>
    Running
}

/// <summary>截图器状态。</summary>
/// <param name="State">状态。</param>
/// <param name="LastError">最近一次启动失败的原因；重新启动后清除。</param>
public sealed record RuntimeDto(RuntimeState State, string? LastError = null)
{
    /// <summary>读取当前状态。</summary>
    public static RuntimeDto From(GameRuntimeService service) => new(
        service.IsRunning ? RuntimeState.Running
        : service.IsStarting ? RuntimeState.Starting
        : RuntimeState.Stopped, service.LastStartError);
}

/// <summary>截图参数。</summary>
/// <param name="MaxWidth">图片最大宽度。</param>
public sealed record ScreenshotRequest([property: Description("图片最大宽度，超过时等比缩小；不填则为原始大小")] int? MaxWidth = null);

/// <summary>截图器、当前画面，以及对正在运行任务的停止和暂停。</summary>
public sealed class RuntimeOperations(
    GameRuntimeService runtimeService,
    TaskStopService taskStopService,
    ActivityReader activityReader,
    ILogger<RuntimeOperations> logger) : IExternalOperations
{
    /// <summary>JPEG 质量。</summary>
    private const int JpegQuality = 85;

    /// <summary>启动截图器。</summary>
    [ExternalOperation("runtime.start", ExternalAccessLevel.Control, "启动截图器，并按软件设置决定是否同时启动游戏；立即返回，用 system.status 查看是否已启动，失败原因在 lastError 中",
        StartsBackgroundWork = true)]
    public RuntimeDto Start()
    {
        if (runtimeService.IsRunning || runtimeService.IsStarting)
        {
            return RuntimeDto.From(runtimeService);
        }

        ExternalDispatch.RunInBackground(logger, "启动截图器", () => runtimeService.StartAsync());
        return new RuntimeDto(RuntimeState.Starting);
    }

    /// <summary>停止截图器。</summary>
    [ExternalOperation("runtime.stop", ExternalAccessLevel.Control, "停止截图器和正在运行的任务，不关闭游戏；立即返回",
        StartsBackgroundWork = true)]
    public void Stop() => ExternalDispatch.RunInBackground(logger, "停止截图器", runtimeService.StopAsync);

    /// <summary>关闭游戏。</summary>
    [ExternalOperation("runtime.closeGame", ExternalAccessLevel.Control, "关闭游戏，截图器随后自动停止", StartsBackgroundWork = true)]
    public Task CloseGameAsync()
    {
        RequireRuntime();
        return ExternalDispatch.OnUiAsync(runtimeService.CloseGame);
    }

    /// <summary>截取当前画面，始终遮住 UID。</summary>
    [ExternalOperation("runtime.screenshot", ExternalAccessLevel.Read, "截取当前游戏画面，返回 JPEG 图片，UID 会被遮住")]
    public ExternalImage Capture(ScreenshotRequest request)
    {
        if (request.MaxWidth is <= 0)
        {
            throw new ArgumentException("maxWidth 必须大于 0。");
        }

        var runtime = RequireRuntime();
        if (runtime.Window.IsMinimized)
        {
            // 最小化后画面不再更新，截图器可能返回之前的画面
            throw new InvalidOperationException("游戏窗口已最小化，不能截图。");
        }

        using var frame = TaskControl.CaptureGameImage(runtime.Capture);
        GameScreenshotService.CoverUid(frame);
        if (request.MaxWidth is { } maxWidth && frame.Width > maxWidth)
        {
            var scale = (double)maxWidth / frame.Width;
            Cv2.Resize(frame, frame, new Size(), scale, scale, InterpolationFlags.Area);
        }

        Cv2.ImEncode(".jpg", frame, out var bytes, new ImageEncodingParam(ImwriteFlags.JpegQuality, JpegQuality));
        return new ExternalImage(bytes, "image/jpeg");
    }

    /// <summary>停止正在运行的全部任务。</summary>
    [ExternalOperation("activity.stop", ExternalAccessLevel.Control, "停止正在运行的全部任务，与停止快捷键相同")]
    public void StopActivity() => taskStopService.StopAll(TaskStopReason.UserRequested);

    /// <summary>暂停正在运行的任务。</summary>
    [ExternalOperation("activity.pause", ExternalAccessLevel.Control, "暂停正在运行的任务，与暂停快捷键相同")]
    public async Task PauseAsync(CancellationToken ct)
    {
        // 空闲时设置暂停会影响下一个任务
        if ((await activityReader.ReadAsync(ct).ConfigureAwait(false)).Activity is null)
        {
            throw new InvalidOperationException("没有正在运行的任务。");
        }

        RunnerContext.Instance.IsSuspend = true;
    }

    /// <summary>继续已暂停的任务。</summary>
    [ExternalOperation("activity.resume", ExternalAccessLevel.Control, "继续已暂停的任务")]
    public void Resume() => RunnerContext.Instance.IsSuspend = false;

    /// <summary>取得当前运行环境。</summary>
    private GameRuntime RequireRuntime() => runtimeService.Current
        ?? throw new ExternalAccessException(ExternalErrorCodes.RuntimeNotRunning, "截图器没有启动。");
}
