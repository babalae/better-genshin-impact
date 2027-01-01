using System;
using System.Threading.Tasks;
using System.Windows;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Service.Notification;
using BetterGenshinImpact.Service.Notification.Model.Enum;

namespace BetterGenshinImpact.Service.GameHosting;

/// <inheritdoc />
/// <param name="games">关闭软件前先关闭桌面分身和网页版云原神，它们不会随主程序一起退出</param>
public sealed class RunScheduleEffects(AccountGameService games) : IRunScheduleEffects
{
    /// <summary>关闭软件前的等待时间：通知在后台发送，立即退出会丢失。</summary>
    private static readonly TimeSpan CloseDelay = TimeSpan.FromSeconds(3);

    /// <inheritdoc />
    public void NotifyAttention(string message) => Notify.Event(NotificationEvent.PlanAttention).Error(message);

    /// <inheritdoc />
    public async Task FinishAsync(PuloniaCompletionAction action)
    {
        // 1. 关机由 Windows 倒计时 60 秒，期间可以取消
        if (action.HasFlag(PuloniaCompletionAction.Shutdown))
        {
            SystemControl.Shutdown();
        }

        // 2. 退出软件只发出请求、不等待：应用退出时会等待运行调度结束，在这里等待会互相卡住
        if (action.HasFlag(PuloniaCompletionAction.CloseApp))
        {
            await Task.Delay(CloseDelay).ConfigureAwait(false);
            await games.CloseAllRemoteAsync().ConfigureAwait(false);
            _ = Application.Current?.Dispatcher.BeginInvoke(() => Application.Current.Shutdown());
        }
    }
}
