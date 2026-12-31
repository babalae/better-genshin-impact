using BetterGenshinImpact.Pulonia.QuickRun;
using BetterGenshinImpact.Service.ExternalAccess;
using BetterGenshinImpact.Service.ExternalAccess.Models;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.Pulonia.QuickRun;

/// <summary>外部访问暴露的快速运行能力：搜索、可用性确认、提交、查询与停止。</summary>
public sealed class BgiQuickRunCapabilityTests : IAsyncLifetime
{
    /// <summary>测试环境。</summary>
    private QuickRunTestEnvironment _environment = null!;

    /// <summary>被测能力。</summary>
    private BgiQuickRunCapability _capability = null!;

    /// <summary>快速运行服务。</summary>
    private QuickRunService Service => _environment.Service;

    /// <summary>建立环境，能力尚未触发索引加载。</summary>
    public async Task InitializeAsync()
    {
        _environment = await QuickRunTestEnvironment.CreateAsync();
        _capability = new BgiQuickRunCapability(_environment.Service);
    }

    /// <summary>停止服务并清理临时目录。</summary>
    public async Task DisposeAsync() => await _environment.DisposeAsync();

    /// <summary>第一次调用会先建立索引；搜索结果附带状态、队伍、路线方案，分类可以浏览，最多种类按 limit 截断。</summary>
    [Fact]
    public async Task Search_InitializesIndexAndDescribesItems()
    {
        Assert.False(Service.IsIndexReady);
        var result = await _capability.SearchAsync("幽光星星", null, 20, CancellationToken.None);
        Assert.True(Service.IsIndexReady);
        Assert.Equal(("幽光星星", (string?)null, true), (result.Query, result.Category, result.HasRepository));

        var item = Assert.Single(result.Items);
        Assert.Equal(("specialty:幽光星星", "Specialty", "Ready", "可跑 3 条，约 12 个", "还没选队伍"),
            (item.Key, item.Kind, item.Availability, item.StatusText, item.Team));
        var option = Assert.Single(item.RouteOptions);
        Assert.Equal((3, 12), (option.RouteCount, option.Count));

        // 2. 按分类浏览；无效分类返回空
        var scripts = await _capability.SearchAsync(null, "scripts", 20, CancellationToken.None);
        Assert.Equal(("Scripts", "示例脚本"), (scripts.Category, Assert.Single(scripts.Items).Name));
        Assert.Empty((await _capability.SearchAsync(null, "NotACategory", 20, CancellationToken.None)).Items);
        // 数字字符串不应被当作枚举值回落到脚本分类
        var numeric = await _capability.SearchAsync(null, "99", 20, CancellationToken.None);
        Assert.Null(numeric.Category);
        Assert.Empty(numeric.Items);
    }

    /// <summary>不可运行的条目拒绝提交并说明原因：找不到、独立任务、缺少特定角色队伍。</summary>
    [Fact]
    public async Task Start_RejectsUnavailableItems()
    {
        await AssertErrorAsync(() =>
            _capability.StartAsync(new BgiQuickRunStartRequest { ItemKey = "specialty:不存在" }, CancellationToken.None),
            BgiExternalErrorCodes.ItemNotFound);

        var open = await AssertErrorAsync(() =>
            _capability.StartAsync(new BgiQuickRunStartRequest { ItemKey = "solo:solo.auto_boss" }, CancellationToken.None),
            BgiExternalErrorCodes.QuickRunUnavailable);
        Assert.Contains("独立任务", open.Message);

        var gap = await AssertErrorAsync(() =>
            _capability.StartAsync(new BgiQuickRunStartRequest { ItemKey = "specialty:幽光星星" }, CancellationToken.None),
            BgiExternalErrorCodes.QuickRunTeamMissing);
        Assert.Contains("纳西妲", gap.Message);
        Assert.Contains("skipsCharacterRoutes", gap.Message);
    }

