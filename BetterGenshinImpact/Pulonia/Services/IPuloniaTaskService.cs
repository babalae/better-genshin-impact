using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Pulonia.Models;

namespace BetterGenshinImpact.Pulonia.Services;

/// <summary>
/// Pulonia 计划提交、状态查询、等待和取消的进程内统一入口。
/// </summary>
public interface IPuloniaTaskService
{
    /// <summary>
    /// 当前进程已经注册的任务能力说明，供任务创建和参数编辑界面复用。
    /// </summary>
    IReadOnlyList<PuloniaTaskDefinition> Definitions { get; }

    /// <summary>
    /// 启动恢复提示：备份回退、上次未正常结束的运行、被跳过的损坏历史文件、无法写入历史的运行；没有这些事件时为空。
    /// </summary>
    string? RecoveryNotice { get; }

    /// <summary>
    /// 任一运行状态变化后触发；订阅方应再读取不可变状态视图。
    /// </summary>
    event EventHandler<PuloniaTaskRunChangedEventArgs>? RunChanged;

    /// <summary>
    /// 固定计划的运行快照并加入本进程的串行队列。界面、定时和接口不直接调用，都经过主程序的运行调度。
    /// </summary>
    /// <param name="request">要运行什么。</param>
    /// <param name="context">为谁运行；为空时为当前账号，并由本服务生成运行 ID。</param>
    /// <param name="transientPlan">已经固定内容的计划：运行调度在轮到时读取的，或快速运行中不保存的；为空时读取请求中的已保存计划。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>运行 ID（形如 <c>run_yyyyMMdd-HHmmss-xxxx</c>）。</returns>
    Task<string> EnqueueAsync(PuloniaTaskRequest request, PuloniaRunContext? context = null, PuloniaTaskPlan? transientPlan = null,
        CancellationToken ct = default);

    /// <summary>
    /// 查询指定运行的最新不可变状态。
    /// </summary>
    Task<PuloniaTaskRunView> GetRunAsync(string runId, CancellationToken ct = default);

    /// <summary>
    /// 按提交时间倒序列出当前状态与已经落盘的不可变历史；历史视图的 <see cref="PuloniaTaskRunView.SnapshotJson"/> 在首次读取时才从历史文件加载。
    /// </summary>
    Task<IReadOnlyList<PuloniaTaskRunView>> ListRunsAsync(CancellationToken ct = default);

    /// <summary>
    /// 等待运行进入最终状态；调用方令牌只取消本次等待，不取消运行。
    /// </summary>
    Task<PuloniaTaskRunView> WaitForCompletionAsync(string runId, CancellationToken ct = default);

    /// <summary>
    /// 显式取消排队或正在执行的运行，并等待当前执行器确认退出。
    /// </summary>
    Task CancelAsync(string runId, CancellationToken ct = default);

    /// <summary>
    /// 只发出取消、不等待执行器退出：排队请求直接转为已取消并归档，执行中的运行转为停止中；已结束的运行忽略。
    /// 供对外操作使用，避免响应等待运行结束。
    /// </summary>
    /// <param name="runId">运行 ID。</param>
    /// <param name="ct">取消令牌。</param>
    /// <exception cref="KeyNotFoundException">运行不存在。</exception>
    Task RequestCancelAsync(string runId, CancellationToken ct = default);

    // 完成记录属于账号进度：读取、清除与变化通知见 IPuloniaAccountService。

    /// <summary>
    /// 按已保存计划的当前配置预测一次运行：与提交相同地准备快照，但不入队、不写运行状态。
    /// 每个叶子给出执行、禁用、因路线 CD 跳过或本次重复的预测，运行到节点时仍会重新判定。
    /// 按 <paramref name="accountId"/> 的完成记录判断，为空时为当前账号；日切按该账号的服务器时区。
    /// </summary>
    /// <param name="request">运行请求。</param>
    /// <param name="accountId">为哪个账号预测；为空时为当前账号。</param>
    /// <param name="ct">取消令牌。</param>
    Task<PuloniaTaskRunPreview> PreviewAsync(PuloniaTaskRequest request, string? accountId = null, CancellationToken ct = default);
}
