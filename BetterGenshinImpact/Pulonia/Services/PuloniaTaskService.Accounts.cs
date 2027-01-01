using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Pulonia.Models;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Pulonia.Services;

/// <summary>
/// 同一任务服务在运行开始时确定运行账号：有多个账号时以选中的账号为准，游戏里不是它就切换；
/// 只有一个账号时用户没有选择过账号，读取游戏里的 UID，读到谁就为谁执行。普通计划和一条龙相同，只要计划含启用的游戏节点。
/// </summary>
public sealed partial class PuloniaTaskService
{
    // 切换与核验入口（显式构造的纯任务服务可不注册此游戏依赖）由 _localNodes 持有，运行账号的准备与 UID 读取都经过它。

    /// <summary>账号目录、账号占用与账号进度的应用服务。</summary>
    private readonly IPuloniaAccountService _accounts;

    /// <summary>
    /// 取得游戏输入租约的入口；默认使用游戏任务协调器。单元测试可替换为不触碰游戏的租约，配合假的切号器验证账号流程。
    /// </summary>
    internal Func<CancellationToken, Task<PuloniaGameTaskLease>> GameLeaseFactory
    {
        get => _localNodes.AcquireLeaseAsync;
        init => _localNodes.AcquireLeaseAsync = value;
    }

    /// <summary>
    /// 运行账号确定后，把请求的服务器偏移改为该账号服务器时区的偏移，路线 CD 的日切按它计算。
    /// 只在本次运行的执行流程中调用。
    /// </summary>
    /// <param name="state">本次运行。</param>
    /// <param name="account">运行账号。</param>
    private void ApplyAccountServerTime(RunState state, PuloniaGenshinAccountProfile account)
    {
        var offsetMinutes = PuloniaServerTime.GetUtcOffsetMinutes(account.ServerTimeZone);
        lock (_runsGate)
            state.UseServerUtcOffset(offsetMinutes);
    }

    // 运行总在本实例执行：UID 从本实例的游戏读取，完成记录的 instance 也记本实例（_accounts.CurrentInstanceKey）。

    /// <summary>
    /// 起始任务及其后是否含启用的游戏节点；只有这样的运行才确定运行账号，只有 Shell 的运行不确定。
    /// </summary>
    /// <param name="state">本次运行。</param>
    private bool RequiresRunAccount(RunState state)
        => EnumerateLeafTasks(state.Snapshot.RootTask)
            .SkipWhile(task => state.Request.StartTaskAddress is { } start
                && !PuloniaTaskRunClassifier.IsInSubtree(task.TaskAddress, start))
            .Any(task => task.IsEnabled
            && _definitions.TryGetValue(task.TaskType, out var definition) && definition.RequiresGameSession);

    /// <summary>
    /// 在执行第一个节点前确定运行账号并取得它的占用；结果耐久保存后才能产生业务副作用。
    /// 无法确定、被占用或切换失败时不执行任何任务，运行进入待处理。
    /// </summary>
    /// <param name="state">本次运行。</param>
    /// <param name="ct">运行取消令牌。</param>
    private async Task PrepareRunAccountAsync(RunState state, CancellationToken ct)
    {
        if (!RequiresRunAccount(state)) return;
        // 无法确定账号时的原因由运行结束的日志统一说明，见 LogRunResult
        var account = state.Snapshot.GenshinAccountJson is { } json ? PuloniaTaskJson.Read<PuloniaGenshinAccountProfile>(json) : null;
        if (account is { Uid.Length: > 0 })
            await PrepareSpecifiedAccountAsync(state, account, ct).ConfigureAwait(false);
        else
            await IdentifyAccountAsync(state, account, ct).ConfigureAwait(false);
        await PersistCriticalStateAsync().ConfigureAwait(false);
        RaiseRunChanged(state.RunId);
    }

