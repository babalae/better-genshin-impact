using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Script.Repositories;
using BetterGenshinImpact.GameTask.AutoBoss;
using BetterGenshinImpact.GameTask.AutoFight.Config;
using BetterGenshinImpact.GameTask.AutoTrackPath.Model;
using BetterGenshinImpact.GameTask.Common.Combat;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Cultivation;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.Pulonia.QuickRun;

/// <summary>
/// 快速运行的业务入口：整理条目、读写用户的选择、运行前检查并提交。界面只负责显示和询问。
/// </summary>
/// <param name="store">计划与设置存储。</param>
/// <param name="tasks">任务服务，负责排队与执行。</param>
/// <param name="accounts">账户服务，提供路线完成记录。</param>
/// <param name="resources">脚本仓库的资源索引。</param>
/// <param name="cultivation">养成资料。</param>
/// <param name="config">全局配置，读取地图追踪的条件配置。</param>
public sealed class QuickRunService(PuloniaTaskStore store, IPuloniaTaskService tasks, IPuloniaAccountService accounts,
    PuloniaTaskResourceCatalog resources, CultivationCatalog cultivation, AllConfig config)
{
    /// <summary>设置方案中的路线 CD，以方案 ID 索引；没有设置的方案不在其中。</summary>
    private IReadOnlyDictionary<string, JToken> _profileCooldowns = new Dictionary<string, JToken>();

    /// <summary>本次启动后显示过的运行快照，以运行 ID 索引。</summary>
    private readonly ConcurrentDictionary<string, PuloniaTaskSnapshot> _snapshots = new(StringComparer.Ordinal);

    /// <summary>所显示账户的路线完成记录。</summary>
    private PuloniaRouteCompletionIndex _completions = PuloniaRouteCompletionIndex.Empty;

    /// <summary>所显示账户的服务器时区偏移。</summary>
    private int _serverUtcOffsetMinutes = PuloniaServerTime.GetUtcOffsetMinutes();

    /// <summary>条目索引；首次加载完成前为空。</summary>
    public QuickRunIndex Index { get; private set; } = new(new QuickRunIndexSource());

    /// <summary>条目索引是否已经建立；首次进入快速运行页或外部访问前为 false。</summary>
    public bool IsIndexReady { get; private set; }

    /// <summary>等待并建立索引的串行锁，避免页面和外部访问同时触发重复加载。</summary>
    private readonly SemaphoreSlim _readyGate = new(1, 1);

    /// <summary>用户的选择和使用记录；只读取，修改通过 <see cref="UpdateAsync"/>。</summary>
    public QuickRunSettings Settings { get; private set; } = new();

    /// <summary>战斗队伍目录。</summary>
    public PuloniaCombatTeamSettings Teams { get; private set; } = PuloniaCombatTeamSettings.CreateInitial();

    /// <summary>是否有按地图追踪条件换队的规则；有时采集队伍可以选择沿用它。</summary>
    public bool HasPartyConditions => config.PathingConditionConfig.PartyConditions.Count > 0;

    /// <summary>设置方案，供单项设置选择。</summary>
    public IReadOnlyList<PuloniaSettingsProfile> Profiles { get; private set; } = [];

    /// <summary>路线刷新时间按哪个账户显示；只有一个账户时为 null，不需要说明。</summary>
    public string? AccountName { get; private set; }

    /// <summary>按当前设置取队伍。</summary>
    public QuickRunTeamResolver TeamResolver => new(Settings.Teams, Teams, HasPartyConditions);

    /// <summary>同步单个远程仓库的方法；默认通过仓库管理服务拉取，测试可以替换为不访问网络的实现。</summary>
    internal Func<ScriptRepositoryRegistration, CancellationToken, Task<bool>> UpdateRepositoryAsync { get; set; } =
        (repository, ct) => new PuloniaRepositoryManagementService(resources.Repositories).UpdateAsync(repository.Id, null, ct);

    /// <summary>
    /// 同步全部启用的远程仓库，并重建条目索引；单个仓库失败时继续同步其他仓库，在结果中列出原因。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>同步结果。</returns>
    public async Task<QuickRunRepositorySyncResult> SyncRepositoriesAsync(CancellationToken ct = default)
    {
        // 1. 逐个同步启用的远程仓库；本地引用和已移除的仓库不能同步
        var repositories = await resources.Repositories.GetRepositoriesAsync(ct).ConfigureAwait(false);
        var remotes = repositories.Where(repository => repository.IsEnabled && repository.IsRemote).ToArray();
        var updated = 0;
        var failures = new List<QuickRunRepositorySyncFailure>();
        foreach (var repository in remotes)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (await UpdateRepositoryAsync(repository, ct).ConfigureAwait(false)) updated++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failures.Add(new QuickRunRepositorySyncFailure(repository.Id, repository.Name, ex.Message));
            }
        }

        // 2. 重建索引，让搜索结果和后续运行使用同步后的仓库内容
        await RefreshIndexAsync(updateCultivation: false, ct).ConfigureAwait(false);
        return new QuickRunRepositorySyncResult(remotes.Length, updated, failures, Index.HasRepository);
    }

    /// <summary>读取用户的选择、战斗队伍、设置方案和所显示账户的路线完成记录；每次进入页面或运行结束后调用。</summary>
    /// <param name="ct">取消令牌。</param>
    public async Task RefreshStateAsync(CancellationToken ct = default)
    {
        Settings = await store.LoadQuickRunAsync(ct).ConfigureAwait(false);
        Teams = await store.LoadCombatTeamsAsync(ct).ConfigureAwait(false);
        Profiles = (await store.ListProfilesAsync(ct).ConfigureAwait(false)).Items;
        _profileCooldowns = Profiles.Where(profile => profile.Settings[PuloniaSettingCatalog.RouteCooldownKey] is not null)
            .ToDictionary(profile => profile.Id, profile => profile.Settings[PuloniaSettingCatalog.RouteCooldownKey]!, StringComparer.Ordinal);

        // 实际账户由运行时游戏画面的 UID 决定；运行前按最近一次使用的账户显示，与运行预览相同，没有运行过时取第一个
        var accountSettings = await accounts.LoadAccountsAsync(ct).ConfigureAwait(false);
        var latestId = await tasks.GetLatestRunAccountIdAsync(ct).ConfigureAwait(false);
        var account = accountSettings.Accounts.FirstOrDefault(item => item.Id == latestId)
                      ?? accountSettings.Accounts.FirstOrDefault();
        AccountName = accountSettings.Accounts.Count > 1 ? account?.Name : null;
        _completions = account is null
            ? PuloniaRouteCompletionIndex.Empty
            : await accounts.GetRouteCompletionIndexAsync(account.Id, ct).ConfigureAwait(false);
        _serverUtcOffsetMinutes = account is null
            ? PuloniaServerTime.GetUtcOffsetMinutes()
            : PuloniaServerTime.GetUtcOffsetMinutes(account.ServerTimeZone);
    }

    /// <summary>重新建立条目索引：读取脚本仓库索引，并尝试更新养成资料。耗时，在后台执行。</summary>
    /// <param name="updateCultivation">是否联网更新养成资料；首次显示时先用内置资料，避免等待网络。</param>
    /// <param name="ct">取消令牌。</param>
    public async Task RefreshIndexAsync(bool updateCultivation, CancellationToken ct = default)
    {
        // 页面和外部访问共用同一把锁，避免并发重建索引时后写覆盖
        await _readyGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await RefreshIndexCoreAsync(updateCultivation, ct).ConfigureAwait(false);
        }
        finally
        {
            _readyGate.Release();
        }
    }

    /// <summary>重建索引的实际逻辑；调用方需已持有 <see cref="_readyGate"/>。</summary>
    /// <param name="updateCultivation">是否联网更新养成资料。</param>
    /// <param name="ct">取消令牌。</param>
    private async Task RefreshIndexCoreAsync(bool updateCultivation, CancellationToken ct)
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
            SupportedBosses = AutoBossRouteCatalog.SupportedBossNames,
            CharacterAliases = DefaultAutoFightConfig.CombatAvatarMap.ToDictionary(item => item.Key,
                item => (IReadOnlyList<string>)item.Value.Alias, StringComparer.Ordinal),
            // 秘境和首领已经按材料列出，其余独立任务搜到后跳转到独立任务页
            SoloTasks = tasks.Definitions.Where(item => item.IsSoloTask).ToArray()
        }), ct).ConfigureAwait(false);
        IsIndexReady = true;
    }

    /// <summary>
    /// 外部访问入口使用：每次读取最新设置与路线完成记录，索引尚未建立时按首次进入快速运行页的方式建立一次。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    public async Task EnsureReadyAsync(CancellationToken ct = default)
    {
        await _readyGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await RefreshStateAsync(ct).ConfigureAwait(false);
            if (!IsIndexReady) await RefreshIndexCoreAsync(updateCultivation: false, ct).ConfigureAwait(false);
        }
        finally
        {
            _readyGate.Release();
        }
    }

    /// <summary>
    /// 外部访问入口使用：只保证索引已建立，不重读设置和路线完成记录；供查询进度、停止等不依赖这些状态的操作使用，避免高频轮询反复读盘。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    public async Task EnsureIndexAsync(CancellationToken ct = default)
    {
        await _readyGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!IsIndexReady) await RefreshIndexCoreAsync(updateCultivation: false, ct).ConfigureAwait(false);
        }
        finally
        {
            _readyGate.Release();
        }
    }

    /// <summary>修改并保存用户的选择。</summary>
    /// <param name="update">修改方法。</param>
    /// <param name="ct">取消令牌。</param>
    public async Task UpdateAsync(Action<QuickRunSettings> update, CancellationToken ct = default)
        => Settings = await store.UpdateQuickRunAsync(update, ct).ConfigureAwait(false);

    /// <summary>
    /// 检查游戏内队伍名并取对应的战斗队伍，必要时登记新队伍并保存目录；供外部访问填写队伍名时使用。
    /// </summary>
    /// <param name="partyName">游戏内队伍名。</param>
    /// <param name="isCombat">是否为“打秘境和首领”，新增队伍时沿用默认队伍的策略和打法。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>使用该战斗队伍的选择。</returns>
    /// <exception cref="InvalidOperationException">队伍名不合法或目录保存失败。</exception>
    public async Task<QuickRunTeamChoice> GetOrAddPartyChoiceAsync(string partyName, bool isCombat, CancellationToken ct = default)
    {
        if (QuickRunTeamEditor.Validate(partyName) is { } error) throw new InvalidOperationException(error);
        // 以磁盘上的最新目录为底，避免覆盖其他窗口的修改
        var teams = await store.LoadCombatTeamsAsync(ct).ConfigureAwait(false);
        var count = teams.Teams.Count;
        var team = QuickRunTeamEditor.GetOrAddParty(teams, partyName, isCombat ? teams.DefaultTeam.Setup : null);
        if (teams.Teams.Count != count) await store.SaveCombatTeamsAsync(teams, ct).ConfigureAwait(false);
        return new QuickRunTeamChoice(QuickRunTeamMode.Team, team.Id);
    }

    /// <summary>
    /// 保存某一用途的队伍选择：Combat 同时把选中的队伍设为全局默认战斗队伍；其他用途传入 null 表示清除选择。
    /// </summary>
    /// <param name="slot">用途。</param>
    /// <param name="character">特定角色要求，只在 <see cref="QuickRunTeamSlot.Characters"/> 时使用。</param>
    /// <param name="choice">队伍选择。</param>
    /// <param name="ct">取消令牌。</param>
    /// <exception cref="InvalidOperationException">队伍不存在、用途与来源不匹配或保存失败。</exception>
    public async Task SetTeamAsync(QuickRunTeamSlot slot, QuickRunNeeds character, QuickRunTeamChoice? choice, CancellationToken ct = default)
    {
        if (choice is null && slot == QuickRunTeamSlot.Combat)
            throw new InvalidOperationException("“打秘境和首领”必须指定队伍。");
        if (choice is { Mode: QuickRunTeamMode.Condition })
        {
            if (slot == QuickRunTeamSlot.Combat)
                throw new InvalidOperationException("“打秘境和首领”不能按地图追踪条件换队。");
            if (!HasPartyConditions)
                throw new InvalidOperationException("地图追踪的条件配置里没有换队规则，不能选择按条件换队。");
        }

        // 1. 校验队伍存在；Combat 还要把选中的队伍写为全局默认战斗队伍
        if (choice is not null)
        {
            var teams = await store.LoadCombatTeamsAsync(ct).ConfigureAwait(false);
            if (choice.Mode == QuickRunTeamMode.Team && choice.TeamId is { } teamId && teams.Find(teamId) is null)
                throw new InvalidOperationException($"战斗队伍“{teamId}”不存在。");
            if (slot == QuickRunTeamSlot.Combat && QuickRunTeamEditor.SetDefault(teams, choice))
                await store.SaveCombatTeamsAsync(teams, ct).ConfigureAwait(false);
        }

        // 2. 记录用在哪里
        await UpdateAsync(settings =>
        {
            switch (slot)
            {
                case QuickRunTeamSlot.Combat:
                    // 选择“用当前队伍”时默认队伍可能没有变化，需要单独记录已经确认过
                    settings.Teams.IsCombatConfirmed = true;
                    break;
                case QuickRunTeamSlot.RouteCombat:
                    settings.Teams.RouteCombat = choice;
                    break;
                case QuickRunTeamSlot.Collect:
                    settings.Teams.Collect = choice;
                    break;
                default:
                    foreach (var need in character.GetCharacters())
                        if (choice is null) settings.Teams.Characters.Remove(need);
                        else settings.Teams.Characters[need] = choice;
                    break;
            }
        }, ct).ConfigureAwait(false);

        // 3. 重新读取设置与战斗队伍目录，保证后续读取到的状态一致
        await RefreshStateAsync(ct).ConfigureAwait(false);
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
        return QuickRunStatusEvaluator.Evaluate(item, GetRouteOption(item), entry.IgnoresCooldown, GetCooldownSettings(entry), Index,
            CreateStatusContext());
    }

    /// <summary>条目在使用临时选择时的状态：路线方案按临时选择计算，不修改已保存的设置。</summary>
    /// <param name="item">条目。</param>
    /// <param name="options">这一次的临时选择。</param>
    /// <returns>状态。</returns>
    /// <exception cref="InvalidOperationException">临时选择不适用于该条目或内容不合法。</exception>
    public QuickRunStatus GetStatus(QuickRunItem item, QuickRunOptions options)
    {
        var entry = ApplyTemporaryOptions(item, GetEntry(item), options);
        var option = item.IsRoute ? QuickRunRouteSelector.Select(item, entry.RouteOption, TeamResolver) : null;
        return QuickRunStatusEvaluator.Evaluate(item, option, entry.IgnoresCooldown, GetCooldownSettings(entry), Index, CreateStatusContext());
    }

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

        if (!item.IsDomain && item.Kind != QuickRunItemKind.Boss || !item.IsSupported) return null;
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
        // 临时选择只影响这一次运行：合并到设置副本上，不写回用户设置
        var entry = ApplyTemporaryOptions(item, GetEntry(item), options);
        if (item.IsRoute) return await PrepareRouteAsync(item, entry, options, ct).ConfigureAwait(false);

        // 脚本在自己的设置里决定队伍，不参与按用途取队伍
        if (item.Kind != QuickRunItemKind.Script)
        {
            var resolution = TeamResolver.ResolveCombat(entry.Parameters?["combat"] is JObject);
            if (resolution.Choice is null) return new QuickRunPreparation(item, null, resolution.Gap);
        }

        return new QuickRunPreparation(item, QuickRunPlanBuilder.Build(item, entry, null));
    }

    /// <summary>由条目决定、不能临时覆盖的参数名：秘境和首领的目标。</summary>
    private static readonly string[] TargetParameterNames = ["domain_name", "sunday_selected_value", "boss_name"];

    /// <summary>
    /// 把这一次的临时选择（路线方案、队伍、参数）合并到条目设置的副本上，不修改已保存的设置。
    /// </summary>
    /// <param name="item">条目。</param>
    /// <param name="saved">已保存的条目设置。</param>
    /// <param name="options">这一次的临时选择。</param>
    /// <returns>合并后的设置；没有临时选择时返回原设置。</returns>
    /// <exception cref="InvalidOperationException">临时选择不适用于该条目或内容不合法，消息可直接展示。</exception>
    private QuickRunEntry ApplyTemporaryOptions(QuickRunItem item, QuickRunEntry saved, QuickRunOptions options)
    {
        if (options.RouteOptionKey is null && options.Team is null && options.Parameters is null) return saved;

        // 1. 复制设置，避免临时选择写回已保存的内容
        var entry = new QuickRunEntry
        {
            Name = saved.Name,
            IsPinned = saved.IsPinned,
            LastRunAt = saved.LastRunAt,
            RouteOption = saved.RouteOption,
            Team = saved.Team,
            IgnoresCooldown = saved.IgnoresCooldown,
            ProfileId = saved.ProfileId,
            Parameters = (JObject?)saved.Parameters?.DeepClone(),
            IsConfirmed = saved.IsConfirmed
        };

        // 2. 路线方案只用于路线，必须属于条目列出的方案
        if (options.RouteOptionKey is { } routeOptionKey)
        {
            if (!item.IsRoute) throw new InvalidOperationException($"条目“{item.Name}”不是路线，不能指定路线方案。");
            if (item.Routes.All(option => option.Key != routeOptionKey))
                throw new InvalidOperationException($"条目“{item.Name}”没有路线方案“{routeOptionKey}”，可用方案："
                    + string.Join("、", item.Routes.Select(option => option.Key)) + "。");
            entry.RouteOption = routeOptionKey;
        }

        // 3. 临时参数：路线没有参数；脚本为脚本设置；秘境和首领为任务参数，不能修改由条目决定的目标
        if (options.Parameters is { } parameters)
        {
            if (item.IsRoute) throw new InvalidOperationException($"路线“{item.Name}”没有可以临时覆盖的参数。");
            entry.Parameters ??= new JObject();
            MergeParameters(entry.Parameters, parameters, item);
        }

        // 4. 临时队伍：路线覆盖这一条自己的队伍；秘境和首领覆盖战斗设置；脚本在设置里决定队伍
        if (options.Team is { } team)
        {
            ValidateTeamChoice(team);
            if (item.IsRoute)
                entry.Team = team;
            else if (item.Kind == QuickRunItemKind.Script)
                throw new InvalidOperationException($"脚本“{item.Name}”在脚本设置里决定队伍，不能指定临时队伍。");
            else
            {
                entry.Parameters ??= new JObject();
                entry.Parameters["combat"] = team.Mode switch
                {
                    QuickRunTeamMode.Team => PuloniaCombatTeamResolver.CreateReference(team.TeamId ?? Teams.DefaultTeamId),
                    QuickRunTeamMode.Current => PuloniaCombatTeamResolver.ToParameter(new CombatSetup()),
                    _ => throw new InvalidOperationException("“打秘境和首领”不能按地图追踪条件换队。")
                };
            }
        }

        return entry;
    }

    /// <summary>检查临时队伍选择：引用的战斗队伍必须存在，按条件换队需要地图追踪的条件配置里有换队规则。</summary>
    /// <param name="choice">队伍选择。</param>
    /// <exception cref="InvalidOperationException">队伍不存在或不能按条件换队。</exception>
    private void ValidateTeamChoice(QuickRunTeamChoice choice)
    {
        if (choice.Mode == QuickRunTeamMode.Condition && !HasPartyConditions)
            throw new InvalidOperationException("地图追踪的条件配置里没有换队规则，不能选择按条件换队。");
        if (choice.Mode == QuickRunTeamMode.Team && choice.TeamId is { } teamId && Teams.Find(teamId) is null)
            throw new InvalidOperationException($"战斗队伍“{teamId}”不存在。");
    }

    /// <summary>
    /// 把临时参数合并到条目参数：值为 null 的项表示移除，嵌套对象逐层合并，数组整体替换。
    /// </summary>
    /// <param name="target">条目的参数，原地合并。</param>
    /// <param name="parameters">临时参数。</param>
    /// <param name="item">条目。</param>
    /// <exception cref="InvalidOperationException">试图覆盖由条目决定的目标参数。</exception>
    private static void MergeParameters(JObject target, JObject parameters, QuickRunItem item)
    {
        foreach (var property in parameters.Properties())
        {
            if (item.Kind != QuickRunItemKind.Script && TargetParameterNames.Contains(property.Name))
                throw new InvalidOperationException($"参数“{property.Name}”由条目决定，不能临时覆盖。");
            if (property.Value.Type == JTokenType.Null)
            {
                target.Remove(property.Name);
                continue;
            }

            if (property.Value is JObject nested && target[property.Name] is JObject existing)
                existing.Merge(nested, new JsonMergeSettings { MergeArrayHandling = MergeArrayHandling.Replace });
            else
                target[property.Name] = property.Value.DeepClone();
        }
    }

    /// <summary>提交运行并记入最近运行。</summary>
    /// <param name="preparation">已经齐全的检查结果。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>运行 ID。</returns>
    public async Task<string> StartAsync(QuickRunPreparation preparation, CancellationToken ct = default)
    {
        var plan = preparation.Plan ?? throw new InvalidOperationException("还没有选好队伍，不能运行。");
        var runId = await tasks.EnqueueTransientAsync(plan, ct).ConfigureAwait(false);
        await UpdateAsync(settings =>
        {
            var entry = settings.GetOrAddEntry(preparation.Item.Key);
            entry.Name = preparation.Item.Name;
            entry.LastRunAt = DateTimeOffset.Now;
        }, ct).ConfigureAwait(false);
        return runId;
    }

    /// <summary>取得没有结束的快速运行，正在执行的在前，排队的按提交顺序排列；包括离开页面前提交的。</summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>运行说明。</returns>
    public async Task<IReadOnlyList<QuickRunRunSummary>> GetActiveRunsAsync(CancellationToken ct = default)
        => (await tasks.ListRunsAsync(ct).ConfigureAwait(false))
            .Where(run => run.PlanId == PuloniaId.QuickRunPlanId && PuloniaTaskRunClassifier.IsActive(run.Status))
            .OrderBy(run => run.Status == PuloniaTaskRunStatus.Queued).ThenBy(run => run.SubmittedAt).Select(Summarize).ToArray();

    /// <summary>
    /// 取得最近的快速运行，包括已经结束的，按提交时间从新到旧排列。
    /// </summary>
    /// <param name="limit">最多返回条数。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>运行说明。</returns>
    public async Task<IReadOnlyList<QuickRunRunSummary>> GetRecentRunsAsync(int limit, CancellationToken ct = default)
        => (await tasks.ListRunsAsync(ct).ConfigureAwait(false))
            .Where(run => run.PlanId == PuloniaId.QuickRunPlanId)
            .OrderByDescending(run => run.SubmittedAt)
            .Take(limit)
            .Select(Summarize).ToArray();

    /// <summary>取得一次快速运行的进度或结果。</summary>
    /// <param name="runId">运行 ID。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>运行说明。</returns>
    public async Task<QuickRunRunSummary> GetRunAsync(string runId, CancellationToken ct = default)
        => Summarize(await tasks.GetRunAsync(runId, ct).ConfigureAwait(false));

    /// <summary>等待一次快速运行进入最终状态；调用方令牌只取消本次等待，不取消运行。</summary>
    /// <param name="runId">运行 ID。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>运行说明。</returns>
    public async Task<QuickRunRunSummary> WaitForRunAsync(string runId, CancellationToken ct = default)
        => Summarize(await tasks.WaitForCompletionAsync(runId, ct).ConfigureAwait(false));

    /// <summary>停止或取消一次运行；不等待执行器退出。</summary>
    /// <param name="runId">运行 ID。</param>
    /// <param name="ct">取消令牌。</param>
    public Task StopAsync(string runId, CancellationToken ct = default) => tasks.RequestCancelAsync(runId, ct);

    /// <summary>整理一次运行；快照固定不变，只在第一次解析。</summary>
    private QuickRunRunSummary Summarize(PuloniaTaskRunView run)
    {
        var snapshot = _snapshots.GetOrAdd(run.RunId, _ => PuloniaTaskJson.ReadSnapshot(run.SnapshotJson));
        var taskId = snapshot.RootTask.Children.FirstOrDefault()?.SourceTaskId;
        return QuickRunRunSummary.Create(run, snapshot, taskId is null ? null : Index.FindByTaskId(taskId));
    }

    /// <summary>检查路线：只看这次真正会跑的路线，没刷新而会被跳过的不要求角色。</summary>
    private async Task<QuickRunPreparation> PrepareRouteAsync(QuickRunItem item, QuickRunEntry entry, QuickRunOptions options,
        CancellationToken ct)
    {
        // 1. 路线方案和准确的角色要求；都是本机文件，不联网。方案取合并了临时选择后的设置
        var option = QuickRunRouteSelector.Select(item, entry.RouteOption, TeamResolver)
                     ?? throw new InvalidOperationException($"仓库里没有“{item.Name}”的路线。");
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
        var skipped = ignoresCooldown ? [] : QuickRunStatusEvaluator.GetRouteStatuses(option, GetCooldownSettings(entry), CreateStatusContext())
            .Where(route => route.Status.IsSkipped).Select(route => route.Route.Resource.RelativePath).ToHashSet(StringComparer.Ordinal);
        var pending = routes.Where(route => !skipped.Contains(route.Resource.RelativePath)).ToArray();
        if (pending.Length == 0) throw new InvalidOperationException("路线都还没有刷新。");

        // 4. 取队伍
        var resolution = TeamResolver.ResolveRoute(entry.Team, pending.Aggregate(QuickRunNeeds.None, (needs, route) => needs | route.Needs));
        if (resolution.Choice is not { } team)
            return new QuickRunPreparation(item, null, resolution.Gap, resolution.MissingCharacters,
                pending.Count(route => (route.Needs & resolution.MissingCharacters) != 0), pending.Length);
        return new QuickRunPreparation(item, QuickRunPlanBuilder.Build(item, entry,
            new QuickRunRoutePlan(option, team, ignoresCooldown, options.SkipsCharacterRoutes ? routes : null)), TotalRoutes: pending.Length);
    }

    /// <summary>条目所用设置方案中的路线 CD；没有时为 null，按自动识别。</summary>
    private JToken? GetCooldownSettings(QuickRunEntry entry)
        => entry.ProfileId is { } profileId ? _profileCooldowns.GetValueOrDefault(profileId) : null;

    /// <summary>取得计算状态所需的当前情况。</summary>
    private QuickRunStatusContext CreateStatusContext()
    {
        var now = DateTimeOffset.UtcNow;
        return new QuickRunStatusContext(now.ToOffset(PuloniaServerTime.GetUtcOffset()), now, _serverUtcOffsetMinutes, _completions);
    }
}
