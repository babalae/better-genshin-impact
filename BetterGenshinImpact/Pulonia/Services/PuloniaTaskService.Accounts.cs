using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Pulonia.Models;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Pulonia.Services;

/// <summary>
/// 同一任务服务在运行开始时确定运行账户：没有指定账户时读取游戏里的 UID，读到谁就为谁执行；
/// 计划指定账户时核验 UID，不是该账户就切换。普通计划和一条龙相同，只要计划含启用的游戏节点。
/// </summary>
public sealed partial class PuloniaTaskService
{
    // 切换与核验入口（显式构造的纯任务服务可不注册此游戏依赖）由 _localNodes 持有，运行账户的准备与 UID 读取都经过它。

    /// <summary>账户目录、账户占用与账户进度的应用服务。</summary>
    private readonly IPuloniaAccountService _accounts;

    /// <summary>
    /// 取得游戏输入租约的入口；默认使用游戏任务协调器。单元测试可替换为不触碰游戏的租约，配合假的切号器验证账户流程。
    /// </summary>
    internal Func<CancellationToken, Task<PuloniaGameTaskLease>> GameLeaseFactory
    {
        get => _localNodes.AcquireLeaseAsync;
        init => _localNodes.AcquireLeaseAsync = value;
    }

    /// <summary>
    /// 运行账户确定后，把请求的服务器偏移改为该账户服务器时区的偏移，路线 CD 的日切按它计算。
    /// 只在本次运行的执行流程中调用。
    /// </summary>
    /// <param name="state">本次运行。</param>
    /// <param name="account">运行账户。</param>
    private void ApplyAccountServerTime(RunState state, PuloniaGenshinAccountProfile account)
    {
        var offsetMinutes = PuloniaServerTime.GetUtcOffsetMinutes(account.ServerTimeZone);
        lock (_runsGate)
            state.UseServerUtcOffset(offsetMinutes);
    }

    // 运行总在本实例执行：UID 从本实例的游戏读取，完成记录的 instance 也记本实例（_accounts.CurrentInstanceKey）。

    /// <summary>
    /// 起始任务及其后是否含启用的游戏节点；只有这样的运行才确定运行账户，只有 Shell 的运行不确定。
    /// </summary>
    /// <param name="state">本次运行。</param>
    private bool RequiresRunAccount(RunState state)
        => EnumerateLeafTasks(state.Snapshot.RootTask)
            .SkipWhile(task => state.Request.StartTaskAddress is { } start
                && !PuloniaTaskRunClassifier.IsInSubtree(task.TaskAddress, start))
            .Any(task => task.IsEnabled
            && _definitions.TryGetValue(task.TaskType, out var definition) && definition.RequiresGameSession);