    /// <summary>
    /// 按游戏里的 UID 确定账号，只截图读取，不按键。用于两种情况：
    /// 只有一个账号，游戏里登录的是谁就为谁执行，读到新的 UID 时登记为新账号并切换过去，读不到时照常执行；
    /// 选中的账号还没有 UID，把读到的 UID 记给它，读不到或读到别的账号时停下，避免记错。
    /// </summary>
    /// <param name="state">本次运行。</param>
    /// <param name="expected">选中的、还没有 UID 的账号；只有一个账号时为空。</param>
    /// <param name="ct">运行取消令牌。</param>
    private async Task IdentifyAccountAsync(RunState state, PuloniaGenshinAccountProfile? expected, CancellationToken ct)
    {
        SetCurrentTask(state, GetAccountAddress(state), "正在读取游戏里的 UID。");
        var accounts = (await _accounts.LoadAccountsAsync(ct).ConfigureAwait(false)).Accounts;
        var knownUids = accounts.Select(item => item.Uid).OfType<string>().ToArray();
        var uid = await _localNodes.ReadUidAsync(knownUids, ct).ConfigureAwait(false);
        // 用户在操作时，读不到或登录着别的账号都等他处理
        if (expected is not null && state.IsAttended && (uid is null || knownUids.Contains(uid)))
            uid = await WaitForLoginAsync(state, expected, uid is null ? "读不到游戏里的 UID。" : $"游戏里登录的不是“{expected.Name}”。",
                [], item => !knownUids.Contains(item), ct).ConfigureAwait(false);
        var account = uid is null ? null : await _accounts.GetOrAddAccountByUidAsync(uid, ct).ConfigureAwait(false);
        // 只有一个账号时，读不到 UID 也照常执行；用户撤销过新账号的，仍算作原来的账号
        account ??= accounts.Count == 1 ? accounts[0] : throw new PuloniaRunAccountException("读不到游戏里的 UID，不能确定是哪个账号。"
            + "请确认已进入游戏、画面右下角能看到 UID，再重新运行。");
        // 目录中最多一个账号没有 UID，因此新读到的 UID 一定记给了选中的账号；不是它就说明登录着另一个已知账号
        if (expected is not null && account.Id != expected.Id)
            throw new PuloniaRunAccountException($"游戏里登录的是“{account.Name}”，不是“{expected.Name}”。"
                + $"请在游戏里登录“{expected.Name}”，或切换到“{account.Name}”后重新运行。");
        SetRunAccount(state, account);
        // 界面跟着换到游戏里的账号，否则下次会按原来的账号切换
        if (expected is null && uid is not null && _accounts.CurrentAccountId is { } current && current != account.Id)
            _accounts.SelectAccount(account.Id);
        lock (_runsGate)
            state.VerifiedUid = uid;
        _logger.LogInformation("本次为账号“{Name}”执行", account.Name);
    }

    /// <summary>
    /// 以选中的账号为准：先占用再切换，避免切换后才发现它正在别处运行。游戏里已经是该账号时不切换。
    /// </summary>
    /// <param name="state">本次运行。</param>
    /// <param name="account">快照固定的账号资料。</param>
    /// <param name="ct">运行取消令牌。</param>
    private async Task PrepareSpecifiedAccountAsync(RunState state, PuloniaGenshinAccountProfile account, CancellationToken ct)
    {
        var address = GetAccountAddress(state);
        SetCurrentTask(state, address, "正在准备原神账号：“" + account.Name + "”。");
        SetRunAccount(state, account);
        string uid;
        try
        {
            uid = await _localNodes.PrepareAccountAsync(account, ct).ConfigureAwait(false);
        }
        catch (PuloniaGenshinAccountException ex) when (ex.IsLoginRequired && state.IsAttended)
        {
            uid = await WaitForLoginAsync(state, account, ex.Message, [account.Uid!], item => item == account.Uid, ct).ConfigureAwait(false);
        }
        // 核验 UID 与“切换账号”节点结果随后在同一次写入中落盘
        lock (_runsGate)
        {
            state.VerifiedUid = uid;
            state.NodeResults.Add(new PuloniaTaskNodeResult(address, "切换账号", "genshin.account.prepare", 1,
                PuloniaTaskNodeStatus.Succeeded, "账号已核验，实际 UID：" + uid, state.StartedAt!.Value, DateTimeOffset.UtcNow));
        }
    }

