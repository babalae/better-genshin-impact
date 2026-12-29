using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Pulonia.Models;

namespace BetterGenshinImpact.Pulonia.Services;

/// <summary>
/// Pulonia 账号的应用服务：账号目录、账号占用与账号进度（完成记录、首领领奖次数）。存储由 <see cref="PuloniaTaskStore"/> 负责，
/// 这里负责跨文件的规则（删除账号前的引用检查）、变化通知和完成记录的按修改时间缓存。账号不和实例绑定：运行为哪个账号执行，由运行开始时游戏里的 UID 或计划的指定决定。
/// </summary>
/// <remarks>
/// 账号占用（<c>run.lock</c>）与在线标记（<c>online.lock</c>）通过共享文件判断，账号进度的读写同样不经过 IPC。
/// </remarks>
public interface IPuloniaAccountService
{
    /// <summary>
    /// 本进程写入或清除了某个账号的账号进度后立即触发；在写入线程上触发，订阅方负责切换到自己的 UI 线程。
    /// 其他实例的写入不触发，靠 <see cref="ListRouteCompletionsAsync"/> 比较修改时间发现。
    /// </summary>
    event EventHandler<PuloniaAccountProgressChangedEventArgs>? AccountProgressChanged;

    /// <summary>
    /// 读取一个账号的完成记录（每份路线一条）。按文件修改时间缓存，文件变化才重新读取。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>只读列表；记录对象不可修改</returns>
    Task<IReadOnlyList<PuloniaRouteCompletion>> ListRouteCompletionsAsync(string accountId, CancellationToken ct = default);

    /// <summary>
    /// 读取一个账号按路线身份索引的完成记录，与 <see cref="ListRouteCompletionsAsync"/> 共用同一缓存；
    /// 运行判定、任务树标记和运行预览按路线查找时使用。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <param name="ct">取消令牌</param>
    Task<PuloniaRouteCompletionIndex> GetRouteCompletionIndexAsync(string accountId, CancellationToken ct = default);

    /// <summary>
    /// 写入一条完成记录（同一路线只保留最新；同一运行、节点、尝试重复写入时幂等），落盘后触发 <see cref="AccountProgressChanged"/>。
    /// </summary>
    /// <param name="accountId">运行账号 ID</param>
    /// <param name="completion">本次完成的路线</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>是否写入了新记录；幂等重复时为 false</returns>
    Task<bool> RecordRouteCompletionAsync(string accountId, PuloniaRouteCompletion completion, CancellationToken ct = default);

    /// <summary>
    /// 清除一个账号中指定路线的完成记录，让这些路线下次照常执行；运行历史不受影响，不能撤销。
    /// 有记录被删除时触发 <see cref="AccountProgressChanged"/>。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <param name="routes">要清除的路线身份</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>删除的条数</returns>
    Task<int> ClearRouteCompletionsAsync(string accountId, IReadOnlyCollection<string> routes, CancellationToken ct = default);

    /// <summary>
    /// 读取一个账号在一个首领讨伐节点当前重置批次内的累计成功领奖次数。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <param name="planId">计划 ID</param>
    /// <param name="taskId">节点 ID</param>
    /// <param name="resetId">重置批次</param>
    /// <param name="ct">取消令牌</param>
    Task<int> GetBossRewardCountAsync(string accountId, string planId, string taskId, string resetId, CancellationToken ct = default);

    /// <summary>
    /// 确认一次领奖成功后把运行账号的累计次数加 1 并立即落盘，之后触发 <see cref="AccountProgressChanged"/>。
    /// </summary>
    /// <param name="accountId">运行账号 ID</param>
    /// <param name="planId">计划 ID</param>
    /// <param name="taskId">节点 ID</param>
    /// <param name="resetId">重置批次</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>加 1 后的累计次数</returns>
    Task<int> IncrementBossRewardCountAsync(string accountId, string planId, string taskId, string resetId, CancellationToken ct = default);

    /// <summary>本实例的实例键。</summary>
    string CurrentInstanceKey { get; }

    /// <summary>本进程成功保存账号目录后触发；在保存线程上触发，订阅方负责切换到自己的 UI 线程。</summary>
    event EventHandler? AccountsChanged;

    /// <summary>界面当前选中的账号 ID；还没有读取过设置时为 null。</summary>
    string? CurrentAccountId { get; }

    /// <summary>当前账号改变，或当前账号的设置被整份替换后触发；在 UI 线程上触发。</summary>
    event EventHandler? CurrentAccountChanged;

    /// <summary>切换当前账号：各页面改为显示这个账号的设置，不影响正在运行的任务。</summary>
    /// <param name="accountId">账号 ID</param>
    void SelectAccount(string accountId);

    /// <summary>
    /// 用一个账号的内容覆盖另一个账号，覆盖前在目标账号的 backup 目录另存一份。
    /// </summary>
    /// <param name="sourceId">来源账号</param>
    /// <param name="targetId">被覆盖的账号</param>
    /// <param name="includeSettings">是否复制全部设置</param>
    /// <param name="includeCombatTeams">是否复制战斗队伍</param>
    /// <param name="ct">取消令牌</param>
    /// <exception cref="InvalidOperationException">目标账号正在运行任务</exception>
    Task CopyAccountAsync(string sourceId, string targetId, bool includeSettings, bool includeCombatTeams, CancellationToken ct = default);

