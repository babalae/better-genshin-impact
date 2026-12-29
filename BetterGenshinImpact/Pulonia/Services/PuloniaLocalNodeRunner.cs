using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Pulonia.Executors;
using BetterGenshinImpact.Pulonia.Models;

namespace BetterGenshinImpact.Pulonia.Services;

/// <summary>
/// 在本进程的游戏中执行一个快照叶子节点、准备账号或读取当前 UID。所有运行（含主实例下发到本实例的运行）都按同一顺序执行：
/// 取租约 → 核验 UID → 建上下文 → 进入会话作用域 → 调用执行器；每次尝试都重新取租约，租约不跨重试持有。
/// </summary>
internal sealed class PuloniaLocalNodeRunner
{
    /// <summary>
    /// 等用户在游戏里登录时，两次读取的间隔。
    /// </summary>
    private static readonly TimeSpan LoginCheckInterval = TimeSpan.FromSeconds(1);

    /// <summary>
    /// 账号准备与核验；没有注册时不核验 UID，账号准备直接失败。
    /// </summary>
    private readonly IPuloniaGenshinAccountSwitcher? _accountSwitcher;

    /// <summary>
    /// 取得游戏输入所有权与运行环境的入口；默认使用游戏任务协调器，单元测试可替换为不触碰游戏的租约。
    /// </summary>
    internal Func<CancellationToken, Task<PuloniaGameTaskLease>> AcquireLeaseAsync { get; set; }

    /// <summary>
    /// 建立本地节点执行入口。
    /// </summary>
    /// <param name="gameTaskCoordinator">游戏节点协调器。</param>
    /// <param name="accountSwitcher">账号切换与核验。</param>
    public PuloniaLocalNodeRunner(PuloniaGameTaskCoordinator gameTaskCoordinator, IPuloniaGenshinAccountSwitcher? accountSwitcher)
    {
        AcquireLeaseAsync = gameTaskCoordinator.AcquireAsync;
        _accountSwitcher = accountSwitcher;
    }