    /// <summary>
    /// 用户正在操作，但不能自动换成要运行的账号：请他在游戏里登录，认出来后继续。不限时，用户可以随时停止运行。
    /// </summary>
    /// <param name="state">本次运行。</param>
    /// <param name="account">要运行的账号。</param>
    /// <param name="reason">不能自动换的原因，写入日志。</param>
    /// <param name="knownUids">预期会读到的 UID。</param>
    /// <param name="isExpected">读到的 UID 是不是要等的账号。</param>
    /// <param name="ct">运行取消令牌。</param>
    /// <returns>登录后读到的 UID。</returns>
    private async Task<string> WaitForLoginAsync(RunState state, PuloniaGenshinAccountProfile account, string reason,
        IReadOnlyCollection<string> knownUids, Func<string, bool> isExpected, CancellationToken ct)
    {
        var message = $"请在游戏里登录“{account.Name}”，登录后会自动继续。";
        _logger.LogWarning("{Reason}{Message}", reason, message);
        lock (_runsGate)
            (state.IsWaitingForLogin, state.Message) = (true, message);
        RaiseRunChanged(state.RunId);
        // 用户点“开始”以后窗口常常被游戏挡住，同时发一条通知
        _completion?.NotifyAttention($"“{state.PlanName}”需要换账号：{message}");
        try
        {
            return await _localNodes.WaitForLoginAsync(knownUids, isExpected, ct).ConfigureAwait(false);
        }
        finally
        {
            lock (_runsGate)
                state.IsWaitingForLogin = false;
            RaiseRunChanged(state.RunId);
        }
    }

    /// <summary>确定账号阶段在运行进度中使用的地址。</summary>
    /// <param name="state">本次运行。</param>
    private static string GetAccountAddress(RunState state) => state.Snapshot.RootTask.TaskAddress + "/account";

    /// <summary>
    /// 记下运行账号，按它的服务器计算日切，并取得账号占用。
    /// </summary>
    /// <param name="state">本次运行。</param>
    /// <param name="account">运行账号。</param>
    /// <exception cref="PuloniaRunAccountException">账号正在其他实例运行，或占用文件无法建立。</exception>
    private void SetRunAccount(RunState state, PuloniaGenshinAccountProfile account)
    {
        lock (_runsGate)
            state.AccountId = account.Id;
        ApplyAccountServerTime(state, account);
        AcquireAccountOccupancy(state, account);
    }

    /// <summary>
    /// 取得运行账号的占用，句柄保存在运行状态中，执行流程结束时释放。
    /// 已被占用时不等待、不排队，运行进入待处理；占用文件无法建立时同样不执行任何任务。
    /// </summary>
    /// <param name="state">本次运行。</param>
    /// <param name="account">运行账号。</param>
    /// <exception cref="PuloniaRunAccountException">账号已被占用或占用文件无法建立。</exception>
    private void AcquireAccountOccupancy(RunState state, PuloniaGenshinAccountProfile account)
    {
        IDisposable? occupancy;
        PuloniaLockOwner? occupant;
        try
        {
            occupancy = _accounts.TryAcquireAccountOccupancy(account.Id, state.RunId, out occupant);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PuloniaTaskValidationException)
        {
            throw new PuloniaRunAccountException($"无法取得账号“{account.Name}”的占用，未执行任何任务：{ex.Message}");
        }
        if (occupancy is null)
        {
            var who = occupant is null ? "另一处" : PuloniaAccountService.DescribeOccupant(occupant);
            throw new PuloniaRunAccountException($"账号“{account.Name}”正在{who}运行，本次没有执行。同一账号不能同时在两处运行。");
        }
        state.AccountOccupancy = occupancy;
    }
}
