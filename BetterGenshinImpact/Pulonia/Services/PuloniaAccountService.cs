using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Service.Interface;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BetterGenshinImpact.Pulonia.Services;

/// <summary>
/// 账号应用服务：读写账号目录与账号进度，按 UID 登记账号，删除账号前检查计划引用与占用，并发布变化通知。
/// 所有持久化都委托给 <see cref="PuloniaTaskStore"/>，不直接访问文件；完成记录按文件修改标记缓存。
/// 按账号保存的数据（路线 CD、首领领奖、库存）都在账号目录内，修改 UID 时不变，删除账号时由存储层一并删除。
/// </summary>
public sealed class PuloniaAccountService : IPuloniaAccountService
{
    /// <summary>账号目录、账号进度与计划的存储入口。</summary>
    private readonly PuloniaTaskStore _store;

    /// <summary>各账号的设置，随账号新增、删除而变化；单元测试不需要设置时为空。</summary>
    private readonly IAccountConfigService? _configs;

    /// <summary>记录账号登记等信息。</summary>
    private readonly ILogger<PuloniaAccountService> _logger;

    /// <summary>保护 <see cref="_completionCache"/>；只做字典读写，不在锁内等待文件。</summary>
    private readonly object _progressGate = new();

    /// <summary>
    /// 账号 ID → 最近一次读取的完成记录及读取前的文件修改标记；标记不变时直接复用，本进程写入后移除对应项。
    /// </summary>
    private readonly Dictionary<string, (PuloniaFileStamp? Stamp, PuloniaRouteCompletionIndex Index)> _completionCache =
        new(StringComparer.Ordinal);

    /// <summary>
    /// 用户撤销过登记的 UID，本次启动期间不再自动新建账号。
    /// </summary>
    private readonly ConcurrentDictionary<string, bool> _dismissedUids = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public event EventHandler<PuloniaAccountProgressChangedEventArgs>? AccountProgressChanged;

    /// <inheritdoc />
    public string CurrentInstanceKey { get; }

    /// <inheritdoc />
    public event EventHandler? AccountsChanged;