    /// <summary>
    /// 路线：选好队伍后直接运行并完成；全部跑过后变为需要确认，不传确认会拒绝，传确认后忽略刷新全部再跑。
    /// </summary>
    [Fact]
    public async Task Route_RunsThenRequiresConfirm()
    {
        await Service.UpdateAsync(settings =>
        {
            settings.Teams.Collect = new QuickRunTeamChoice(QuickRunTeamMode.Current);
            settings.Teams.Characters[QuickRunNeeds.Nahida] = new QuickRunTeamChoice(QuickRunTeamMode.Current);
        });

        // 1. 第一次运行：三条路线全部完成
        var started = await _capability.StartAsync(new BgiQuickRunStartRequest { ItemKey = "specialty:幽光星星" }, CancellationToken.None);
        Assert.Equal(("specialty:幽光星星", "幽光星星"), (started.ItemKey, started.Name));
        await _environment.Tasks.WaitForCompletionAsync(started.RunId).WaitAsync(TimeSpan.FromSeconds(20));
        var run = await _capability.GetRunAsync(started.RunId, CancellationToken.None);
        Assert.Equal(("Completed", false, 3, 3), (run.State, run.IsActive, run.Finished, run.Total));

        // 2. 全部没刷新：状态变为需要确认，没有确认时拒绝并说明
        var refreshed = await _capability.SearchAsync("幽光星星", null, 20, CancellationToken.None);
        Assert.Equal("NeedsConfirm", Assert.Single(refreshed.Items).Availability);
        var refused = await AssertErrorAsync(() =>
            _capability.StartAsync(new BgiQuickRunStartRequest { ItemKey = "specialty:幽光星星" }, CancellationToken.None),
            BgiExternalErrorCodes.QuickRunNeedsConfirm);
        Assert.Contains("confirm=true", refused.Message);

        // 3. 确认后忽略刷新，三条路线再次全部执行
        var executedBefore = _environment.Executor.Executed.Count;
        var confirmed = await _capability.StartAsync(new BgiQuickRunStartRequest { ItemKey = "specialty:幽光星星", Confirm = true },
            CancellationToken.None);
        await _environment.Tasks.WaitForCompletionAsync(confirmed.RunId).WaitAsync(TimeSpan.FromSeconds(20));
        var rerun = await _capability.GetRunAsync(confirmed.RunId, CancellationToken.None);
        Assert.Equal(("Completed", 3, 3), (rerun.State, rerun.Finished, rerun.Total));
        Assert.Equal(executedBefore + 3, _environment.Executor.Executed.Count);
        Assert.Contains(_environment.Executor.Executed.Skip(executedBefore), task => task.Name.Contains("02"));
    }

    /// <summary>运行中可以查询并停止；停止排队或执行后状态为已停止；未知运行 ID 抛出找不到。</summary>
    [Fact]
    public async Task Run_QueriesActiveAndStops()
    {
        await Service.UpdateAsync(settings => settings.Teams.Collect = new QuickRunTeamChoice(QuickRunTeamMode.Current));
        var gate = new TaskCompletionSource();
        _environment.Executor.Gate = gate.Task;

        var started = await _capability.StartAsync(new BgiQuickRunStartRequest { ItemKey = "specialty:幽光星星", SkipsCharacterRoutes = true },
            CancellationToken.None);
        var active = await WaitUntilAsync(async () =>
            (await _capability.GetActiveRunsAsync(CancellationToken.None)).FirstOrDefault(item => item.RunId == started.RunId && item.IsActive));
        Assert.NotNull(active);
        Assert.Equal("specialty:幽光星星", active.ItemKey);

        await _capability.StopAsync(started.RunId, CancellationToken.None);
        gate.SetResult();
        await _environment.Tasks.WaitForCompletionAsync(started.RunId).WaitAsync(TimeSpan.FromSeconds(20));
        var stopped = await _capability.GetRunAsync(started.RunId, CancellationToken.None);
        Assert.Equal(("Stopped", false), (stopped.State, stopped.IsActive));

        await AssertErrorAsync(() => _capability.GetRunAsync("missing", CancellationToken.None), BgiExternalErrorCodes.RunNotFound);
        await AssertErrorAsync(() => _capability.StopAsync("missing", CancellationToken.None), BgiExternalErrorCodes.RunNotFound);
    }

