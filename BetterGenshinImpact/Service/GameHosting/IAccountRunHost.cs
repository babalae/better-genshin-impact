using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;

namespace BetterGenshinImpact.Service.GameHosting;

/// <summary>
/// 运行调度对游戏的操作。由 <see cref="AccountGameService"/> 实现，单元测试使用假的实现。
/// </summary>
public interface IAccountRunHost
{
    /// <summary>打开着的全部游戏，包括连接断开的。</summary>
    IReadOnlyList<AccountGame> GetAll();

    /// <summary>本机的原神是否已经在运行，包括用户自己打开、还没有开始截图的。</summary>
    bool IsLocalGameRunning { get; }

    /// <summary>打开账号的游戏，等到能够操作后返回。</summary>
    /// <param name="accountId">账号 ID</param>
    /// <param name="isOtherPlaying">是否有别的账号正在另一处玩；是时在进入游戏之前先换成目标账号，避免把它顶下线</param>
    /// <param name="ct">取消打开</param>
    Task OpenAsync(string accountId, bool isOtherPlaying, CancellationToken ct);

    /// <summary>关闭账号的游戏。</summary>
    /// <param name="accountId">账号 ID</param>
    /// <param name="keepsDesktop">在桌面分身里玩时，是否保留分身给下一个账号用</param>
    Task CloseAsync(string accountId, bool keepsDesktop);

    /// <summary>把一次运行交给执行它的进程。</summary>
    /// <param name="place">在哪里执行；不是本机时，账号的游戏必须已经打开</param>
    /// <param name="submission">运行内容，其中必须指明账号和运行 ID</param>
    /// <param name="ct">取消提交</param>
    Task SubmitRunAsync(GamePlace place, RunSubmission submission, CancellationToken ct);

    /// <summary>等一次已经交出的运行结束。与后台进程的连接断开时等它恢复。</summary>
    /// <param name="place">在哪里执行</param>
    /// <param name="accountId">账号 ID</param>
    /// <param name="runId">运行 ID</param>
    /// <param name="ct">取消等待，不影响运行</param>
    /// <returns>结果；执行它的进程已经不在时为 null，以执行记录为准</returns>
    Task<PuloniaRunResult?> WaitRunAsync(GamePlace place, string accountId, string runId, CancellationToken ct);

    /// <summary>停止一次已经交出的运行，不等它退出。</summary>
    /// <param name="place">在哪里执行</param>
    /// <param name="accountId">账号 ID</param>
    /// <param name="runId">运行 ID</param>
    Task CancelRunAsync(GamePlace place, string accountId, string runId);

    /// <summary>停止账号的游戏正在做的任何任务，不等它退出。</summary>
    /// <param name="accountId">账号 ID</param>
    Task StopActivityAsync(string accountId);
}

/// <summary>
/// 交给执行进程的一次运行。
/// </summary>
/// <param name="Request">要运行什么</param>
/// <param name="PlanJson">不保存的计划的内容；运行已保存的计划时为空</param>
/// <param name="Context">为谁运行</param>
public sealed record RunSubmission(PuloniaTaskRequest Request, string? PlanJson, PuloniaRunContext Context)
{
    /// <summary>
    /// 读取不保存的计划；运行已保存的计划时为 null。
    /// </summary>
    public PuloniaTaskPlan? ReadPlan() => PlanJson is null ? null : PuloniaTaskJson.ReadPlan(PlanJson);
}