    /// <summary>
    /// 执行一次节点尝试。
    /// </summary>
    /// <param name="executor">节点类型对应的执行器。</param>
    /// <param name="task">快照节点。</param>
    /// <param name="runId">所属运行 ID。</param>
    /// <param name="snapshot">运行快照。</param>
    /// <param name="attempt">从 1 开始的尝试次数。</param>
    /// <param name="requiresGameSession">节点是否需要游戏会话。</param>
    /// <param name="expectedUid">运行账号的 UID，游戏节点前核验；运行开始时没有读到 UID 时为空，不核验。</param>
    /// <param name="accountId">本次运行的运行账号 ID；未确定时为空。</param>
    /// <param name="ct">节点取消令牌。</param>
    /// <returns>执行器结果。</returns>
    /// <exception cref="PuloniaGenshinAccountException">取得输入后核验 UID 失败，未进入业务。</exception>
    public async Task<PuloniaTaskOutcome> ExecuteAsync(IPuloniaTaskExecutor executor, PuloniaTaskPreparedTask task,
        string runId, PuloniaTaskSnapshot snapshot, int attempt, bool requiresGameSession, string? expectedUid,
        string? accountId, CancellationToken ct)
    {
        // 1. 游戏节点取得输入所有权与运行环境；纯任务不触碰游戏
        using var lease = requiresGameSession ? await AcquireLeaseAsync(ct).ConfigureAwait(false) : null;
        // 2. 取得输入后再读一次 UID，已换成其他账号时不进入业务
        if (lease is not null && expectedUid is not null)
            await VerifyAsync(lease.Runtime, expectedUid, ct).ConfigureAwait(false);
        // 3. 游戏节点把租约记录的运行环境交给执行器，节点内的任务只使用它
        var context = new PuloniaTaskExecutionContext(runId, snapshot, attempt, task.TaskAddress, lease?.Runtime, accountId);
        // 4. 持有任务锁期间标记会话，执行器内部不能再通过 TaskRunner 启动任务
        using (lease is not null ? GameTaskSessionScope.Enter() : null)
        {
            return await executor.ExecuteAsync(task, context, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 在本进程的游戏中准备指定账号并返回完整核验 UID。
    /// </summary>
    /// <param name="account">运行快照中固定的账号资料；图片按快照路径读取，凭据按账号固定目标名读取最新值。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>完整核验 UID。</returns>
    /// <exception cref="PuloniaGenshinAccountException">无法准备游戏环境、切换或核验账号。</exception>
    public async Task<string> PrepareAccountAsync(PuloniaGenshinAccountProfile account, CancellationToken ct)
    {
        var accountSwitcher = _accountSwitcher
                              ?? throw new PuloniaGenshinAccountException("当前环境没有账号切换能力。", new InvalidOperationException());
        using var lease = await AcquireAccountLeaseAsync(ct).ConfigureAwait(false);
        try
        {
            return await accountSwitcher.PrepareAsync(lease.Runtime, account, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 失败原因由调用方写入日志窗口和执行记录，这里只转换为账号失败。
            throw new PuloniaGenshinAccountException(ex.Message, ex) { IsLoginRequired = lease.Runtime is not { IsStopping: true } };
        }
    }

    /// <summary>
    /// 等用户在游戏里登录要运行的账号，只截图读取 UID，不按键，直到读到为止。
    /// </summary>
    /// <param name="knownUids">预期会读到的 UID，读到其中之一时不用再读一次确认。</param>
    /// <param name="isExpected">读到的 UID 是不是要等的账号。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>完整 UID。</returns>
    /// <exception cref="PuloniaGenshinAccountException">无法准备游戏环境，或等待期间游戏关闭了。</exception>
    public async Task<string> WaitForLoginAsync(IReadOnlyCollection<string> knownUids, Func<string, bool> isExpected, CancellationToken ct)
    {
        // 一直持有租约，用户操作游戏期间不会有别的任务或实时触发器插进来
        using var lease = await AcquireAccountLeaseAsync(ct).ConfigureAwait(false);
        while (true)
        {
            if (await _accountSwitcher!.ReadConfirmedUidAsync(lease.Runtime, knownUids, ct).ConfigureAwait(false) is { } uid && isExpected(uid))
                return uid;
            if (lease.Runtime is { IsStopping: true })
                throw new PuloniaGenshinAccountException("等待登录期间，游戏关闭了。", new InvalidOperationException());
            await Task.Delay(LoginCheckInterval, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 在本进程的游戏中只读地读取当前 UID，供没有指定账号的运行确定运行账号：不按键，读不到时约 3 秒后返回。
    /// </summary>
    /// <param name="knownUids">账号目录里已有的 UID，优先识别为其中之一。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>完整 UID；读不到或没有切号器（纯任务服务）时为 null。</returns>
    /// <exception cref="PuloniaGenshinAccountException">无法准备游戏环境。</exception>
    public async Task<string?> ReadUidAsync(IReadOnlyCollection<string> knownUids, CancellationToken ct)
    {
        if (_accountSwitcher is null)
            return null;
        using var lease = await AcquireAccountLeaseAsync(ct).ConfigureAwait(false);
        return await _accountSwitcher.ReadConfirmedUidAsync(lease.Runtime, knownUids, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 为读取 UID 或切换账号取得游戏租约；环境无法准备时按账号失败处理，不进入业务。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    private async Task<PuloniaGameTaskLease> AcquireAccountLeaseAsync(CancellationToken ct)
    {
        try { return await AcquireLeaseAsync(ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { throw new PuloniaGenshinAccountException("无法准备游戏环境：" + ex.Message, ex); }
    }

    /// <summary>
    /// 核验当前登录 UID；没有账号切换能力时跳过（纯任务服务）。
    /// </summary>
    private async Task VerifyAsync(GameRuntime runtime, string expectedUid, CancellationToken ct)
    {
        if (_accountSwitcher is null) return;
        try { await _accountSwitcher.VerifyAsync(runtime, expectedUid, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { throw new PuloniaGenshinAccountException(ex.Message, ex); }
    }
}
