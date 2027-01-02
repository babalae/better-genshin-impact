using System;
using BetterGenshinImpact.Service.ExternalAccess.Operations;

namespace BetterGenshinImpact.Service.GameHosting;

/// <summary>
/// 一个进程对自己所操作的游戏的描述，变化时整份更新。主程序直接使用，后台进程经 <c>state</c> 消息上报。
/// </summary>
public sealed record GameReport
{
    /// <summary>游戏没有打开时的状态。</summary>
    public static GameReport Closed { get; } = new();

    /// <summary>是否正在打开：找窗口、启动游戏，或等待网页版云原神登录和排队。</summary>
    public bool IsStarting { get; init; }

    /// <summary>是否已经能截图和操作。</summary>
    public bool IsRunning { get; init; }

    /// <summary>能截图，但刚启动的游戏还在加载或停在登录界面，没有进入。</summary>
    public bool IsEntering { get; init; }

    /// <summary>在本机游戏里认出的账号；还没有认出来，或不在本机时为 null。</summary>
    public string? LoginAccountId { get; init; }

    /// <summary>是否停在登录页，需要用户登录。</summary>
    public bool NeedsLogin { get; init; }

    /// <summary>进入游戏后又失去了连接，不是用户主动关闭。</summary>
    public bool IsLost { get; init; }

    /// <summary>后台进程正在正常退出，随后的断开不算失去连接；主程序始终为 false。</summary>
    public bool IsExiting { get; init; }

    /// <summary>最近一次打开失败的原因；重新打开后清除。</summary>
    public string? Error { get; init; }

    /// <summary>网页版云原神窗口是否显示在桌面上；其他地方始终为 false。</summary>
    public bool IsWindowVisible { get; init; }

    /// <summary>正在做的任务；空闲时为 null。</summary>
    public GameActivity? Activity { get; init; }

    /// <summary>排队的计划数量。</summary>
    public int QueuedRuns { get; init; }

    /// <summary>
    /// 最近一次独立任务运行，内容为对外接口的 JSON；主程序据此发布事件，任务结束后也能知道结果。没有运行过时为 null。
    /// </summary>
    public string? SoloRun { get; init; }

    /// <summary>失去连接时正在执行的计划，重新连接后可以继续；没有时为 null。</summary>
    public GameActivity? Interrupted { get; init; }

    /// <summary>
    /// 归纳为界面使用的六种状态之一。
    /// </summary>
    public GameState GetState() => this switch
    {
        { IsStarting: true, NeedsLogin: true } => GameState.NeedsLogin,
        { IsStarting: true } => GameState.Opening,
        { Activity: not null } => GameState.Busy,
        { IsRunning: true, IsEntering: true } => GameState.Opening,
        { IsRunning: true } => GameState.Ready,
        { IsLost: true } => GameState.Lost,
        _ => GameState.Closed
    };
}

/// <summary>
/// 正在做的任务。
/// </summary>
/// <param name="Kind">任务种类</param>
/// <param name="Id">运行 ID；从旧界面启动的任务没有</param>
/// <param name="Name">计划或任务的名称；不知道时为 null</param>
/// <param name="IsPaused">是否已暂停</param>
public sealed record GameActivity(ActivityKind Kind, string? Id, string? Name, bool IsPaused)
{
    /// <summary>开始时间。</summary>
    public DateTimeOffset StartedAt { get; init; }

    /// <summary>计划 ID；不是计划时为 null。</summary>
    public string? PlanId { get; init; }

    /// <summary>独立任务的标识；不是独立任务时为 null。</summary>
    public string? SoloTaskId { get; init; }

    /// <summary>正在等用户在游戏里登录要运行的账号时，给用户的说明；不需要用户处理时为 null。</summary>
    public string? LoginRequest { get; init; }

    /// <summary>为哪个账号运行；还没有确定时为 null。</summary>
    public string? AccountId { get; init; }

    /// <summary>计划中正在执行的任务地址。</summary>
    public string? TaskAddress { get; init; }

    /// <summary>计划中正在执行的任务名称。</summary>
    public string? TaskName { get; init; }

    /// <summary>计划中的第几个任务，从 1 开始；还没有开始第一个任务，或不是计划时为 0。</summary>
    public int Index { get; init; }

    /// <summary>计划的任务总数；不是计划时为 0。</summary>
    public int Total { get; init; }
}
