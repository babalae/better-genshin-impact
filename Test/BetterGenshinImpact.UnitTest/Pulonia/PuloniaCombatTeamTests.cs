using BetterGenshinImpact.GameTask.AutoBoss;
using BetterGenshinImpact.GameTask.AutoDomain;
using BetterGenshinImpact.GameTask.AutoLeyLineOutcrop;
using BetterGenshinImpact.GameTask.AutoStygianOnslaught;
using BetterGenshinImpact.GameTask.Common.Combat;
using BetterGenshinImpact.GameTask.Common.Job;
using BetterGenshinImpact.GameTask.ResinPlan;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Pulonia.Executors;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.Pulonia;

/// <summary>战斗队伍目录、取值规则与运行准备展开的回归测试，不启动程序或游戏。</summary>
public sealed class PuloniaCombatTeamTests : IDisposable
{
    /// <summary>本测试独占的目录，不接触用户真实数据。</summary>
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bgi-" + ShortId.Create(null, 8));

    /// <summary>首次读取时建立并落盘只含“默认队伍”的目录，再次读取得到同一支队伍。</summary>
    [Fact]
    public async Task FirstLoadCreatesDefaultTeam()
    {
        using var store = new PuloniaTaskStore(_directory);
        var first = await store.LoadCombatTeamsAsync();
        var team = Assert.Single(first.Teams);
        Assert.Equal(PuloniaCombatTeam.InitialName, team.Name);
        Assert.Equal(team.Id, first.DefaultTeamId);
        Assert.Equal(new CombatSetup(), team.Setup);
        Assert.StartsWith("cbt_", team.Id);
        Assert.Equal(team.Id, (await store.LoadCombatTeamsAsync()).DefaultTeam.Id);
        // 文件使用稳定的蛇形字段名，便于手工查看
        var file = JObject.Parse(await File.ReadAllTextAsync(await TeamsPathAsync(store)));
        Assert.Equal(1, file.Value<int>("schema_version"));
        Assert.Equal(team.Id, file.Value<string>("default_team_id"));
        Assert.Equal("根据队伍自动选择", file.SelectToken("teams[0].setup.strategy")!.Value<string>());
    }

    /// <summary>旧编辑副本不能覆盖新目录；损坏的文件明确报错，不会被换成新目录。</summary>
    [Fact]
    public async Task SaveRejectsStaleRevisionAndBrokenFile()
    {
        using var store = new PuloniaTaskStore(_directory);
        var stale = await store.LoadCombatTeamsAsync();
        var current = await store.LoadCombatTeamsAsync();
        current.Teams.Add(new PuloniaCombatTeam { Name = "雷抗队" });
        Assert.Equal(1, (await store.SaveCombatTeamsAsync(current)).Revision);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveCombatTeamsAsync(stale));
        Assert.Equal(2, (await store.LoadCombatTeamsAsync()).Teams.Count);

