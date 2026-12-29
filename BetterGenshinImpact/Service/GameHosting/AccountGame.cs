using System;
using BetterGenshinImpact.Pulonia.Models;

namespace BetterGenshinImpact.Service.GameHosting;

/// <summary>
/// 一个账号打开着的游戏，内容不变的快照。
/// </summary>
/// <param name="AccountId">账号 ID</param>
/// <param name="Place">实际打开的地方；之后修改“在哪里玩”不影响它</param>
/// <param name="Report">游戏的状态</param>
public sealed record AccountGame(string AccountId, GamePlace Place, GameReport Report)
{
    /// <summary>
    /// 主程序与后台进程的连接断开了，正在等待恢复；游戏和任务可能仍在继续。
    /// </summary>
    public bool IsReconnecting { get; init; }

    /// <summary>
    /// 这次打开的开始时间；主程序重新启动前就在后台打开着的为默认值。
    /// </summary>
    public DateTimeOffset OpenedAt { get; init; }

    /// <summary>
    /// 正在关闭。
    /// </summary>
    public bool IsClosing { get; init; }

    /// <summary>
    /// 六种状态之一。
    /// </summary>
    public GameState State => Report.GetState();

    /// <summary>
    /// 是否还占着这个地方：没有打开成功、只留下失败原因的不算。
    /// </summary>
    public bool IsOpen => State is not GameState.Closed;
}

/// <summary>
/// 打开游戏前需要用户决定的冲突。
/// </summary>
/// <param name="occupant">占用者：同一个账号开在别处，或别的账号占着这个地方</param>
/// <param name="place">想要打开的地方</param>
public sealed class GameConflictException(AccountGame occupant, GamePlace place)
    : InvalidOperationException("这个账号正开在另一个地方，或者要用的地方正开着别的账号。")
{
    /// <summary>
    /// 占用者。
    /// </summary>
    public AccountGame Occupant { get; } = occupant;

    /// <summary>
    /// 想要打开的地方。
    /// </summary>
    public GamePlace Place { get; } = place;
}