    /// <summary>队伍查询与修改：初始未选队伍，修改后可保存并可被运行使用；非法用途、角色和队伍被拒绝。</summary>
    [Fact]
    public async Task Teams_QueriesAndUpdates()
    {
        // 1. 初始状态：打秘境和首领与采集都还没选
        var initial = await _capability.GetTeamsAsync(CancellationToken.None);
        Assert.False(initial.IsCombatReady);
        Assert.Equal(("还没选", "还没选"), (initial.Combat.Text, initial.Collect.Text));
        Assert.Single(initial.Teams);
        Assert.Equal(QuickRunNeedsExtensions.AllCharacters.Count, initial.Characters.Count);

        // 2. 修改采集为当前队伍，打秘境和首领也选当前队伍，特定角色选当前队伍
        var collect = await _capability.UpdateTeamAsync(new BgiQuickRunTeamUpdateRequest
        {
            Purpose = "Collect", Mode = "Current"
        }, CancellationToken.None);
        Assert.Equal(("Current", "当前队伍"), (collect.Collect.Mode, collect.Collect.Text));
        var combat = await _capability.UpdateTeamAsync(new BgiQuickRunTeamUpdateRequest
        {
            Purpose = "Combat", Mode = "Current"
        }, CancellationToken.None);
        Assert.True(combat.IsCombatReady);
        Assert.Equal("Current", combat.Combat.Mode);
        var nahida = await _capability.UpdateTeamAsync(new BgiQuickRunTeamUpdateRequest
        {
            Purpose = "Characters", Character = "Nahida", Mode = "Current"
        }, CancellationToken.None);
        Assert.Equal("当前队伍", nahida.Characters.Single(item => item.Need == "Nahida").Team.Text);

        // 3. 修改后可运行需要队伍和特定角色的条目
        var started = await _capability.StartAsync(new BgiQuickRunStartRequest { ItemKey = "specialty:幽光星星" },
            CancellationToken.None);
        await _environment.Tasks.WaitForCompletionAsync(started.RunId).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal("Completed", (await _capability.GetRunAsync(started.RunId, CancellationToken.None)).State);

        // 4. 填写游戏内队伍名会自动登记为战斗队伍
        var named = await _capability.UpdateTeamAsync(new BgiQuickRunTeamUpdateRequest
        {
            Purpose = "Collect", PartyName = "采集队"
        }, CancellationToken.None);
        Assert.Equal("Team", named.Collect.Mode);
        Assert.Contains(named.Teams, team => team.Id == named.Collect.TeamId && team.PartyName == "采集队");

        // 5. 非法请求被拒绝
        await AssertErrorAsync(() => _capability.UpdateTeamAsync(new BgiQuickRunTeamUpdateRequest
        {
            Purpose = "Unknown", Mode = "Current"
        }, CancellationToken.None), BgiExternalErrorCodes.InvalidRequest);
        await AssertErrorAsync(() => _capability.UpdateTeamAsync(new BgiQuickRunTeamUpdateRequest
        {
            Purpose = "Characters", Character = "Fight", Mode = "Current"
        }, CancellationToken.None), BgiExternalErrorCodes.InvalidRequest);
        await AssertErrorAsync(() => _capability.UpdateTeamAsync(new BgiQuickRunTeamUpdateRequest
        {
            Purpose = "Collect", Mode = "Team", TeamId = "missing"
        }, CancellationToken.None), BgiExternalErrorCodes.InvalidRequest);
        await AssertErrorAsync(() => _capability.UpdateTeamAsync(new BgiQuickRunTeamUpdateRequest
        {
            Purpose = "Collect", Mode = "Condition"
        }, CancellationToken.None), BgiExternalErrorCodes.InvalidRequest);
    }

    /// <summary>运行历史列表包括已经结束的运行，按提交时间从新到旧排列，并按 limit 截断。</summary>
    [Fact]
    public async Task Runs_ListsHistoryNewestFirst()
    {
        await Service.UpdateAsync(settings => settings.Teams.Collect = new QuickRunTeamChoice(QuickRunTeamMode.Current));

        // 1. 连续运行两次并等待结束
        var first = await _capability.StartAsync(new BgiQuickRunStartRequest
        {
            ItemKey = "specialty:幽光星星", SkipsCharacterRoutes = true
        }, CancellationToken.None);
        await _environment.Tasks.WaitForCompletionAsync(first.RunId).WaitAsync(TimeSpan.FromSeconds(20));
        var second = await _capability.StartAsync(new BgiQuickRunStartRequest
        {
            ItemKey = "specialty:幽光星星", SkipsCharacterRoutes = true, IgnoresCooldown = true
        }, CancellationToken.None);
        await _environment.Tasks.WaitForCompletionAsync(second.RunId).WaitAsync(TimeSpan.FromSeconds(20));

        // 2. 最近的在前，包含已完成状态
        var runs = await _capability.ListRunsAsync(20, CancellationToken.None);
        Assert.Equal([second.RunId, first.RunId], runs.Select(run => run.RunId).ToArray());
        Assert.All(runs, run => Assert.Equal(("Completed", false), (run.State, run.IsActive)));

        // 3. limit 限制返回条数，非法值按 1 处理
        Assert.Equal(second.RunId, Assert.Single(await _capability.ListRunsAsync(1, CancellationToken.None)).RunId);
        Assert.Single(await _capability.ListRunsAsync(0, CancellationToken.None));
    }