        await File.WriteAllTextAsync(await TeamsPathAsync(store), "broken");
        await Assert.ThrowsAnyAsync<Exception>(() => store.LoadCombatTeamsAsync());
    }

    /// <summary>目录规则：名称必填且不重复、盾奶位有效、默认队伍存在、至少一支队伍。</summary>
    [Fact]
    public void DirectoryRulesAreEnforced()
    {
        PuloniaTaskStore.ValidateCombatTeams(PuloniaCombatTeamSettings.CreateInitial());
        AssertInvalid("重复", settings => settings.Teams.Add(new PuloniaCombatTeam { Name = " 默认队伍 " }));
        AssertInvalid("名称不能为空", settings => settings.Teams[0].Name = " ");
        AssertInvalid("盾奶位", settings => settings.Teams[0].Setup = new CombatSetup { GuardianAvatar = "5" });
        AssertInvalid("全局默认", settings => settings.DefaultTeamId = PuloniaId.NewCombatTeamId());
        AssertInvalid("至少需要一支", settings => settings.Teams.Clear());

        // 在合法目录上做一处改动并检查报错原因
        static void AssertInvalid(string message, Action<PuloniaCombatTeamSettings> change)
        {
            var settings = PuloniaCombatTeamSettings.CreateInitial();
            change(settings);
            Assert.Contains(message, Assert.Throws<InvalidOperationException>(() => PuloniaTaskStore.ValidateCombatTeams(settings)).Message);
        }
    }

    /// <summary>仍被计划默认、节点或体力计划子任务使用的队伍不能删除，报错列出计划名；没有引用的可以删除。</summary>
    [Fact]
    public async Task RemovingUsedTeamListsPlans()
    {
        using var store = new PuloniaTaskStore(_directory);
        var settings = await store.LoadCombatTeamsAsync();
        PuloniaCombatTeam byPlan = new() { Name = "计划队" }, byNode = new() { Name = "节点队" }, byResin = new() { Name = "体力队" }, unused = new() { Name = "闲置队" };
        settings.Teams.AddRange([byPlan, byNode, byResin, unused]);
        settings = await store.SaveCombatTeamsAsync(settings);
        await store.SavePlanAsync(new PuloniaTaskPlan { Name = "计划甲", CombatTeamId = byPlan.Id });
        var nodePlan = new PuloniaTaskPlan { Name = "计划乙" };
        nodePlan.RootTask.Children.Add(Boss("tsk-boss", PuloniaCombatTeamResolver.CreateReference(byNode.Id)));
        nodePlan.RootTask.Children[0].IsEnabled = false;
        await store.SavePlanAsync(nodePlan);
        var resinPlan = new PuloniaTaskPlan { Name = "计划丙" };
        resinPlan.RootTask.Children.Add(new PuloniaTask
        {
            Name = "体力计划", TaskType = PuloniaSoloTaskExecutor.ToTaskType(ResinPlanTask.TaskId),
            Parameters = JObject.Parse($$"""{ "stygian": { "param": { "combat": { "team_id": "{{byResin.Id}}" } } } }""")
        });
        await store.SavePlanAsync(resinPlan);

        foreach (var (team, plan) in new[] { (byPlan, "计划甲"), (byNode, "计划乙"), (byResin, "计划丙") })
            Assert.Contains(plan, (await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveCombatTeamsAsync(Without(settings, team)))).Message);
        Assert.Null((await store.SaveCombatTeamsAsync(Without(settings, unused))).Find(unused.Id));
    }

    /// <summary>能力定义能找出全部战斗设置位置，体力计划为四个子任务的嵌套位置；这些位置的 Schema 接受队伍引用。</summary>
    [Fact]
    public void SchemaFindsCombatSetupPositions()
    {
        foreach (var type in new[] { typeof(AutoDomainParam), typeof(AutoBossParam), typeof(AutoStygianOnslaughtParam), typeof(AutoLeyLineOutcropParam) })
        {
            Assert.Equal(["combat"], PuloniaSoloTaskSchema.FindCombatSetupPaths(type));
            var properties = (JObject)PuloniaSoloTaskSchema.Create(type)["properties"]!;
            Assert.Equal("string", properties["combat"]!["properties"]!["team_id"]!.Value<string>("type"));
            // 旧的队伍、策略和内嵌战斗配置只为 JS 保留，不进入计划参数
            foreach (var removed in new[] { "party_name", "team_name", "team", "fight_team_name", "strategy_name", "combat_strategy_path", "combat_script_bag_path", "fight_config" })
                Assert.Null(properties[removed]);
        }
        Assert.Equal(["domain.param.combat", "boss.param.combat", "stygian.param.combat", "ley_line.param.combat"],
            PuloniaSoloTaskSchema.FindCombatSetupPaths(typeof(ResinPlanParam)));
        Assert.Empty(PuloniaSoloTaskSchema.FindCombatSetupPaths(typeof(CraftCondensedResinParam)));
    }

    /// <summary>取值顺序为任务选择、计划默认、全局默认，取到哪一层就整份使用。</summary>
    [Fact]
    public void ResolverUsesNearestLevelAsAWhole()
    {
        var settings = PuloniaCombatTeamSettings.CreateInitial();
        settings.Teams[0].Setup = new CombatSetup { PartyName = "全局", GuardianAvatar = "4" };
        var plan = new PuloniaCombatTeam { Name = "计划队", Setup = new CombatSetup { PartyName = "计划", GuardianAvatar = "3" } };
        var task = new PuloniaCombatTeam { Name = "任务队", Setup = new CombatSetup { PartyName = "任务" } };
        settings.Teams.AddRange([plan, task]);

        Assert.Equal((PuloniaCombatTeamSource.Global, "全局"), Read(null, null));
        Assert.Equal((PuloniaCombatTeamSource.Plan, "计划"), Read(JValue.CreateNull(), plan.Id));
        Assert.Equal((PuloniaCombatTeamSource.Task, "任务"), Read(PuloniaCombatTeamResolver.CreateReference(task.Id), plan.Id));
        // 任务队没有盾奶位就是不用，不会取计划或全局的
        Assert.Empty(PuloniaCombatTeamResolver.Resolve(PuloniaCombatTeamResolver.CreateReference(task.Id), plan.Id, settings).Setup!.GuardianAvatar);
        // 单独设置不受任何战斗队伍影响，缺少或为 null 的字段使用默认值
        var custom = PuloniaCombatTeamResolver.Resolve(JObject.Parse("""{ "team_id": null, "party_name": "单独", "strategy": null }"""), plan.Id, settings);
        Assert.Equal(PuloniaCombatTeamSource.Custom, custom.Source);
        Assert.Null(custom.Team);
        Assert.Equal(new CombatSetup { PartyName = "单独" }, custom.Setup);
        // 账号没有所选的队伍时直接用账号的默认队伍，不经过计划默认
        var fallback = PuloniaCombatTeamResolver.Resolve(PuloniaCombatTeamResolver.CreateReference("cbt_missing"), plan.Id, settings);
        Assert.Equal((PuloniaCombatTeamSource.Global, "全局", true), (fallback.Source, fallback.Setup!.PartyName, fallback.IsFallback));

        (PuloniaCombatTeamSource, string) Read(JToken? value, string? planTeamId)
        {
            var result = PuloniaCombatTeamResolver.Resolve(value, planTeamId, settings);
            return (result.Source, result.Setup!.PartyName);
        }
    }

    /// <summary>运行准备把各节点的战斗队伍换成具体值并记录来源；被引用计划没有默认队伍时使用外层计划的。</summary>
    [Fact]
    public async Task SnapshotExpandsTeamsAcrossReferencedPlans()
    {
        using var store = new PuloniaTaskStore(_directory);
        var settings = await store.LoadCombatTeamsAsync();
        PuloniaCombatTeam outer = Team("外层队"), inner = Team("内层队"), node = Team("节点队");
        settings.Teams.AddRange([outer, inner, node]);
        await store.SaveCombatTeamsAsync(settings);

        // 入口计划默认“外层队”，分别引用一个没有默认的计划和一个默认“内层队”的计划
        var follow = new PuloniaTaskPlan { Id = "pln-follow", Name = "跟随外层" };
        follow.RootTask.Id = "tsk-follow-root";
        follow.RootTask.Children.Add(Boss("tsk-follow-boss"));
        var own = new PuloniaTaskPlan { Id = "pln-own", Name = "自己的默认", CombatTeamId = inner.Id };
        own.RootTask.Id = "tsk-own-root";
        own.RootTask.Children.Add(Boss("tsk-own-boss"));
        var plan = new PuloniaTaskPlan { Id = "pln-main", Name = "入口", CombatTeamId = outer.Id };
        plan.RootTask.Id = "tsk-root";
        plan.RootTask.Children.AddRange(
        [
            Boss("tsk-default"),
            Boss("tsk-node", PuloniaCombatTeamResolver.CreateReference(node.Id)),
            Boss("tsk-custom", new JObject { ["party_name"] = "单独队" }),
            new PuloniaTask { Id = "tsk-ref-follow", Name = "引用甲", Source = new PuloniaTaskSource { Kind = "plan", PlanId = follow.Id } },
            new PuloniaTask { Id = "tsk-ref-own", Name = "引用乙", Source = new PuloniaTaskSource { Kind = "plan", PlanId = own.Id } },
            new PuloniaTask
            {
                Id = "tsk-resin", Name = "体力计划", TaskType = PuloniaSoloTaskExecutor.ToTaskType(ResinPlanTask.TaskId),
                Parameters = new JObject { ["boss"] = new JObject { ["enabled"] = true, ["param"] = new JObject { ["combat"] = PuloniaCombatTeamResolver.CreateReference(node.Id) } } }
            }
        ]);
        foreach (var item in new[] { follow, own, plan }) await store.SavePlanAsync(item);

        var snapshot = await BuildAsync(store, plan);
        AssertCombat("tsk-default", "combat", "外层队", "combat_team/plan/外层队");
        AssertCombat("tsk-node", "combat", "节点队", "combat_team/task/节点队");
        AssertCombat("tsk-custom", "combat", "单独队", "combat_team/custom");
        AssertCombat("tsk-follow-boss", "combat", "外层队", "combat_team/plan/外层队");
        AssertCombat("tsk-own-boss", "combat", "内层队", "combat_team/plan/内层队");
        AssertCombat("tsk-resin", "boss.param.combat", "节点队", "combat_team/task/节点队");
        AssertCombat("tsk-resin", "ley_line.param.combat", "外层队", "combat_team/plan/外层队");

        // 展开后的参数只有具体值，不含队伍引用
        void AssertCombat(string taskId, string path, string party, string source)
        {
            var task = Find(snapshot.RootTask, taskId)!;
            var combat = (JObject)task.Parameters.SelectToken(path)!;
            Assert.Equal(party, combat.Value<string>("party_name"));
            Assert.Null(combat["team_id"]);
            Assert.Equal(source, task.ParameterSources[path]);
        }
    }

    /// <summary>共享设置选择“使用战斗队伍”时，地图追踪的队伍名、策略和打法换成该队伍的值；角色位仍来自共享设置。</summary>
    [Fact]
    public async Task SnapshotExpandsTeamsInSharedSettings()
    {
        using var store = new PuloniaTaskStore(_directory);
        var settings = await store.LoadCombatTeamsAsync();
        var gather = new PuloniaCombatTeam
        {
            Name = "采集队",
            Setup = new CombatSetup { PartyName = "大世界", Strategy = "采集", ActionSchedulerByCd = "钟离,12;", GuardianAvatar = "3", GuardianCombatSkip = true }
        };
        settings.Teams.Add(gather);
        await store.SaveCombatTeamsAsync(settings);

        // 1. 分组选择队伍并传给下面的路线；另一条路线没有指定，使用计划默认
        var plan = new PuloniaTaskPlan { Id = "pln-gather", Name = "采集" };
        plan.RootTask.Id = "tsk-root";
        plan.RootTask.Settings = new JObject { ["party.source"] = "team", ["party.team"] = gather.Id, ["party.main_avatar_index"] = "1" };
        plan.RootTask.Children.Add(Route("tsk-route"));
        var other = Route("tsk-default");
        other.Settings = new JObject { ["party.team"] = "" };
        plan.RootTask.Children.Add(other);
        var snapshot = await BuildPathingAsync(store, plan);

        var parameters = Find(snapshot.RootTask, "tsk-route")!.Parameters;
        var fight = PuloniaTaskCommonSettings.FromParameters("pathing", parameters).PathingConfig;
        Assert.Equal(("大世界", "1", false), (fight.PartyName, fight.MainAvatarIndex, fight.PartyByCondition));
        Assert.Equal(("采集", "钟离,12;", "3", true), (fight.AutoFightConfig.StrategyName, fight.AutoFightConfig.ActionSchedulerByCd,
            fight.AutoFightConfig.GuardianAvatar, fight.AutoFightConfig.GuardianCombatSkip));
        Assert.Equal("combat_team/shared/采集队", Find(snapshot.RootTask, "tsk-route")!.ParameterSources["party_name"]);
        Assert.Equal("combat_team/global/默认队伍", Find(snapshot.RootTask, "tsk-default")!.ParameterSources["party_name"]);

        // 2. 计划仍在使用时不能删除；账号没有这支队伍时改用默认队伍并说明
        await store.SavePlanAsync(plan);
        var current = await store.LoadCombatTeamsAsync();
        var message = (await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveCombatTeamsAsync(Without(current, gather)))).Message;
        Assert.Contains("计划“采集”", message);
        plan.RootTask.Settings["party.team"] = PuloniaId.NewCombatTeamId();
        var fallback = await BuildPathingAsync(store, plan);
        Assert.Equal("combat_team/global/默认队伍", Find(fallback.RootTask, "tsk-route")!.ParameterSources["party_name"]);
        Assert.Contains("tsk-route", Assert.Single(fallback.Notices));

        Task<PuloniaTaskSnapshot> BuildPathingAsync(PuloniaTaskStore target, PuloniaTaskPlan value)
            => new PuloniaTaskBuilder(target).BuildAsync(value, new PuloniaTaskBuildOptions
            {
                Definitions = [.. new PuloniaPathingTaskExecutor(null!).Definitions], BaseDirectory = _directory
            });

        PuloniaTask Route(string id)
        {
            Directory.CreateDirectory(_directory);
            File.WriteAllText(Path.Combine(_directory, id + ".json"), "{}");
            return new PuloniaTask { Id = id, Name = id, TaskType = "pathing", Path = Path.Combine(_directory, id + ".json") };
        }
    }

    /// <summary>同一份计划为两个账号各自使用同一 ID 的队伍；复制后互不影响，没有这支队伍的账号用默认队伍并在快照中说明。</summary>
    [Fact]
    public async Task SnapshotUsesTeamsOfRunAccount()
    {
        using var store = new PuloniaTaskStore(_directory);
        var accounts = await store.LoadAccountSettingsAsync();
        var main = accounts.Accounts[0];
        PuloniaGenshinAccountProfile alt = new() { Name = "小号", Uid = "100000002" }, bare = new() { Name = "新号", Uid = "100000003" };
        accounts.Accounts.AddRange([alt, bare]);
        await store.SaveAccountSettingsAsync(accounts);
        store.CurrentAccountId = main.Id;
        var teams = await store.LoadCombatTeamsAsync();
        var team = Team("大号的主队");
        teams.Teams.Add(team);
        await store.SaveCombatTeamsAsync(teams);
        await store.CopyCombatTeamsAsync(main.Id, alt.Id, overwrite: false);
        var altTeams = await store.LoadCombatTeamsAsync(accountId: alt.Id);
        altTeams.Find(team.Id)!.Setup = new CombatSetup { PartyName = "小号的主队" };
        await store.SaveCombatTeamsAsync(altTeams, accountId: alt.Id);

        var plan = new PuloniaTaskPlan { Name = "共用计划" };
        plan.RootTask.Children.Add(Boss("tsk-boss", PuloniaCombatTeamResolver.CreateReference(team.Id)));
        Assert.Equal((main.Id, "大号的主队", 0), await BuildForAsync(null));
        Assert.Equal((alt.Id, "小号的主队", 0), await BuildForAsync(alt.Id));
        Assert.Equal((bare.Id, "", 1), await BuildForAsync(bare.Id));

        // 覆盖前另存一份，仍打开着的旧编辑副本不能再保存
        await store.CopyCombatTeamsAsync(main.Id, alt.Id, overwrite: true);
        Assert.Equal((alt.Id, "大号的主队", 0), await BuildForAsync(alt.Id));
        Assert.Contains("小号的主队", await File.ReadAllTextAsync(Assert.Single(
            Directory.EnumerateFiles(Path.Combine(store.GetAccountDirectory(alt.Id), "backup")))));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveCombatTeamsAsync(altTeams, accountId: alt.Id));

        async Task<(string?, string, int)> BuildForAsync(string? accountId)
        {
            var snapshot = await new PuloniaTaskBuilder(store).BuildAsync(plan, new PuloniaTaskBuildOptions
            {
                Definitions = [.. PuloniaSoloTestDefinitions.OneDragonCandidates()], AccountId = accountId
            });
            return (snapshot.AccountId, Find(snapshot.RootTask, "tsk-boss")!.Parameters.SelectToken("combat.party_name")!.Value<string>()!,
                snapshot.Notices.Count);
        }
    }

    /// <summary>队伍改为随账号保存前的共用文件，由每个账号在第一次读取时各复制一份。</summary>
    [Fact]
    public async Task SharedTeamsMoveToEveryAccount()
    {
        using var store = new PuloniaTaskStore(_directory);
        var accounts = await store.LoadAccountSettingsAsync();
        var alt = new PuloniaGenshinAccountProfile { Name = "小号", Uid = "100000002" };
        accounts.Accounts.Add(alt);
        await store.SaveAccountSettingsAsync(accounts);
        var shared = PuloniaCombatTeamSettings.CreateInitial();
        shared.Teams.Add(Team("雷抗队"));
        await File.WriteAllTextAsync(Path.Combine(_directory, "combat-teams.json"), PuloniaTaskJson.Write(shared));
        foreach (var id in new[] { accounts.Accounts[0].Id, alt.Id })
            Assert.Equal(shared.Teams.Select(team => team.Id), (await store.LoadCombatTeamsAsync(accountId: id)).Teams.Select(team => team.Id));
    }

    /// <summary>第一个账号的战斗队伍文件。</summary>
    private static async Task<string> TeamsPathAsync(PuloniaTaskStore store)
        => Path.Combine(store.GetAccountDirectory((await store.LoadAccountSettingsAsync()).Accounts[0].Id), "teams.json");

    /// <summary>用测试能力定义准备一次运行。</summary>
    private static Task<PuloniaTaskSnapshot> BuildAsync(PuloniaTaskStore store, PuloniaTaskPlan plan)
        => new PuloniaTaskBuilder(store).BuildAsync(plan, new PuloniaTaskBuildOptions { Definitions = [.. PuloniaSoloTestDefinitions.OneDragonCandidates()] });

    /// <summary>建立队伍名与名称相同的战斗队伍。</summary>
    private static PuloniaCombatTeam Team(string name) => new() { Name = name, Setup = new CombatSetup { PartyName = name } };

    /// <summary>建立一个首领讨伐节点。</summary>
    private static PuloniaTask Boss(string id, JObject? combat = null) => new()
    {
        Id = id, Name = "首领", TaskType = PuloniaSoloTaskExecutor.ToTaskType(AutoBossTask.TaskId),
        Parameters = combat is null ? new JObject() : new JObject { ["combat"] = combat }
    };

    /// <summary>复制目录并移除一支队伍。</summary>
    private static PuloniaCombatTeamSettings Without(PuloniaCombatTeamSettings settings, PuloniaCombatTeam team)
    {
        var copy = PuloniaTaskJson.Read<PuloniaCombatTeamSettings>(PuloniaTaskJson.Write(settings));
        copy.Teams.RemoveAll(item => item.Id == team.Id);
        return copy;
    }

    /// <summary>按节点 ID 查找展开节点。</summary>
    private static PuloniaTaskPreparedTask? Find(PuloniaTaskPreparedTask task, string taskId)
        => task.TaskAddress.EndsWith("/" + taskId, StringComparison.Ordinal)
            ? task
            : task.Children.Select(child => Find(child, taskId)).FirstOrDefault(found => found is not null);

    /// <summary>删除当前测试创建的独占临时目录。</summary>
    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }
}
