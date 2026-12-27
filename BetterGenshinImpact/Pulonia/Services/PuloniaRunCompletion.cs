using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Common.Job;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Service.ChildSession;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.Service.Notification;
using BetterGenshinImpact.Service.Notification.Model;
using BetterGenshinImpact.Service.Notification.Model.Enum;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Pulonia.Services;

/// <summary>
/// 计划“完成后”设置的正式实现，通知、奖励检查和关闭操作都复用旧一条龙使用的能力。
/// </summary>
/// <param name="configService">配置服务，奖励检查读取游戏语言和汇总通知开关。</param>
/// <param name="childSessionService">取得桌面分身服务；它依赖多实例服务，使用时才取得，避免构造互相依赖。</param>
/// <param name="logger">日志。</param>
public sealed class PuloniaRunCompletion(IConfigService configService, Func<ChildSessionService> childSessionService,
    ILogger<PuloniaRunCompletion> logger) : IPuloniaRunCompletion
{
    /// <summary>等待结束通知发送的最长时间，网络不通时不能一直占住队列。</summary>
    private static readonly TimeSpan NotifyTimeout = TimeSpan.FromSeconds(20);

    /// <summary>关闭软件或桌面分身前的等待时间：奖励检查的通知在后台发送，立即退出会丢失。</summary>
    private static readonly TimeSpan CloseDelay = TimeSpan.FromSeconds(3);

    /// <inheritdoc />
    public void NotifyStarted(string planName, PuloniaTaskPlanPurpose purpose)
        => Notify.Event(purpose == PuloniaTaskPlanPurpose.OneDragon ? NotificationEvent.DragonStart : NotificationEvent.PlanStart)
            .Success($"{planName} 开始运行");

    /// <inheritdoc />
    public async Task NotifyFinishedAsync(string planName, PuloniaTaskPlanPurpose purpose, bool isSuccess, string summary)
    {
        var data = Notify.Event(purpose == PuloniaTaskPlanPurpose.OneDragon ? NotificationEvent.DragonEnd : NotificationEvent.PlanEnd);
        data.Result = isSuccess ? NotificationEventResult.Success : NotificationEventResult.Fail;
        data.Message = $"{planName} {(isSuccess ? "运行完成" : "没有全部完成")}：{summary}";
        await NotificationService.Instance().NotifyAllNotifiersAsync(data).WaitAsync(NotifyTimeout).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task CheckRewardsAsync(GameRuntime runtime, CancellationToken ct)
        => new CheckRewardsTask(runtime, configService.Get()).Start(ct);

    /// <inheritdoc />
    public async Task RunActionAsync(PuloniaCompletionAction action)
    {
        // 1. 关闭本实例的游戏
        if (action.HasFlag(PuloniaCompletionAction.CloseGame))
            SystemControl.CloseGame();

        // 2. 关机由 Windows 倒计时 60 秒，期间可以取消。放在关闭分身和软件之前：
        //    计划在桌面分身中运行时，分身关闭后本进程随之退出，来不及再发出关机命令
        if (action.HasFlag(PuloniaCompletionAction.Shutdown))
            SystemControl.Shutdown();

        if ((action & (PuloniaCompletionAction.CloseChildSession | PuloniaCompletionAction.CloseApp)) == 0)
            return;
        await Task.Delay(CloseDelay).ConfigureAwait(false);

        // 3. 关闭桌面分身；失败时只写日志，不影响后面关闭软件
        if (action.HasFlag(PuloniaCompletionAction.CloseChildSession))
        {
            try
            {
                // 分身窗口和 RDP 控件只能在 UI 线程操作
                await Application.Current.Dispatcher.InvokeAsync(() => childSessionService().CloseAsync()).Task.Unwrap()
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "关闭桌面分身异常");
                logger.LogWarning("关闭桌面分身失败：{Message}", ex.GetBaseException().Message);
            }
        }

        // 4. 退出软件只发出请求、不等待：应用退出时会等待任务队列结束，在这里等待会互相卡住
        if (action.HasFlag(PuloniaCompletionAction.CloseApp))
            _ = Application.Current?.Dispatcher.BeginInvoke(() => Application.Current.Shutdown());
    }
}
