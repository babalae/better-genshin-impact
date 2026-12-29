using System;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Service.Instance;
using BetterGenshinImpact.Service;

namespace BetterGenshinImpact.ViewModel.Games;

/// <summary>
/// “启动停止”“停止任务”“暂停任务”三个快捷键，作用于眼前的游戏：焦点在哪个游戏上就是哪个，都不在时为当前账号。
/// 桌面分身里的按键只有分身自己的后台进程能收到，直接作用于本进程，见 Docs/design/account-first.md 第 3.8 节。
/// </summary>
/// <param name="bootstrap">当前进程的角色</param>
/// <param name="runtime">本进程操作的游戏</param>
/// <param name="taskStop">停止本进程的任务</param>
/// <param name="games">各账号的游戏，只在主程序中使用</param>
public sealed class GameHotkeys(InstanceBootstrap bootstrap, GameRuntimeService runtime, TaskStopService taskStop, Lazy<AccountGameActions> games)
{
    /// <summary>
    /// 打开游戏；已经打开时停止。
    /// </summary>
    public void Toggle()
    {
        if (bootstrap.Context.IsRoot)
        {
            _ = games.Value.ToggleAsync(games.Value.GetFocusedAccountId());
        }
        else if (runtime.IsRunning || runtime.IsStarting)
        {
            // 启动中也按“停止”处理：本次启动结束后不再绑定
            _ = runtime.StopAsync();
        }
        else
        {
            _ = runtime.StartAsync();
        }
    }

    /// <summary>
    /// 停止正在做的任务。
    /// </summary>
    public void StopActivity()
    {
        if (FindRemoteAccount() is { } accountId)
        {
            _ = games.Value.ExecuteAsync(accountId, GameActionKind.StopActivity);
        }
        else
        {
            taskStop.StopAll(TaskStopReason.UserRequested);
        }
    }

    /// <summary>
    /// 暂停或继续正在做的任务。
    /// </summary>
    public void TogglePause()
    {
        if (FindRemoteAccount() is { } accountId)
        {
            _ = games.Value.TogglePauseAsync(accountId);
        }
        else
        {
            RunnerContext.Instance.IsSuspend = !RunnerContext.Instance.IsSuspend;
        }
    }

    /// <summary>
    /// 眼前的游戏由后台进程操作时，它所属的账号。
    /// </summary>
    /// <returns>由本进程操作，或还没有打开时为 null</returns>
    private string? FindRemoteAccount()
    {
        if (!bootstrap.Context.IsRoot)
        {
            return null;
        }

        var accountId = games.Value.GetFocusedAccountId();
        return games.Value.Find(accountId) is { IsOpen: true, Place: not GamePlace.Local } ? accountId : null;
    }
}
