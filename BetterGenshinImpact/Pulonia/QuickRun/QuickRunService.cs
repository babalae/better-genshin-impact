using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Script.Repositories;
using BetterGenshinImpact.GameTask.AutoBoss;
using BetterGenshinImpact.GameTask.AutoFight.Config;
using BetterGenshinImpact.GameTask.AutoTrackPath.Model;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Cultivation;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.Interface;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.Pulonia.QuickRun;

/// <summary>
/// 快速运行的业务入口：整理条目、读写用户的选择和运行前检查。提交由界面或接口经运行调度完成。
/// 读到的选择、队伍和完成记录属于同一个账号，之后的修改也写给它；页面使用的对象在 <see cref="RefreshStateAsync"/> 时才换到窗口的新账号。
/// </summary>
/// <param name="store">计划与设置存储。</param>
/// <param name="tasks">任务服务，提供可以运行的任务种类。</param>
/// <param name="accounts">账号服务，提供路线完成记录。</param>
/// <param name="resources">脚本仓库的资源索引。</param>
/// <param name="cultivation">养成资料。</param>
/// <param name="configs">配置服务，读取账号的地图追踪条件配置。</param>
/// <param name="fixedAccountId">固定使用的账号；为 null 时跟随窗口的当前账号。</param>
public sealed class QuickRunService(PuloniaTaskStore store, IPuloniaTaskService tasks, IPuloniaAccountService accounts,
    PuloniaTaskResourceCatalog resources, CultivationCatalog cultivation, IAccountConfigService configs, string? fixedAccountId = null)
{
    /// <summary>最近的运行；各账号共用，页面因此能说明从接口开始的运行。</summary>
    private QuickRunRecentRuns RecentRuns { get; init; } = new();

    /// <summary>已经读取的内容属于哪个账号；还没有读取时为 null。</summary>
    private string? _loadedAccountId;

    /// <summary>选择、队伍和完成记录属于哪个账号。窗口换账号后，重新读取之前仍是原来的账号。</summary>
    public string AccountId => fixedAccountId ?? _loadedAccountId ?? configs.CurrentAccountId;

    /// <summary>账号的路线完成记录。</summary>
    private PuloniaRouteCompletionIndex _completions = PuloniaRouteCompletionIndex.Empty;

    /// <summary>账号的服务器时区偏移。</summary>
    private int _serverUtcOffsetMinutes = PuloniaServerTime.GetUtcOffsetMinutes();

    /// <summary>条目索引；首次加载完成前为空。</summary>
    public QuickRunIndex Index { get; private set; } = new(new QuickRunIndexSource());

    /// <summary>用户的选择和使用记录；只读取，修改通过 <see cref="UpdateAsync"/>。</summary>
    public QuickRunSettings Settings { get; private set; } = new();

    /// <summary>战斗队伍目录。</summary>
    public PuloniaCombatTeamSettings Teams { get; private set; } = PuloniaCombatTeamSettings.CreateInitial();

    /// <summary>是否有按地图追踪条件换队的规则；有时采集队伍可以选择沿用它。</summary>
    public bool HasPartyConditions => configs.GetFor(AccountId).PathingConditionConfig.PartyConditions.Count > 0;

    /// <summary>按当前设置取队伍。</summary>
    public QuickRunTeamResolver TeamResolver => new(Settings.Teams, Teams, HasPartyConditions);

    /// <summary>为一个账号提供服务，不随窗口切换，也不影响页面正在显示的内容；供接口使用。</summary>
    /// <param name="id">账号 ID。</param>
    /// <returns>还没有读取选择和完成记录的服务。</returns>
    public QuickRunService ForAccount(string id)
        => new(store, tasks, accounts, resources, cultivation, configs, id) { Index = Index, RecentRuns = RecentRuns };

    /// <summary>读取账号的选择、战斗队伍和路线完成记录；每次进入页面、换账号或运行结束后调用。</summary>
    /// <param name="ct">取消令牌。</param>
    /// <exception cref="KeyNotFoundException">固定使用的账号不存在。</exception>
    public async Task RefreshStateAsync(CancellationToken ct = default)
    {
        // 1. 跟随窗口时，窗口的账号可能刚被删除，此时用第一个账号；指定了账号就不能换成别的
        var requestedId = fixedAccountId ?? configs.CurrentAccountId;
        var profiles = (await accounts.LoadAccountsAsync(ct).ConfigureAwait(false)).Accounts;
        var account = profiles.Find(item => item.Id == requestedId)
            ?? (fixedAccountId is null ? profiles[0] : throw new KeyNotFoundException("没有这个账号。"));
        var settings = await store.LoadQuickRunAsync(ct, account.Id).ConfigureAwait(false);
        var teams = await store.LoadCombatTeamsAsync(ct, account.Id).ConfigureAwait(false);
        var completions = await accounts.GetRouteCompletionIndexAsync(account.Id, ct).ConfigureAwait(false);

        // 2. 读取期间窗口又换了账号时放弃，换账号会再读取一次，不能用旧账号的内容盖住它
        if (fixedAccountId is null && configs.CurrentAccountId != requestedId) return;
        (_loadedAccountId, Settings, Teams, _completions) = (account.Id, settings, teams, completions);
        _serverUtcOffsetMinutes = PuloniaServerTime.GetUtcOffsetMinutes(account.ServerTimeZone);
    }

    /// <summary>重新建立条目索引：读取脚本仓库索引，并尝试更新养成资料。耗时，在后台执行。</summary>
    /// <param name="updateCultivation">是否联网更新养成资料；首次显示时先用内置资料，避免等待网络。</param>
    /// <param name="ct">取消令牌。</param>
    public async Task RefreshIndexAsync(bool updateCultivation, CancellationToken ct = default)
    {
        var data = updateCultivation ? await cultivation.LoadAsync(ct).ConfigureAwait(false) : cultivation.Current;
        var definitions = tasks.Definitions.ToDictionary(item => item.TaskType, StringComparer.Ordinal);
        var routes = await resources.GetIndexAsync(definitions["pathing"], ct: ct).ConfigureAwait(false);
        var scripts = await resources.GetIndexAsync(definitions["javascript"], ct: ct).ConfigureAwait(false);
        Index = await Task.Run(() => new QuickRunIndex(new QuickRunIndexSource
        {
            Cultivation = data,
            Routes = routes.Resources,
            Scripts = scripts.Resources,
            ArtifactDomains = MapLazyAssets.Get().DomainPositionMap.Values.Where(item => item.Type == "BlessDomain")
                .Select(item => (item.Name!, (IReadOnlyList<string>)item.Rewards)).ToArray(),
            Regions = GetRegions(),
            SupportedBosses = AutoBossRouteCatalog.SupportedBossNames,
            CharacterAliases = DefaultAutoFightConfig.CombatAvatarMap.ToDictionary(item => item.Key,
                item => (IReadOnlyList<string>)item.Value.Alias, StringComparer.Ordinal),
            // 秘境、首领和地脉花已经按材料列出，其余独立任务搜到后跳转到独立任务页
            SoloTasks = tasks.Definitions.Where(item => item.IsSoloTask).ToArray()
        }), ct).ConfigureAwait(false);
    }

    /// <summary>秘境、周本材料和首领所在的地区。</summary>
    private static Dictionary<string, string> GetRegions()
    {
        var regions = new Dictionary<string, string>(StringComparer.Ordinal);
        // 征讨领域不在 DomainPositionMap 中，从全部传送点里读取
        foreach (var domain in MapLazyAssets.Get().ScenesDic.Values.SelectMany(scene => scene.Points)
                     .Where(item => item is { Name: not null, Country: not null } && item.Type?.EndsWith("Domain", StringComparison.Ordinal) == true))
            foreach (var name in domain.Type == "TrounceDomain" ? domain.Rewards.Prepend(domain.Name!) : [domain.Name!])
                regions.TryAdd(name, domain.Country!);
        foreach (var (country, bosses) in AutoBossRouteCatalog.CountryToBosses)
            foreach (var boss in bosses) regions.TryAdd(boss, country);
        return regions;
    }

    /// <summary>修改并保存用户的选择。</summary>
    /// <param name="update">修改方法。</param>
    /// <param name="ownerId">写给哪个账号；为 null 时为已经读取的账号。修改之前需要等待（例如等用户填完设置）时，用等待之前的账号。</param>
    /// <param name="ct">取消令牌。</param>
    public async Task UpdateAsync(Action<QuickRunSettings> update, string? ownerId = null, CancellationToken ct = default)
    {
        ownerId ??= AccountId;
        var settings = await store.UpdateQuickRunAsync(update, ct, ownerId).ConfigureAwait(false);
        if (ownerId == AccountId) Settings = settings;
    }

    /// <summary>条目的设置；没有设置过时返回默认值。</summary>
    /// <param name="item">条目。</param>
    /// <returns>设置，只读取。</returns>
    public QuickRunEntry GetEntry(QuickRunItem item) => Settings.Entries.GetValueOrDefault(item.Key) ?? new QuickRunEntry();

    /// <summary>条目将使用的路线方案。</summary>
    /// <param name="item">条目。</param>
    /// <returns>路线方案；不是路线或没有路线时为 null。</returns>
    public QuickRunRouteOption? GetRouteOption(QuickRunItem item)
        => QuickRunRouteSelector.Select(item, GetEntry(item).RouteOption, TeamResolver);

    /// <summary>条目现在的状态。</summary>
    /// <param name="item">条目。</param>
    /// <returns>状态。</returns>
    public QuickRunStatus GetStatus(QuickRunItem item)
    {
        var entry = GetEntry(item);
        return QuickRunStatusEvaluator.Evaluate(item, GetRouteOption(item), entry.IgnoresCooldown, Index, CreateStatusContext());
    }

    /// <summary>地脉花条目去哪个国家找：用户选过的，或者自动地脉花的默认国家。</summary>
    /// <param name="item">地脉花条目。</param>
    /// <returns>国家名称。</returns>
    public string GetLeyLineCountry(QuickRunItem item) => GetEntry(item).Parameters?.Value<string?>("country")
        ?? tasks.Definitions.FirstOrDefault(definition => definition.TaskType == QuickRunPlanBuilder.LeyLineTaskType)?.DefaultParameters.Value<string?>("country") ?? "";

    /// <summary>说明条目会用哪支队伍；路线按仓库标签预估，准确结果在运行前检查时得到。</summary>
    /// <param name="item">条目。</param>
    /// <returns>队伍说明，例如“采集队”“还没选队伍”；不使用队伍的条目返回 null。</returns>
    public string? DescribeTeam(QuickRunItem item)
    {
        var entry = GetEntry(item);
        var resolver = TeamResolver;
        if (item.IsRoute)
        {
            if (GetRouteOption(item) is not { } option) return null;
            var resolution = resolver.ResolveRoute(entry.Team, option.Needs);
            return resolution.Choice is { } choice ? resolver.Describe(choice)
                : resolution.Gap == QuickRunTeamGap.Characters ? "需要" + resolution.MissingCharacters.DescribeCharacters()
                : "还没选队伍";
        }

        if (!item.IsCombat || !item.IsSupported) return null;
        if (entry.Parameters?["combat"] is JObject combat)
            return combat.Value<string?>(PuloniaCombatTeamResolver.TeamIdField) is { } teamId
                ? Teams.Find(teamId) is { } team ? QuickRunTeamResolver.Describe(team) : "战斗队伍已不存在"
                : "单独设置";
        return resolver.ResolveCombat(false).Choice is { } shared ? resolver.Describe(shared) : "还没选队伍";
    }

    /// <summary>
    /// 运行前检查：读取路线文件确认需要哪些角色，按用途取队伍，齐全时生成临时计划。不提交，不修改设置。
    /// </summary>
    /// <param name="item">条目。</param>
    /// <param name="options">这一次的临时选择。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>检查结果。</returns>
    /// <exception cref="InvalidOperationException">没有可以运行的内容，消息可直接展示。</exception>
    public async Task<QuickRunPreparation> PrepareAsync(QuickRunItem item, QuickRunOptions options, CancellationToken ct = default)
    {
        var (owner, entry) = (AccountId, GetEntry(item));
        if (item.IsRoute) return await PrepareRouteAsync(item, entry, options, ct).ConfigureAwait(false);

        // 脚本在自己的设置里决定队伍，不参与按用途取队伍
        if (item.Kind != QuickRunItemKind.Script)
        {
            var resolution = TeamResolver.ResolveCombat(entry.Parameters?["combat"] is JObject);
            if (resolution.Choice is null) return new QuickRunPreparation(owner, item, null, resolution.Gap);
        }

        return new QuickRunPreparation(owner, item, QuickRunPlanBuilder.Build(item, entry, null));
    }

    /// <summary>记入账号的最近运行，提交后调用。</summary>
    /// <param name="preparation">提交时使用的检查结果。</param>
    /// <param name="runId">运行 ID。</param>
    /// <param name="ct">取消令牌。</param>
    public Task RecordStartedAsync(QuickRunPreparation preparation, string runId, CancellationToken ct = default)
    {
        var item = preparation.Item;
        RecentRuns.Get(runId).Item = item;
        return UpdateAsync(settings =>
        {
            var entry = settings.GetOrAddEntry(item.Key);
            entry.Name = item.Name;
            entry.LastRunAt = DateTimeOffset.Now;
        }, preparation.AccountId, ct);
    }

    /// <summary>从全部运行中取出没有结束的快速运行，正在执行的在前，排队的按提交顺序排列。</summary>
    /// <param name="runs">全部运行。</param>
    /// <returns>运行。</returns>
    public static IReadOnlyList<PuloniaTaskRunView> FindActiveRuns(IEnumerable<PuloniaTaskRunView> runs)
        => runs.Where(run => run.PlanId == PuloniaId.QuickRunPlanId && PuloniaTaskRunClassifier.IsActive(run.Status))
            .OrderBy(run => run.Status == PuloniaTaskRunStatus.Queued).ThenBy(run => run.SubmittedAt).ToArray();

    /// <summary>整理一次运行的进度或结果；快照固定不变，只在第一次解析。</summary>
    /// <param name="run">运行。</param>
    /// <returns>运行说明。</returns>
    public QuickRunRunSummary Summarize(PuloniaTaskRunView run)
    {
        // 还没有开始的运行没有快照，按提交时的记录找到条目
        var recent = RecentRuns.Get(run.RunId);
        var snapshot = recent.Snapshot ??= PuloniaTaskJson.FindSnapshot(run);
        var taskId = snapshot?.RootTask.Children.FirstOrDefault()?.SourceTaskId;
        return QuickRunRunSummary.Create(run, snapshot, taskId is null ? recent.Item : Index.FindByTaskId(taskId));
    }

    /// <summary>检查路线：只看这次真正会跑的路线，没刷新而会被跳过的不要求角色。</summary>
    private async Task<QuickRunPreparation> PrepareRouteAsync(QuickRunItem item, QuickRunEntry entry, QuickRunOptions options,
        CancellationToken ct)
    {
        // 账号的内容在等待之前取好，检查期间换账号不会混用两个账号的
        var (owner, teams, context) = (AccountId, TeamResolver, CreateStatusContext());

        // 1. 路线方案和准确的角色要求；都是本机文件，不联网
        var option = GetRouteOption(item) ?? throw new InvalidOperationException($"仓库里没有“{item.Name}”的路线。");
        var ignoresCooldown = options.IgnoresCooldown || entry.IgnoresCooldown;
        IReadOnlyList<QuickRunRoute> routes;
        using (var snapshot = await resources.Repositories.OpenCurrentAsync(option.Directory.RepositoryId, ct).ConfigureAwait(false))
            routes = await Task.Run(() => QuickRunRouteSelector.ReadNeeds(snapshot, option.Routes), ct).ConfigureAwait(false);

        // 2. 用户选择跳过需要特定角色的路线
        if (options.SkipsCharacterRoutes)
        {
            routes = routes.Where(route => route.Needs.GetCharacters().Count == 0).ToArray();
            if (routes.Count == 0) throw new InvalidOperationException("这套方案的每条路线都需要特定角色，请换一套方案或选择队伍。");
        }

        // 3. 会因没刷新而跳过的路线不参与角色要求
        var skipped = ignoresCooldown ? [] : QuickRunStatusEvaluator.GetRouteStatuses(option, context)
            .Where(route => route.Status.IsSkipped).Select(route => route.Route.Resource.RelativePath).ToHashSet(StringComparer.Ordinal);
        var pending = routes.Where(route => !skipped.Contains(route.Resource.RelativePath)).ToArray();
        if (pending.Length == 0) throw new InvalidOperationException("路线都还没有刷新。");

        // 4. 取队伍
        var resolution = teams.ResolveRoute(entry.Team, pending.Aggregate(QuickRunNeeds.None, (needs, route) => needs | route.Needs));
        if (resolution.Choice is not { } team)
            return new QuickRunPreparation(owner, item, null, resolution.Gap, resolution.MissingCharacters,
                pending.Count(route => (route.Needs & resolution.MissingCharacters) != 0), pending.Length);
        return new QuickRunPreparation(owner, item, QuickRunPlanBuilder.Build(item, entry,
            new QuickRunRoutePlan(option, team, ignoresCooldown, options.SkipsCharacterRoutes ? routes : null)), TotalRoutes: pending.Length);
    }

    /// <summary>取得计算状态所需的当前情况。</summary>
    private QuickRunStatusContext CreateStatusContext()
    {
        var now = DateTimeOffset.UtcNow;
        return new QuickRunStatusContext(now.ToOffset(PuloniaServerTime.GetUtcOffset()), now, _serverUtcOffsetMinutes, _completions);
    }
}
