using System;
using System.Collections.Generic;
using BetterGenshinImpact.Pulonia.Models;

namespace BetterGenshinImpact.Service.GameHosting;

/// <summary>
/// 一次“开始”：为一个或多个账号运行同一个计划。
/// </summary>
/// <param name="Request">要运行什么</param>
/// <param name="Accounts">为哪些账号运行，按运行顺序排列；为空时为账号列表中的第一个</param>
public sealed record AccountRunRequest(PuloniaTaskRequest Request, IReadOnlyList<string> Accounts)
{
    /// <summary>不保存的计划，用于快速运行；为空时运行 <see cref="Request"/> 指定的已保存计划。</summary>
    public PuloniaTaskPlan? Plan { get; init; }

    /// <summary>多个账号的先后关系。</summary>
    public PuloniaAccountRunMode Mode { get; init; }

    /// <summary>
    /// 是否由用户在界面上发起：可以等用户登录或换账号，失败时弹窗说明；只为一个账号运行时，做完后不关闭游戏。
    /// </summary>
    public bool IsAttended { get; init; }

    /// <summary>同一个账号的同一计划还没有做完时怎么办。</summary>
    public UnfinishedRunPolicy UnfinishedPolicy { get; init; }
}

/// <summary>
/// 同一个账号的同一计划还没有做完时，又要求开始它。由运行调度在加入队列的同时判断，几个来源同时提交也不会重复。
/// </summary>
public enum UnfinishedRunPolicy
{
    /// <summary>照常排队，用于用户自己点“开始”。</summary>
    Queue,

    /// <summary>跳过还没有做完的账号。</summary>
    SkipUnfinished,

    /// <summary>跳过已经有一个在排队的账号，因此最多再排一个。</summary>
    SkipQueued,

    /// <summary>只要有一个账号还没有做完，就全部不开始，抛出 <see cref="RunUnfinishedException"/>。</summary>
    Reject
}

/// <summary>
/// 计划还没有做完，按要求没有重复开始。
/// </summary>
/// <param name="run">还没有做完的运行</param>
public sealed class RunUnfinishedException(PuloniaTaskRunView run) : Exception($"计划“{run.PlanName}”还没有跑完。")
{
    /// <summary>还没有做完的运行。</summary>
    public PuloniaTaskRunView Run { get; } = run;
}

/// <summary>
/// 一个账号的运行结束了。
/// </summary>
/// <param name="RunId">运行 ID</param>
/// <param name="AccountId">账号 ID</param>
/// <param name="PlanName">计划名称</param>
/// <param name="IsWatched">是否由用户在界面上为这一个账号发起，正在等它开始</param>
/// <param name="HasStarted">是否已经交给执行进程；false 表示游戏没有打开成功等，一个任务都没有做</param>
/// <param name="Result">结果</param>
public sealed record AccountRunFinished(string RunId, string AccountId, string PlanName, bool IsWatched, bool HasStarted, PuloniaRunResult Result);