    /// <summary>
    /// 读取账号目录；首次使用时建立只含“我的账号”的目录。
    /// </summary>
    /// <param name="ct">取消令牌</param>
    /// <returns>账号目录的独立副本</returns>
    Task<PuloniaGenshinAccountSettings> LoadAccountsAsync(CancellationToken ct = default);

    /// <summary>
    /// 保存账号目录及本次填写的登录凭据（先保存目录、后写凭据）。被删除或清空 UID 的账号仍被计划指定、
    /// 或被删除的账号正在运行时拒绝保存。
    /// 按账号保存的数据（路线 CD、首领领奖、库存）以账号 ID 为目录：修改 UID 时不变，删除账号时一并删除。
    /// 保存完成后触发 <see cref="AccountsChanged"/>。
    /// </summary>
    /// <param name="settings">要保存的目录草稿，调用方对象不会被修改</param>
    /// <param name="credentials">以账号 ID 为键的新登录凭据</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>保存后的目录与凭据写入失败说明</returns>
    /// <exception cref="InvalidOperationException">目录不合法、修订冲突或删除被拒绝</exception>
    Task<PuloniaGenshinAccountSaveResult> SaveAccountsAsync(PuloniaGenshinAccountSettings settings,
        IReadOnlyDictionary<string, (string UserName, string Password)> credentials, CancellationToken ct = default);

    /// <summary>
    /// 修改一个账号的服务器时区并保存，之后触发 <see cref="AccountsChanged"/>。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <param name="serverTimeZone">服务器时区</param>
    /// <param name="ct">取消令牌</param>
    Task SetServerTimeZoneAsync(string accountId, PuloniaTaskServerTimeZone serverTimeZone, CancellationToken ct = default);

    /// <summary>
    /// 修改一个账号在哪里玩并保存，之后触发 <see cref="AccountsChanged"/>。只影响下一次打开游戏。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <param name="place">在哪里玩</param>
    /// <param name="ct">取消令牌</param>
    Task SetPlaceAsync(string accountId, GamePlace place, CancellationToken ct = default);

    /// <summary>
    /// 检查一个账号现在能否删除：正在运行时返回原因。
    /// </summary>
    /// <param name="accountId">要删除的账号 ID</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>拒绝删除的原因；可以删除时为 null</returns>
    Task<string?> CheckAccountRemovalAsync(string accountId, CancellationToken ct = default);

    /// <summary>
    /// 取得 UID 对应的账号；目录中没有时自动登记（填给未填 UID 的账号，否则新建“账号 尾号 1234”）并触发 <see cref="AccountsChanged"/>。
    /// 供运行开始时按游戏里的 UID 确定运行账号。
    /// </summary>
    /// <param name="uid">游戏里读到的完整 UID</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>对应账号的独立副本；用户撤销过这个 UID 的登记时为 null</returns>
    Task<PuloniaGenshinAccountProfile?> GetOrAddAccountByUidAsync(string uid, CancellationToken ct = default);

    /// <summary>
    /// 按游戏里的 UID 新建了一个账号，在 <see cref="AccountsChanged"/> 之前触发，供界面提示并允许撤销；在后台线程上触发。
    /// </summary>
    event EventHandler<PuloniaGenshinAccountProfile>? AccountDiscovered;

    /// <summary>
    /// 撤销自动新建的账号，本次启动期间不再按这个 UID 新建。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <param name="ct">取消令牌</param>
    /// <exception cref="InvalidOperationException">账号正在运行任务，信息可以直接展示</exception>
    Task DismissDiscoveredAccountAsync(string accountId, CancellationToken ct = default);

    /// <summary>
    /// 尝试取得账号占用（统筹设计 4.5）：同一账号同一时刻只能被一个运行占用，不论在哪个实例；不等待、不排队。
    /// 占用者为本实例；运行结束或测试切换结束时释放返回的句柄。为运行占用时，触发器和任务在释放前固定使用该账号的设置。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <param name="runId">占用账号的运行 ID；“管理账号”窗口测试切换等非运行操作为 null</param>
    /// <param name="occupant">取得失败时的当前占用者；读不出时为 null</param>
    /// <returns>持有占用的句柄；账号已被占用时为 null</returns>
    IDisposable? TryAcquireAccountOccupancy(string accountId, string? runId, out PuloniaLockOwner? occupant);

    /// <summary>
    /// 账号当前的占用者（任一实例中正在使用该账号的运行或测试切换）；没有被占用时为 null。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    PuloniaLockOwner? GetAccountOccupant(string accountId);

    /// <summary>
    /// 定时或快捷键会为该账号运行的计划（普通计划与一条龙配置），按计划名称排序；读不出的计划文件跳过。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <param name="ct">取消令牌</param>
    Task<IReadOnlyList<PuloniaAccountPlanUsage>> ListPlansTriggeredForAccountAsync(string accountId, CancellationToken ct = default);

    /// <summary>
    /// 删除该账号时会一并删除的数据：登录凭据、不再被引用的账号图片、完成记录、首领领奖次数与库存记录。
    /// 只读取，不删除；账号不在目录中时各项为空。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <param name="ct">取消令牌</param>
    Task<PuloniaAccountRemovalImpact> DescribeAccountRemovalAsync(string accountId, CancellationToken ct = default);
}