    /// <summary>
    /// 建立账号服务。
    /// </summary>
    /// <param name="store">Pulonia 存储</param>
    /// <param name="instanceKeyProvider">当前进程的实例键</param>
    /// <param name="logger">日志；为空时不记录</param>
    /// <param name="configs">各账号的设置；为空时不同步</param>
    public PuloniaAccountService(PuloniaTaskStore store, IPuloniaInstanceKeyProvider instanceKeyProvider,
        ILogger<PuloniaAccountService>? logger = null, IAccountConfigService? configs = null)
    {
        _store = store;
        _configs = configs;
        CurrentInstanceKey = instanceKeyProvider.CurrentInstanceKey;
        _logger = logger ?? NullLogger<PuloniaAccountService>.Instance;
        if (configs is not null)
            configs.CurrentAccountChanged += () => CurrentAccountChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public string? CurrentAccountId => _store.CurrentAccountId;

    /// <inheritdoc />
    public event EventHandler? CurrentAccountChanged;

    /// <inheritdoc />
    public void SelectAccount(string accountId)
    {
        if (_configs is null)
            _store.CurrentAccountId = accountId;
        else
            _configs.SelectAccount(accountId);
    }

    /// <inheritdoc />
    public async Task CopyAccountAsync(string sourceId, string targetId, bool includeSettings, bool includeCombatTeams,
        CancellationToken ct = default)
    {
        if (_store.GetAccountOccupant(targetId) is not null)
            throw new InvalidOperationException("这个账号正在运行任务，请等任务结束后再复制。");
        // 队伍先复制：设置复制完成后会通知各页面重新读取，那时队伍已经是新的
        if (includeCombatTeams)
            await _store.CopyCombatTeamsAsync(sourceId, targetId, overwrite: true, ct).ConfigureAwait(false);
        if (includeSettings)
            _configs?.CopyAccount(sourceId, targetId);
        else if (targetId == CurrentAccountId)
            CurrentAccountChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public Task<PuloniaGenshinAccountSettings> LoadAccountsAsync(CancellationToken ct = default)
        => _store.LoadAccountSettingsAsync(ct);

    /// <inheritdoc />
    public async Task<PuloniaGenshinAccountSaveResult> SaveAccountsAsync(PuloniaGenshinAccountSettings settings,
        IReadOnlyDictionary<string, (string UserName, string Password)> credentials, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        // 1. 找出本次删除的账号
        var previous = await _store.LoadAccountSettingsAsync(ct).ConfigureAwait(false);
        // 重复或缺失的账号由存储层统一报错，这里只按 ID 收集，不因格式问题提前抛出其他异常。
        var next = new Dictionary<string, PuloniaGenshinAccountProfile>(StringComparer.Ordinal);
        foreach (var account in settings.Accounts ?? [])
            if (account?.Id is { } id) next.TryAdd(id, account);
        var removed = previous.Accounts.Where(account => !next.ContainsKey(account.Id)).ToArray();
        // 2. 正在运行的账号不能删除
        if (FindOccupancyBlocker(removed) is { } occupancyBlocker)
            throw new InvalidOperationException(occupancyBlocker);
        // 3. 委托存储层校验目录结构、检查修订并按“先存目录、后写凭据”保存，被删除账号的数据目录随后删除
        var result = await _store.SaveAccountSettingsAsync(settings, credentials, ct).ConfigureAwait(false);
        await SyncAccountDataAsync(result.Settings, removed, ct).ConfigureAwait(false);
        if (removed.Length > 0)
            await RemoveFromTriggersAsync(removed.Select(account => account.Id).ToHashSet(StringComparer.Ordinal), ct).ConfigureAwait(false);
        AccountsChanged?.Invoke(this, EventArgs.Empty);
        return result;
    }

    /// <inheritdoc />
    public async Task SetServerTimeZoneAsync(string accountId, PuloniaTaskServerTimeZone serverTimeZone,
        CancellationToken ct = default)
    {
        var settings = await _store.LoadAccountSettingsAsync(ct).ConfigureAwait(false);
        var account = settings.Accounts.FirstOrDefault(item => item.Id == accountId)
                      ?? throw new InvalidOperationException("账号不存在，可能已被删除。");
        if (account.ServerTimeZone == serverTimeZone)
            return;
        account.ServerTimeZone = serverTimeZone;
        await SaveAccountsAsync(settings, new Dictionary<string, (string UserName, string Password)>(), ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task SetPlaceAsync(string accountId, GamePlace place, CancellationToken ct = default)
    {
        var settings = await _store.LoadAccountSettingsAsync(ct).ConfigureAwait(false);
        var account = settings.Accounts.FirstOrDefault(item => item.Id == accountId)
                      ?? throw new InvalidOperationException("账号不存在，可能已被删除。");
        if (account.Place == place)
            return;
        account.Place = place;
        await SaveAccountsAsync(settings, new Dictionary<string, (string UserName, string Password)>(), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 账号保存后同步各账号的设置和战斗队伍：更新服务器时区，新账号复制当前账号的设置和队伍，删除的账号不再保存设置。
    /// 删除的是当前账号时改用第一个账号。
    /// </summary>
    /// <param name="settings">保存后的账号目录</param>
    /// <param name="removed">本次删除的账号</param>
    /// <param name="ct">取消令牌</param>
    private async Task SyncAccountDataAsync(PuloniaGenshinAccountSettings settings,
        IReadOnlyCollection<PuloniaGenshinAccountProfile> removed, CancellationToken ct)
    {
        if (_configs is null)
            return;
        // 当前账号可能就是被删除的那个，此时没有可以复制的来源，新账号使用默认队伍
        var templateId = settings.Accounts.Find(account => account.Id == _configs.CurrentAccountId)?.Id;
        foreach (var account in settings.Accounts)
        {
            _configs.SetServerTimeZone(account.Id, TimeSpan.FromMinutes(PuloniaServerTime.GetUtcOffsetMinutes(account.ServerTimeZone)));
            _configs.EnsureAccount(account.Id);
            if (templateId is not null && account.Id != templateId)
                await _store.CopyCombatTeamsAsync(templateId, account.Id, overwrite: false, ct).ConfigureAwait(false);
        }
        foreach (var account in removed)
            _configs.ForgetAccount(account.Id);
        if (settings.Accounts.All(account => account.Id != _configs.CurrentAccountId))
            _configs.SelectAccount(settings.Accounts[0].Id);
    }

    /// <inheritdoc />
    public async Task<string?> CheckAccountRemovalAsync(string accountId, CancellationToken ct = default)
    {
        var accounts = await _store.LoadAccountSettingsAsync(ct).ConfigureAwait(false);
        if (accounts.Accounts.SingleOrDefault(account => account.Id == accountId) is not { } target)
            return null;
        return FindOccupancyBlocker([target]);
    }

    /// <inheritdoc />
    public IDisposable? TryAcquireAccountOccupancy(string accountId, string? runId, out PuloniaLockOwner? occupant)
    {
        var occupancy = _store.TryAcquireAccountOccupancy(accountId, new PuloniaLockOwner
        {
            InstanceKey = CurrentInstanceKey, RunId = runId, ProcessId = Environment.ProcessId, StartedAt = DateTimeOffset.UtcNow
        }, out occupant);
        // “管理账号”窗口的测试切换不执行任务，不需要换用设置
        return occupancy is null || runId is null || _configs is null
            ? occupancy
            : new RunOccupancy(_configs.UseForRun(accountId), occupancy);
    }

    /// <summary>一次运行对账号的占用，释放时先结束对设置的使用，再让出账号。</summary>
    /// <param name="settings">对该账号设置的使用</param>
    /// <param name="occupancy">账号占用</param>
    private sealed class RunOccupancy(IDisposable settings, IDisposable occupancy) : IDisposable
    {
        /// <inheritdoc />
        public void Dispose()
        {
            settings.Dispose();
            occupancy.Dispose();
        }
    }

    /// <inheritdoc />
    public PuloniaLockOwner? GetAccountOccupant(string accountId) => _store.GetAccountOccupant(accountId);

    /// <inheritdoc />
    public async Task<IReadOnlyList<PuloniaAccountPlanUsage>> ListPlansTriggeredForAccountAsync(string accountId,
        CancellationToken ct = default)
    {
        var plans = await _store.ListPlansWithFailuresAsync(ct).ConfigureAwait(false);
        return plans.Items.Where(plan => plan.Triggers.Any(trigger => trigger.Accounts.Contains(accountId)))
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
    /// 要删除的账号正被运行（或测试切换）占用时拒绝：删除会同时删除它的进度目录，正在运行的运行还要写入完成记录。
    /// </summary>
    /// <param name="accounts">将被删除的账号</param>
    /// <returns>拒绝原因；没有阻碍时为 null</returns>
    private string? FindOccupancyBlocker(IReadOnlyCollection<PuloniaGenshinAccountProfile> accounts)
    {
        foreach (var account in accounts)
        {
            if (_store.GetAccountOccupant(account.Id) is { } occupant)
                return $"账号“{account.Name}”正在{DescribeOccupant(occupant)}运行，请等它结束后再删除。";
        }
        return null;
    }

    /// <summary>
    /// 占用者的说明，例如“网页版云原神（运行 run_…）”；文件内容读不出时为“另一处”。
    /// </summary>
    /// <param name="occupant">占用者</param>
    internal static string DescribeOccupant(PuloniaLockOwner occupant)
    {
        if (string.IsNullOrEmpty(occupant.InstanceKey))
            return "另一处";
        var instance = PuloniaInstanceKey.Describe(occupant.InstanceKey);
        return occupant.RunId is { } runId ? $"{instance}（运行 {runId}）" : instance;
    }

    /// <inheritdoc />
    public event EventHandler<PuloniaGenshinAccountProfile>? AccountDiscovered;

    /// <inheritdoc />
    public async Task<PuloniaGenshinAccountProfile?> GetOrAddAccountByUidAsync(string uid, CancellationToken ct = default)
    {
        var (account, isChanged, isNew) = await _store.GetOrAddAccountByUidAsync(uid, !_dismissedUids.ContainsKey(uid), ct).ConfigureAwait(false);
        if (account is not null && isChanged)
        {
            _logger.LogInformation("已把游戏里登录的账号（UID 尾号 {Tail}）登记为“{Name}”，可以在“管理账号”窗口修改名称", uid[^4..], account.Name);
            await SyncAccountDataAsync(await _store.LoadAccountSettingsAsync(ct).ConfigureAwait(false), [], ct).ConfigureAwait(false);
            if (isNew)
                AccountDiscovered?.Invoke(this, account);
            AccountsChanged?.Invoke(this, EventArgs.Empty);
        }
        return account;
    }

    /// <inheritdoc />
    public async Task DismissDiscoveredAccountAsync(string accountId, CancellationToken ct = default)
    {
        var settings = await _store.LoadAccountSettingsAsync(ct).ConfigureAwait(false);
        if (settings.Accounts.Find(account => account.Id == accountId) is not { } account)
            return;
        settings.Accounts.Remove(account);
        if (account.Uid is { } uid)
            _dismissedUids.TryAdd(uid, true);
        try
        {
            await SaveAccountsAsync(settings, new Dictionary<string, (string UserName, string Password)>(), ct).ConfigureAwait(false);
        }
        catch
        {
            _dismissedUids.TryRemove(account.Uid ?? "", out _);
            throw;
        }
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
    /// <param name="accountId">账号 ID</param>
    private void InvalidateCompletions(string accountId)
    {
        lock (_progressGate)
            _completionCache.Remove(accountId);
    }

    /// <summary>
    /// 从各计划的触发器中去掉已删除的账号；没有剩下账号的触发器停用，避免改为其他账号运行。
    /// 单个计划保存失败只记录：触发时会再次跳过不存在的账号。
    /// </summary>
    /// <param name="removedIds">已删除的账号 ID</param>
    /// <param name="ct">取消令牌</param>
    private async Task RemoveFromTriggersAsync(IReadOnlySet<string> removedIds, CancellationToken ct)
    {
        var plans = await _store.ListPlansWithFailuresAsync(ct).ConfigureAwait(false);
        foreach (var plan in plans.Items)
        {
            var affected = plan.Triggers.Where(trigger => trigger.Accounts.Any(removedIds.Contains)).ToArray();
            if (affected.Length == 0)
                continue;
            foreach (var trigger in affected)
            {
                trigger.Accounts.RemoveAll(removedIds.Contains);
                trigger.Enabled &= trigger.Accounts.Count > 0;
            }
            try
            {
                await _store.SavePlanAsync(plan, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "从计划“{Name}”的触发器中去掉已删除的账号失败", plan.Name);
            }
        }
    }
}
