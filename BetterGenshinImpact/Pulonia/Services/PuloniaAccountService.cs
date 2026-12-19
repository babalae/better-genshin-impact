using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Pulonia.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BetterGenshinImpact.Pulonia.Services;

/// <summary>
/// 账户应用服务：读写账户目录与账户进度，按 UID 登记账户，删除账户前检查计划引用与占用，并发布变化通知。
/// 所有持久化都委托给 <see cref="PuloniaTaskStore"/>，不直接访问文件；完成记录按文件修改标记缓存。
/// 按账户保存的数据（路线 CD、首领领奖、库存）都在账户目录内，修改 UID 时不变，删除账户时由存储层一并删除。
/// </summary>
public sealed class PuloniaAccountService : IPuloniaAccountService
{
    /// <summary>账户目录、账户进度与计划的存储入口。</summary>
    private readonly PuloniaTaskStore _store;

    /// <summary>记录账户登记等信息。</summary>
    private readonly ILogger<PuloniaAccountService> _logger;

    /// <summary>保护 <see cref="_completionCache"/>；只做字典读写，不在锁内等待文件。</summary>
    private readonly object _progressGate = new();

    /// <summary>
    /// 账户 ID → 最近一次读取的完成记录及读取前的文件修改标记；标记不变时直接复用，本进程写入后移除对应项。
    /// </summary>
    private readonly Dictionary<string, (PuloniaFileStamp? Stamp, PuloniaRouteCompletionIndex Index)> _completionCache =
        new(StringComparer.Ordinal);

    /// <inheritdoc />
    public event EventHandler<PuloniaAccountProgressChangedEventArgs>? AccountProgressChanged;

    /// <inheritdoc />
    public string CurrentInstanceKey { get; }

    /// <inheritdoc />
    public event EventHandler? AccountsChanged;

    /// <summary>
    /// 建立账户服务。
    /// </summary>
    /// <param name="store">Pulonia 存储</param>
    /// <param name="instanceKeyProvider">当前进程的实例键</param>
    /// <param name="logger">日志；为空时不记录</param>
    public PuloniaAccountService(PuloniaTaskStore store, IPuloniaInstanceKeyProvider instanceKeyProvider,
        ILogger<PuloniaAccountService>? logger = null)
    {
        _store = store;
        CurrentInstanceKey = instanceKeyProvider.CurrentInstanceKey;
        _logger = logger ?? NullLogger<PuloniaAccountService>.Instance;
    }

    /// <inheritdoc />
    public Task<PuloniaGenshinAccountSettings> LoadAccountsAsync(CancellationToken ct = default)
        => _store.LoadAccountSettingsAsync(ct);

    /// <inheritdoc />
    public async Task<PuloniaGenshinAccountSaveResult> SaveAccountsAsync(PuloniaGenshinAccountSettings settings,
        IReadOnlyDictionary<string, (string UserName, string Password)> credentials, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        // 1. 找出本次删除的账户与清空 UID 的账户，只对它们检查引用
        var previous = await _store.LoadAccountSettingsAsync(ct).ConfigureAwait(false);
        // 重复或缺失的账户由存储层统一报错，这里只按 ID 收集，不因格式问题提前抛出其他异常。
        var next = new Dictionary<string, PuloniaGenshinAccountProfile>(StringComparer.Ordinal);
        foreach (var account in settings.Accounts ?? [])
            if (account?.Id is { } id) next.TryAdd(id, account);
        var removed = previous.Accounts.Where(account => !next.ContainsKey(account.Id)).ToArray();
        var uidCleared = previous.Accounts.Where(account => account.Uid is not null
            && next.TryGetValue(account.Id, out var edited) && string.IsNullOrEmpty(edited.Uid)).ToArray();
        // 2. 引用检查与保存不在同一把写锁内，检查后到保存前另一实例新增引用的窄竞态不处理，最坏由运行准备报“账户不存在”。
        if (FindOccupancyBlocker(removed) is { } occupancyBlocker)
            throw new InvalidOperationException(occupancyBlocker);
        if (await FindPlanBlockerAsync(removed.Concat(uidCleared).ToArray(), ct).ConfigureAwait(false) is { } planBlocker)
            throw new InvalidOperationException(planBlocker);
        // 3. 委托存储层校验目录结构、检查修订并按“先存目录、后写凭据”保存，被删除账户的数据目录随后删除
        var result = await _store.SaveAccountSettingsAsync(settings, credentials, ct).ConfigureAwait(false);
        AccountsChanged?.Invoke(this, EventArgs.Empty);
        return result;
    }