    /// <summary>等待运行结束：超时返回当前状态，结束后立即返回结果；未知运行 ID 抛出找不到。</summary>
    [Fact]
    public async Task Run_WaitsForCompletion()
    {
        await Service.UpdateAsync(settings => settings.Teams.Collect = new QuickRunTeamChoice(QuickRunTeamMode.Current));
        var gate = new TaskCompletionSource();
        _environment.Executor.Gate = gate.Task;
        var started = await _capability.StartAsync(new BgiQuickRunStartRequest
        {
            ItemKey = "specialty:幽光星星", SkipsCharacterRoutes = true
        }, CancellationToken.None);

        // 1. 超时后返回仍在运行的状态，不取消运行
        var timedOut = await _capability.WaitForRunAsync(started.RunId, 1, CancellationToken.None);
        Assert.True(timedOut.IsActive);

        // 2. 等待到运行结束
        var waiting = _capability.WaitForRunAsync(started.RunId, 30, CancellationToken.None);
        Assert.False(waiting.IsCompleted);
        gate.SetResult();
        var completed = await waiting;
        Assert.Equal(("Completed", false), (completed.State, completed.IsActive));

        // 3. 已结束的运行立即返回
        Assert.Equal("Completed", (await _capability.WaitForRunAsync(started.RunId, 30, CancellationToken.None)).State);

        // 4. 未知运行 ID 抛出找不到
        await AssertErrorAsync(() => _capability.WaitForRunAsync("missing", 1, CancellationToken.None), BgiExternalErrorCodes.RunNotFound);
    }

    /// <summary>临时路线方案与临时队伍只对本次运行生效：不保存设置，按所选方案执行。</summary>
    [Fact]
    public async Task Route_UsesTemporaryOptionAndTeamWithoutSaving()
    {
        // 1. 找到有两套方案的“琉璃袋”，选只有 2 个的方案
        var result = await _capability.SearchAsync("琉璃袋", null, 20, CancellationToken.None);
        var item = Assert.Single(result.Items);
        Assert.Equal(2, item.RouteOptions.Count);
        var option = item.RouteOptions.Single(route => route.Count == 2);

        // 2. 没有保存任何队伍与方案时，用临时方案和当前队伍运行成功
        var started = await _capability.StartAsync(new BgiQuickRunStartRequest
        {
            ItemKey = item.Key,
            RouteOption = option.Key,
            Team = new BgiQuickRunTeamChoiceDto { Mode = "Current" }
        }, CancellationToken.None);
        await _environment.Tasks.WaitForCompletionAsync(started.RunId).WaitAsync(TimeSpan.FromSeconds(20));
        var run = await _capability.GetRunAsync(started.RunId, CancellationToken.None);
        Assert.Equal(("Completed", 1, 1), (run.State, run.Finished, run.Total));
        Assert.Contains(_environment.Executor.Executed, task => task.Name.Contains("2个"));

        // 3. 已保存的设置没有被临时选择修改
        var saved = Service.GetEntry(Service.Index.Find(item.Key)!);
        Assert.Null(saved.RouteOption);
        Assert.Null(saved.Team);
        Assert.Null(Service.Settings.Teams.Collect);
    }

