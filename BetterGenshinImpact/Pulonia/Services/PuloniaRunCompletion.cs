using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Common.Job;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.Service.Notification;
using BetterGenshinImpact.Service.Notification.Model;
using BetterGenshinImpact.Service.Notification.Model.Enum;

namespace BetterGenshinImpact.Pulonia.Services;

/// <summary>
/// 计划“完成后”设置的正式实现，通知、奖励检查和关闭操作都复用旧一条龙使用的能力。
/// </summary>
/// <param name="configService">配置服务，奖励检查读取游戏语言和汇总通知开关。</param>
public sealed class PuloniaRunCompletion(IConfigService configService) : IPuloniaRunCompletion
{
    /// <summary>等待结束通知发送的最长时间，网络不通时不能一直占住队列。</summary>
    private static readonly TimeSpan NotifyTimeout = TimeSpan.FromSeconds(20);

    /// <summary>关闭软件前的等待时间：奖励检查的通知在后台发送，立即退出会丢失。</summary>
    private static readonly TimeSpan CloseAppDelay = TimeSpan.FromSeconds(3);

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
        // 1. 除“关闭 BetterGI”外都先关闭游戏
        if (action is PuloniaCompletionAction.CloseGame or PuloniaCompletionAction.CloseGameAndApp or PuloniaCompletionAction.Shutdown)
            SystemControl.CloseGame();

        // 2. 关机由 Windows 倒计时 60 秒，期间可以取消
        if (action == PuloniaCompletionAction.Shutdown)
            SystemControl.Shutdown();

        // 3. 退出软件只发出请求、不等待：应用退出时会等待任务队列结束，在这里等待会互相卡住
        if (action is PuloniaCompletionAction.CloseApp or PuloniaCompletionAction.CloseGameAndApp)
        {
            await Task.Delay(CloseAppDelay).ConfigureAwait(false);
            _ = Application.Current?.Dispatcher.BeginInvoke(() => Application.Current.Shutdown());
        }
    }
}
