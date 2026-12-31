using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Operator;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.GameHosting;
using Microsoft.Extensions.Logging;
using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>截图参数。</summary>
/// <param name="MaxWidth">图片最大宽度。</param>
public sealed record ScreenshotRequest([property: Description("图片最大宽度，超过时等比缩小；不填则为原始大小")] int? MaxWidth = null) : ScreenAreaRequest;

/// <summary>打开和关闭游戏、当前画面，以及对正在运行任务的停止和暂停。</summary>
public sealed class RuntimeOperations(
    Lazy<AccountGameService> games,
    GameRuntimeService runtimeService,
    TaskStopService taskStopService,
    ActivityReader activityReader,
    ILogger<RuntimeOperations> logger) : IExternalOperations
{
    /// <summary>打开游戏。</summary>
    [ExternalOperation("runtime.start", ExternalAccessLevel.Control,
        "打开账号的游戏，在它所选的地方（本机、桌面分身或云原神）启动，直到能够截图和操作；已经打开时不做任何事。立即返回，用 accounts.list 查看是否已打开、是否需要登录，失败原因在 error 中",
        Exposure = ExternalExposure.Public, StartsBackgroundWork = true)]
    public async Task StartAsync(ExternalAccount account, CancellationToken ct)
    {
        if (games.Value.Find(account.Id) is { State: not (GameState.Closed or GameState.Lost) })
        {
            return;
        }

        // 账号正开在别处，或这个地方被别的账号占着时，立即告诉调用方
        await games.Value.PrepareAsync(account.Id, ct).ConfigureAwait(false);
        ExternalDispatch.RunInBackground(logger, "打开游戏", () => games.Value.OpenAsync(account.Id));
    }

    /// <summary>停止操作本机游戏，不关闭它。</summary>
    [ExternalOperation("runtime.stop", ExternalAccessLevel.Control,
        "停止截图和正在运行的任务，不关闭游戏；立即返回。只用于在本机玩的账号，在桌面分身和云原神里玩的请用 activity.stop 停止任务，或用 runtime.closeGame 关闭",
        Exposure = ExternalExposure.FirstParty, StartsBackgroundWork = true)]
    public void Stop(ExternalAccount account)
    {
        if (RequireOpen(account).Place != GamePlace.Local)
        {
            throw new InvalidOperationException("在桌面分身和云原神里玩时，请用 activity.stop 停止任务，或用 runtime.closeGame 关闭。");
        }

        ExternalDispatch.RunInBackground(logger, "停止截图", games.Value.StopLocalAsync);
    }

    /// <summary>关闭游戏。</summary>
    [ExternalOperation("runtime.closeGame", ExternalAccessLevel.Control, "关闭账号的游戏，正在运行的任务随之停止，正在打开时取消打开；立即返回",
        Exposure = ExternalExposure.Public, StartsBackgroundWork = true)]
    public void CloseGame(ExternalAccount account)
    {
        RequireOpen(account);
        ExternalDispatch.RunInBackground(logger, "关闭游戏", () => games.Value.CloseAsync(account.Id));
    }

    /// <summary>显示账号的游戏画面。</summary>
    [ExternalOperation("runtime.activateWindow", ExternalAccessLevel.Control,
        "显示账号的游戏画面：在本机玩的切到前台，在桌面分身和云原神里玩的打开它的窗口。需要登录时，显示后由用户在窗口中登录。操作键鼠前不需要调用", Exposure = ExternalExposure.Public)]
    public Task ActivateWindowAsync(ExternalAccount account)
    {
        RequireOpen(account);
        return ExternalDispatch.OnUiAsync(() => games.Value.SetWindowVisibleAsync(account.Id, true));
    }

    /// <summary>取得账号打开着的游戏。</summary>
    /// <exception cref="ExternalAccessException">没有打开。</exception>
    private AccountGame RequireOpen(ExternalAccount account) => games.Value.Find(account.Id) is { IsOpen: true } game
        ? game
        : throw new ExternalAccessException(ExternalErrorCodes.RuntimeNotRunning, "这个账号的游戏没有打开。", new { account = account.Id });

    /// <summary>截取当前画面，始终遮住 UID。</summary>
    [ExternalOperation("runtime.screenshot", ExternalAccessLevel.Read, "截取当前游戏画面，返回 JPEG 图片，UID 会被遮住；可以只截取一块区域，看清小字",
        Exposure = ExternalExposure.Public, RunsInGame = true)]
    public ExternalImage Capture(ScreenshotRequest request)
    {
        if (request.MaxWidth is <= 0)
        {
            throw new ArgumentException("maxWidth 必须大于 0。");
        }

        using var frame = GameScreenFrame.CaptureOriginal(runtimeService.RequireCurrent());
        var (bytes, description) = frame.Encode(request.GetArea(frame), request.MaxWidth);
        return new ExternalImage(bytes, "image/jpeg", description);
    }

    /// <summary>停止正在运行的全部任务。</summary>
    [ExternalOperation("activity.stop", ExternalAccessLevel.Control, "停止账号正在运行的任务，与停止快捷键相同；排队的计划用 runs.cancel 取消", Exposure = ExternalExposure.Public, RunsInGame = true)]
    public void StopActivity() => taskStopService.StopAll(TaskStopReason.UserRequested);

    /// <summary>暂停正在运行的任务。</summary>
    [ExternalOperation("activity.pause", ExternalAccessLevel.Control, "暂停正在运行的任务，与暂停快捷键相同", Exposure = ExternalExposure.Public, RunsInGame = true)]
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
    [ExternalOperation("activity.resume", ExternalAccessLevel.Control, "继续已暂停的任务", Exposure = ExternalExposure.Public, RunsInGame = true)]
    public void Resume() => RunnerContext.Instance.IsSuspend = false;
}