    /// <summary>临时参数只合并到本次运行：脚本设置为脚本设置，不写回已保存的参数，值为 null 时移除该项。</summary>
    [Fact]
    public async Task Script_AppliesTemporaryParametersWithoutSaving()
    {
        var result = await _capability.SearchAsync(null, "Scripts", 20, CancellationToken.None);
        var script = Assert.Single(result.Items);
        await Service.UpdateAsync(settings => settings.GetOrAddEntry(script.Key).Parameters = JObject.Parse("""{"count":1,"keep":true}"""));

        using var document = System.Text.Json.JsonDocument.Parse("""{"count":2,"keep":null,"nested":{"a":1}}""");
        var started = await _capability.StartAsync(new BgiQuickRunStartRequest
        {
            ItemKey = script.Key,
            Parameters = document.RootElement.Clone()
        }, CancellationToken.None);
        await _environment.Tasks.WaitForCompletionAsync(started.RunId).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal("Completed", (await _capability.GetRunAsync(started.RunId, CancellationToken.None)).State);

        var executed = Assert.Single(_environment.Executor.Executed);
        var settings = Assert.IsType<JObject>(executed.Parameters["settings"]);
        Assert.Equal(2, settings.Value<int>("count"));
        Assert.Equal(1, settings["nested"]!["a"]!.Value<int>());
        Assert.Null(settings["keep"]);

        var saved = Service.GetEntry(Service.Index.Find(script.Key)!);
        Assert.Equal("""{"count":1,"keep":true}""", saved.Parameters?.ToString(Newtonsoft.Json.Formatting.None));
    }

    /// <summary>临时选择不合法时拒绝提交：未知方案、方案用于非路线、脚本指定队伍、队伍来源不匹配、参数不是对象、覆盖由条目决定的目标。</summary>
    [Fact]
    public async Task Start_RejectsInvalidTemporaryOptions()
    {
        var route = Assert.Single((await _capability.SearchAsync("琉璃袋", null, 20, CancellationToken.None)).Items);
        var script = Assert.Single((await _capability.SearchAsync(null, "Scripts", 20, CancellationToken.None)).Items);

        // 1. 未知路线方案、方案用于非路线
        var unknownRoute = await AssertErrorAsync(() => _capability.StartAsync(new BgiQuickRunStartRequest
        {
            ItemKey = route.Key, RouteOption = "missing"
        }, CancellationToken.None), BgiExternalErrorCodes.InvalidRequest);
        Assert.Contains("没有路线方案", unknownRoute.Message);
        var scriptRoute = await AssertErrorAsync(() => _capability.StartAsync(new BgiQuickRunStartRequest
        {
            ItemKey = script.Key, RouteOption = "missing"
        }, CancellationToken.None), BgiExternalErrorCodes.InvalidRequest);
        Assert.Contains("不是路线", scriptRoute.Message);

        // 2. 队伍：脚本不接受、来源未知、来源与队伍 ID 不匹配、队伍不存在
        var scriptTeam = await AssertErrorAsync(() => _capability.StartAsync(new BgiQuickRunStartRequest
        {
            ItemKey = script.Key, Team = new BgiQuickRunTeamChoiceDto { Mode = "Current" }
        }, CancellationToken.None), BgiExternalErrorCodes.InvalidRequest);
        Assert.Contains("脚本设置里决定队伍", scriptTeam.Message);
        var unknownMode = await AssertErrorAsync(() => _capability.StartAsync(new BgiQuickRunStartRequest
        {
            ItemKey = route.Key, Team = new BgiQuickRunTeamChoiceDto { Mode = "Bogus" }
        }, CancellationToken.None), BgiExternalErrorCodes.InvalidRequest);
        Assert.Contains("未知的队伍来源", unknownMode.Message);
        var mismatch = await AssertErrorAsync(() => _capability.StartAsync(new BgiQuickRunStartRequest
        {
            ItemKey = route.Key, Team = new BgiQuickRunTeamChoiceDto { Mode = "Current", TeamId = "x" }
        }, CancellationToken.None), BgiExternalErrorCodes.InvalidRequest);
        Assert.Contains("只有 mode=Team", mismatch.Message);
        var missingTeam = await AssertErrorAsync(() => _capability.StartAsync(new BgiQuickRunStartRequest
        {
            ItemKey = route.Key, Team = new BgiQuickRunTeamChoiceDto { Mode = "Team", TeamId = "missing" }
        }, CancellationToken.None), BgiExternalErrorCodes.InvalidRequest);
        Assert.Contains("不存在", missingTeam.Message);

        // 3. 参数：必须是对象，路线没有可覆盖的参数
        using var array = System.Text.Json.JsonDocument.Parse("[]");
        var notObject = await AssertErrorAsync(() => _capability.StartAsync(new BgiQuickRunStartRequest
        {
            ItemKey = route.Key, Parameters = array.RootElement.Clone()
        }, CancellationToken.None), BgiExternalErrorCodes.InvalidRequest);
        Assert.Contains("必须是 JSON 对象", notObject.Message);
        using var empty = System.Text.Json.JsonDocument.Parse("{}");
        var routeParameters = await AssertErrorAsync(() => _capability.StartAsync(new BgiQuickRunStartRequest
        {
            ItemKey = route.Key, Parameters = empty.RootElement.Clone()
        }, CancellationToken.None), BgiExternalErrorCodes.InvalidRequest);
        Assert.Contains("没有可以临时覆盖的参数", routeParameters.Message);

        // 4. 秘境和首领：不能覆盖目标；临时队伍写入战斗设置
        var boss = new QuickRunItem { Kind = QuickRunItemKind.Boss, Key = "boss:测试首领", Name = "测试首领", Target = "测试首领" };
        var target = await Assert.ThrowsAsync<InvalidOperationException>(() => Service.PrepareAsync(boss,
            new QuickRunOptions(Parameters: JObject.Parse("""{"boss_name":"别的首领"}""")), CancellationToken.None));
        Assert.Contains("由条目决定", target.Message);

        var current = await Service.PrepareAsync(boss, new QuickRunOptions(Team: new QuickRunTeamChoice(QuickRunTeamMode.Current)),
            CancellationToken.None);
        Assert.Equal("", current.Plan!.RootTask.Children[0].Parameters["combat"]!.Value<string>("party_name"));
        var defaultTeam = await Service.PrepareAsync(boss, new QuickRunOptions(Team: new QuickRunTeamChoice(QuickRunTeamMode.Team)),
            CancellationToken.None);
        Assert.Equal(Service.Teams.DefaultTeamId,
            defaultTeam.Plan!.RootTask.Children[0].Parameters["combat"]!.Value<string>("team_id"));
    }

