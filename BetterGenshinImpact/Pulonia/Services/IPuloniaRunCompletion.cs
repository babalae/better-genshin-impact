using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Pulonia.Models;

namespace BetterGenshinImpact.Pulonia.Services;

/// <summary>
/// 计划“完成后”设置用到的外部能力：发送通知、检查每日奖励、关闭游戏、桌面分身、软件或电脑。
/// 何时执行由 <see cref="PuloniaTaskService"/> 决定，单元测试替换本接口以避免触碰游戏和电脑。
/// </summary>
public interface IPuloniaRunCompletion
{
    /// <summary>发送“开始”通知。</summary>
    /// <param name="planName">计划名称。</param>
    /// <param name="purpose">计划用途，决定使用一条龙还是任务计划的通知事件。</param>
    void NotifyStarted(string planName, PuloniaTaskPlanPurpose purpose);

    /// <summary>发送“结束”通知，并等待发送完成，避免随后关闭软件时通知丢失。</summary>
    /// <param name="planName">计划名称。</param>
    /// <param name="purpose">计划用途，决定使用一条龙还是任务计划的通知事件。</param>
    /// <param name="isSuccess">是否全部成功。</param>
    /// <param name="summary">结果说明。</param>
    Task NotifyFinishedAsync(string planName, PuloniaTaskPlanPurpose purpose, bool isSuccess, string summary);

    /// <summary>在游戏中检查每日委托奖励是否领取，并发送检查结果。</summary>
    /// <param name="runtime">调用方已取得的游戏运行环境。</param>
    /// <param name="ct">取消令牌。</param>
    Task CheckRewardsAsync(GameRuntime runtime, CancellationToken ct);

    /// <summary>执行完成后操作。</summary>
    /// <param name="action">操作，可以包含多项。</param>
    Task RunActionAsync(PuloniaCompletionAction action);
}