    /// <inheritdoc />
    public async Task<string?> CheckAccountRemovalAsync(string accountId, CancellationToken ct = default)
    {
        var accounts = await _store.LoadAccountSettingsAsync(ct).ConfigureAwait(false);
        if (accounts.Accounts.SingleOrDefault(account => account.Id == accountId) is not { } target)
            return null;
        return FindOccupancyBlocker([target])
               ?? await FindPlanBlockerAsync([target], ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public IDisposable? TryAcquireAccountOccupancy(string accountId, string? runId, out PuloniaLockOwner? occupant)
        => _store.TryAcquireAccountOccupancy(accountId, new PuloniaLockOwner
        {
            InstanceKey = CurrentInstanceKey, RunId = runId, ProcessId = Environment.ProcessId, StartedAt = DateTimeOffset.UtcNow
        }, out occupant);

    /// <inheritdoc />
    public PuloniaLockOwner? GetAccountOccupant(string accountId) => _store.GetAccountOccupant(accountId);

    /// <inheritdoc />
    public bool IsInstanceOnline(string instanceKey) => instanceKey == CurrentInstanceKey || _store.IsInstanceOnline(instanceKey);

    /// <inheritdoc />
    public async Task<IReadOnlyList<PuloniaAccountPlanUsage>> ListPlansSpecifyingAccountAsync(string accountId,
        CancellationToken ct = default)
    {
        var plans = await _store.ListPlansWithFailuresAsync(ct).ConfigureAwait(false);
        return plans.Items.Where(plan => plan.AccountId == accountId)
            .Select(plan => new PuloniaAccountPlanUsage(plan.Id, plan.Name, plan.Purpose))
            .OrderBy(plan => plan.Purpose).ThenBy(plan => plan.PlanName, StringComparer.CurrentCulture)
            .ToArray();
    }

    /// <inheritdoc />
    public async Task<PuloniaAccountRemovalImpact> DescribeAccountRemovalAsync(string accountId, CancellationToken ct = default)
    {
        var settings = await _store.LoadAccountSettingsAsync(ct).ConfigureAwait(false);
        if (settings.Accounts.FirstOrDefault(account => account.Id == accountId) is not { } target)
            return new PuloniaAccountRemovalImpact(0, 0, false, 0, false);
        var completions = (await ListRouteCompletionsAsync(accountId, ct).ConfigureAwait(false)).Count;
        var bossRewards = await _store.CountBossRewardEntriesAsync(accountId, ct).ConfigureAwait(false);
        var images = _store.ListRemovableAccountImages(target, settings.Accounts).Count;
        return new PuloniaAccountRemovalImpact(completions, bossRewards, target.CredentialReference is not null, images,
            _store.HasInventory(accountId));
    }

    /// <summary>
    /// 要删除的账户正被运行（或测试切换）占用时拒绝：删除会同时删除它的进度目录，正在运行的运行还要写入完成记录。
    /// </summary>
    /// <param name="accounts">将被删除的账户</param>
    /// <returns>拒绝原因；没有阻碍时为 null</returns>
    private string? FindOccupancyBlocker(IReadOnlyCollection<PuloniaGenshinAccountProfile> accounts)
    {
        foreach (var account in accounts)
        {
            if (_store.GetAccountOccupant(account.Id) is { } occupant)
                return $"账户“{account.Name}”正在{DescribeOccupant(occupant)}运行，请等它结束后再删除。";
        }
        return null;
    }

    /// <summary>
    /// 占用者的说明，例如“云原神 · a（运行 run_…）”；文件内容读不出时为“另一个实例”。
    /// </summary>
    /// <param name="occupant">占用者</param>
    internal static string DescribeOccupant(PuloniaLockOwner occupant)
    {
        if (string.IsNullOrEmpty(occupant.InstanceKey))
            return "另一个实例";
        var instance = PuloniaInstanceKey.Describe(occupant.InstanceKey);
        return occupant.RunId is { } runId ? $"{instance}（运行 {runId}）" : instance;
    }

    /// <inheritdoc />
    public async Task<PuloniaGenshinAccountProfile> GetOrAddAccountByUidAsync(string uid, CancellationToken ct = default)
    {
        var (account, added) = await _store.GetOrAddAccountByUidAsync(uid, ct).ConfigureAwait(false);
        if (added)
        {
            _logger.LogInformation("已把游戏里登录的账户（UID 尾号 {Tail}）登记为“{Name}”，可以在账户窗口修改名称", uid[^4..], account.Name);
            AccountsChanged?.Invoke(this, EventArgs.Empty);
        }
        return account;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PuloniaRouteCompletion>> ListRouteCompletionsAsync(string accountId, CancellationToken ct = default)
        => (await GetRouteCompletionIndexAsync(accountId, ct).ConfigureAwait(false)).Completions;

    /// <inheritdoc />
    public async Task<PuloniaRouteCompletionIndex> GetRouteCompletionIndexAsync(string accountId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accountId);
        // 1. 先取修改标记再读内容：读取期间文件被替换时，缓存的是新内容配旧标记，下次比较一定重读，不会漏掉变化
        var stamp = _store.GetRouteCompletionsStamp(accountId);
        lock (_progressGate)
        {
            if (_completionCache.TryGetValue(accountId, out var cached) && cached.Stamp == stamp)
                return cached.Index;
        }
        // 2. 标记变化（含其他实例写入）或首次读取：重新读取并建立索引
        var index = stamp is null
            ? PuloniaRouteCompletionIndex.Empty
            : new PuloniaRouteCompletionIndex(await _store.ReadRouteCompletionsAsync(accountId, ct).ConfigureAwait(false));
        lock (_progressGate)
            _completionCache[accountId] = (stamp, index);
        return index;
    }

    /// <inheritdoc />
    public async Task<bool> RecordRouteCompletionAsync(string accountId, PuloniaRouteCompletion completion, CancellationToken ct = default)
    {
        bool written;
        try { written = await _store.PutRouteCompletionAsync(accountId, completion, ct).ConfigureAwait(false); }
        finally { InvalidateCompletions(accountId); }
        if (written)
            AccountProgressChanged?.Invoke(this, new PuloniaAccountProgressChangedEventArgs(accountId));
        return written;
    }

    /// <inheritdoc />
    public async Task<int> ClearRouteCompletionsAsync(string accountId, IReadOnlyCollection<string> routes, CancellationToken ct = default)
    {
        int removed;
        try { removed = await _store.RemoveRouteCompletionsAsync(accountId, routes, ct).ConfigureAwait(false); }
        finally { InvalidateCompletions(accountId); }
        if (removed > 0)
            AccountProgressChanged?.Invoke(this, new PuloniaAccountProgressChangedEventArgs(accountId));
        return removed;
    }

    /// <inheritdoc />
    public Task<int> GetBossRewardCountAsync(string accountId, string planId, string taskId, string resetId,
        CancellationToken ct = default)
        => _store.ReadBossRewardCountAsync(accountId, planId, taskId, resetId, ct);

    /// <inheritdoc />
    public async Task<int> IncrementBossRewardCountAsync(string accountId, string planId, string taskId, string resetId,
        CancellationToken ct = default)
    {
        var count = await _store.IncrementBossRewardCountAsync(accountId, planId, taskId, resetId, ct).ConfigureAwait(false);
        AccountProgressChanged?.Invoke(this, new PuloniaAccountProgressChangedEventArgs(accountId));
        return count;
    }

    /// <summary>本进程写入或清除后移除缓存项（写入失败时也移除，文件可能已部分变化），下次读取按文件重新建立。</summary>
    /// <param name="accountId">账户 ID</param>
    private void InvalidateCompletions(string accountId)
    {
        lock (_progressGate)
            _completionCache.Remove(accountId);
    }

    /// <summary>
    /// 检查这些账户是否仍被计划指定；计划指定的账户必须存在且填写 UID。有计划文件读不出时无法确认引用，同样拒绝。
    /// </summary>
    /// <param name="accounts">将被删除或清空 UID 的账户</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>拒绝原因；没有阻碍时为 null</returns>
    private async Task<string?> FindPlanBlockerAsync(IReadOnlyCollection<PuloniaGenshinAccountProfile> accounts, CancellationToken ct)
    {
        if (accounts.Count == 0)
            return null;
        var plans = await _store.ListPlansWithFailuresAsync(ct).ConfigureAwait(false);
        if (plans.Failures.Count > 0)
            return "有计划文件无法读取，暂时不能确认账户未被计划指定，请先修复或移走这些文件："
                   + string.Join("；", plans.Failures);
        foreach (var account in accounts)
        {
            var users = plans.Items.Where(plan => plan.AccountId == account.Id).Select(plan => "“" + plan.Name + "”").ToArray();
            if (users.Length > 0)
                return $"计划 {string.Join("、", users)} 指定了账户“{account.Name}”，请先把这些计划改为其他账户或“游戏里登录的账户”。";
        }
        return null;
    }
}