    /// <summary>仓库同步：只同步启用的远程仓库，单个失败不影响其他仓库，完成后重建索引。</summary>
    [Fact]
    public async Task Repositories_SyncsRemotesAndReportsFailures()
    {
        // 1. 增加一个第三方远程仓库；本地引用不参与同步
        var store = _environment.Resources.Repositories;
        var thirdParty = await store.AddRemoteRepositoryAsync("第三方", "https://example.com/repo.git");
        var called = new List<string>();
        Service.UpdateRepositoryAsync = (repository, _) =>
        {
            called.Add(repository.Id);
            return repository.Id == thirdParty.Id
                ? Task.FromException<bool>(new IOException("网络不可用"))
                : Task.FromResult(true);
        };

        // 2. 同步：官方仓库成功，第三方失败，本地仓库跳过
        var result = await _capability.SyncRepositoriesAsync(CancellationToken.None);
        Assert.Equal((2, 1, true), (result.Total, result.Updated, result.HasRepository));
        var failure = Assert.Single(result.Failures);
        Assert.Equal((thirdParty.Id, "第三方", "网络不可用"), (failure.Id, failure.Name, failure.Message));
        Assert.Contains("official", called);
        Assert.Contains(thirdParty.Id, called);
        Assert.DoesNotContain(called, id => id != "official" && id != thirdParty.Id);
        Assert.True(Service.IsIndexReady);
    }

