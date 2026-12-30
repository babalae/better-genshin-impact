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