    /// <summary>
    /// 在执行第一个节点前确定运行账户并取得它的占用；结果耐久保存后才能产生业务副作用。
    /// 无法确定、被占用或切换失败时不执行任何任务，运行进入待处理。
    /// </summary>
    /// <param name="state">本次运行。</param>
    /// <param name="ct">运行取消令牌。</param>
    private async Task PrepareRunAccountAsync(RunState state, CancellationToken ct)
    {
        if (!RequiresRunAccount(state)) return;
        try
        {
            if (state.Snapshot.GenshinAccountJson is { } accountJson)
                await PrepareSpecifiedAccountAsync(state, PuloniaTaskJson.Read<PuloniaGenshinAccountProfile>(accountJson), ct)
                    .ConfigureAwait(false);
            else
                await IdentifyAccountAsync(state, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is PuloniaGenshinAccountException or PuloniaRunAccountException)
        {
            // 运行结果只写入执行记录，这里同时写入日志窗口，避免停止后界面上没有任何说明
            _logger.LogWarning("未执行任何任务：{Message}", ex.Message);
            throw;
        }
        await PersistCriticalStateAsync().ConfigureAwait(false);
        RaiseRunChanged(state.RunId);
    }

    /// <summary>
    /// 计划没有指定账户：游戏里登录的是谁就为谁执行。只截图读取 UID，不按键；目录中没有的 UID 自动登记为新账户。
    /// 读不到 UID 时，目录只有一个账户就为它执行，有多个时停下，避免记错账户。
    /// </summary>
    /// <param name="state">本次运行。</param>
    /// <param name="ct">运行取消令牌。</param>
    private async Task IdentifyAccountAsync(RunState state, CancellationToken ct)
    {
        SetCurrentTask(state, GetAccountAddress(state), "正在读取游戏里的 UID。");
        var accounts = (await _accounts.LoadAccountsAsync(ct).ConfigureAwait(false)).Accounts;
        var knownUids = accounts.Select(item => item.Uid).OfType<string>().ToArray();
        var uid = await _localNodes.ReadUidAsync(knownUids, ct).ConfigureAwait(false);
        PuloniaGenshinAccountProfile account;
        if (uid is not null)
            account = await _accounts.GetOrAddAccountByUidAsync(uid, ct).ConfigureAwait(false);
        else if (accounts.Count == 1)
            account = accounts[0];
        else
            throw new PuloniaRunAccountException("读不到游戏里的 UID，不能确定是哪个账户。"
                + "请确认已进入游戏、画面右下角能看到 UID，再重新运行。");
        SetRunAccount(state, account);
        lock (_runsGate)
            state.VerifiedUid = uid;
        _logger.LogInformation("本次为账户“{Name}”执行", account.Name);
    }

    /// <summary>
    /// 计划指定了账户：先占用再切换，避免切换后才发现它正在别处运行。游戏里已经是该账户时不切换。
    /// </summary>
    /// <param name="state">本次运行。</param>
    /// <param name="account">快照固定的账户资料。</param>
    /// <param name="ct">运行取消令牌。</param>
    private async Task PrepareSpecifiedAccountAsync(RunState state, PuloniaGenshinAccountProfile account, CancellationToken ct)
    {
        var address = GetAccountAddress(state);
        SetCurrentTask(state, address, "正在准备原神账户：“" + account.Name + "”。");
        SetRunAccount(state, account);
        var uid = await _localNodes.PrepareAccountAsync(account, ct).ConfigureAwait(false);
        // 核验 UID 与“切换账户”节点结果随后在同一次写入中落盘
        lock (_runsGate)
        {
            state.VerifiedUid = uid;
            state.NodeResults.Add(new PuloniaTaskNodeResult(address, "切换账户", "genshin.account.prepare", 1,
                PuloniaTaskNodeStatus.Succeeded, "账户已核验，实际 UID：" + uid, state.StartedAt!.Value, DateTimeOffset.UtcNow));
        }
    }

    /// <summary>确定账户阶段在运行进度中使用的地址。</summary>
    /// <param name="state">本次运行。</param>
    private static string GetAccountAddress(RunState state) => state.Snapshot.RootTask.TaskAddress + "/account";

    /// <summary>
    /// 记下运行账户，按它的服务器计算日切，并取得账户占用。
    /// </summary>
    /// <param name="state">本次运行。</param>
    /// <param name="account">运行账户。</param>
    /// <exception cref="PuloniaRunAccountException">账户正在其他实例运行，或占用文件无法建立。</exception>
    private void SetRunAccount(RunState state, PuloniaGenshinAccountProfile account)
    {
        lock (_runsGate)
            state.AccountId = account.Id;
        ApplyAccountServerTime(state, account);
        AcquireAccountOccupancy(state, account);
    }

    /// <summary>
    /// 取得运行账户的占用，句柄保存在运行状态中，执行流程结束时释放。
    /// 已被占用时不等待、不排队，运行进入待处理；占用文件无法建立时同样不执行任何任务。
    /// </summary>
    /// <param name="state">本次运行。</param>
    /// <param name="account">运行账户。</param>
    /// <exception cref="PuloniaRunAccountException">账户已被占用或占用文件无法建立。</exception>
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
            throw new PuloniaRunAccountException($"无法取得账户“{account.Name}”的占用，未执行任何任务：{ex.Message}");
        }
        if (occupancy is null)
        {
            var who = occupant is null ? "另一个实例" : PuloniaAccountService.DescribeOccupant(occupant);
            throw new PuloniaRunAccountException($"账户“{account.Name}”正在{who}运行，本次没有执行。同一账户不能同时在两个实例运行。");
        }
        state.AccountOccupancy = occupancy;
    }

    /// <inheritdoc />
    public async Task<string?> GetLatestRunAccountIdAsync(CancellationToken ct = default)
    {
        await _initialization.WaitAsync(ct).ConfigureAwait(false);
        lock (_runsGate)
            return _history.Values.Where(record => record.Instance == _accounts.CurrentInstanceKey)
                .Select(record => (record.StartedAt, record.AccountId))
                .Concat(_runs.Values.Select(state => (state.StartedAt, state.AccountId)))
                .Where(run => run.AccountId is not null)
                .OrderByDescending(run => run.StartedAt)
                .Select(run => run.AccountId)
                .FirstOrDefault();
    }
}