    /// <summary>批量提交：逐项提交，失败项返回稳定错误码与原因，成功项返回运行 ID；空列表与超过上限被拒绝。</summary>
    [Fact]
    public async Task Batch_SubmitsItemsAndReportsFailures()
    {
        await Service.UpdateAsync(settings => settings.Teams.Collect = new QuickRunTeamChoice(QuickRunTeamMode.Current));

        // 1. 一项成功、一项条目不存在、一项缺少特定角色队伍
        var result = await _capability.StartBatchAsync(new BgiQuickRunBatchStartRequest
        {
            Runs =
            [
                new BgiQuickRunStartRequest { ItemKey = "specialty:幽光星星", SkipsCharacterRoutes = true },
                new BgiQuickRunStartRequest { ItemKey = "specialty:不存在" },
                new BgiQuickRunStartRequest { ItemKey = "specialty:幽光星星" }
            ]
        }, CancellationToken.None);
        Assert.Equal((3, 1, 2), (result.Total, result.Succeeded, result.Failed));
        Assert.Equal([0, 1, 2], result.Results.Select(item => item.Index).ToArray());

        var ok = result.Results[0];
        Assert.True(ok.Ok);
        Assert.Equal("幽光星星", ok.Name);
        Assert.NotNull(ok.RunId);
        Assert.Null(ok.Code);
        var missing = result.Results[1];
        Assert.Equal((false, "specialty:不存在", BgiExternalErrorCodes.ItemNotFound),
            (missing.Ok, missing.ItemKey, missing.Code));
        Assert.NotNull(missing.Error);
        var gap = result.Results[2];
        Assert.Equal((false, BgiExternalErrorCodes.QuickRunTeamMissing), (gap.Ok, gap.Code));

        // 2. 成功的项可以等待结束
        var run = await _capability.WaitForRunAsync(ok.RunId!, 30, CancellationToken.None);
        Assert.Equal("Completed", run.State);

        // 3. 空列表与超过上限被拒绝
        await AssertErrorAsync(() => _capability.StartBatchAsync(new BgiQuickRunBatchStartRequest(), CancellationToken.None),
            BgiExternalErrorCodes.InvalidRequest);
        await AssertErrorAsync(() => _capability.StartBatchAsync(new BgiQuickRunBatchStartRequest
        {
            Runs = Enumerable.Range(0, 51).Select(_ => new BgiQuickRunStartRequest { ItemKey = "specialty:幽光星星" }).ToArray()
        }, CancellationToken.None), BgiExternalErrorCodes.InvalidRequest);
    }

    /// <summary>OpenAPI 描述是合法 JSON，覆盖全部 HTTP 路由且服务地址使用当前端口。</summary>
    [Fact]
    public void OpenApi_DescribesAllRoutes()
    {
        var document = System.Text.Json.Nodes.JsonNode.Parse(BgiOpenApiDocument.Build(30648, "1.2.3"));
        Assert.NotNull(document);
        Assert.Equal("3.0.3", document["openapi"]!.GetValue<string>());
        Assert.Equal("http://127.0.0.1:30648", document["servers"]![0]!["url"]!.GetValue<string>());
        Assert.Equal("1.2.3", document["info"]!["version"]!.GetValue<string>());

        var paths = document["paths"]!.AsObject();
        var expected = new Dictionary<string, string[]>
        {
            ["/api/v1/health"] = ["get"],
            ["/api/v1/version"] = ["get"],
            ["/api/v1/openapi.json"] = ["get"],
            ["/api/v1/quick-run/items"] = ["get"],
            ["/api/v1/quick-run/runs"] = ["get", "post"],
            ["/api/v1/quick-run/runs/batch"] = ["post"],
            ["/api/v1/quick-run/teams"] = ["get", "put"],
            ["/api/v1/quick-run/repository/sync"] = ["post"],
            ["/api/v1/quick-run/runs/active"] = ["get"],
            ["/api/v1/quick-run/runs/{runId}"] = ["get"],
            ["/api/v1/quick-run/runs/{runId}/stop"] = ["post"],
            ["/api/v1/plans"] = ["get"],
            ["/api/v1/plans/{planId}"] = ["get"],
            ["/api/v1/plans/{planId}/preview"] = ["post"],
            ["/api/v1/plans/{planId}/runs"] = ["post"],
            ["/api/v1/runs/{runId}"] = ["get"],
            ["/api/v1/runs/{runId}/stop"] = ["post"],
            ["/api/v1/triggers/status"] = ["get"],
            ["/api/v1/plans/{planId}/triggers/{triggerId}/fire"] = ["post"]
        };
        Assert.Equal(expected.Keys.OrderBy(path => path), paths.Select(property => property.Key).OrderBy(path => path));
        foreach (var (path, methods) in expected)
        {
            var operations = paths[path]!.AsObject();
            Assert.Equal(methods.OrderBy(method => method), operations.Select(property => property.Key).OrderBy(method => method));
        }
    }

    /// <summary>断言抛出指定错误码的外部访问业务错误。</summary>
    private static async Task<BgiExternalException> AssertErrorAsync(Func<Task> action, string code)
    {
        var exception = await Assert.ThrowsAsync<BgiExternalException>(action);
        Assert.Equal(code, exception.Code);
        return exception;
    }

    /// <summary>等待条件成立，最多 20 秒。</summary>
    private static async Task<T> WaitUntilAsync<T>(Func<Task<T?>> condition) where T : class
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (true)
        {
            if (await condition() is { } value) return value;
            Assert.True(DateTime.UtcNow < deadline, "等待超时");
            await Task.Delay(20);
        }
    }
}
