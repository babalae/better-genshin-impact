using BetterGenshinImpact.Pulonia.QuickRun;
using BetterGenshinImpact.Service.ExternalAccess;
using BetterGenshinImpact.Service.ExternalAccess.Models;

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
        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            _capability.StartAsync(new BgiQuickRunStartRequest { ItemKey = "specialty:不存在" }, CancellationToken.None));

        var open = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _capability.StartAsync(new BgiQuickRunStartRequest { ItemKey = "solo:solo.auto_boss" }, CancellationToken.None));
        Assert.Contains("独立任务", open.Message);

        var gap = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _capability.StartAsync(new BgiQuickRunStartRequest { ItemKey = "specialty:幽光星星" }, CancellationToken.None));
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
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _capability.StartAsync(new BgiQuickRunStartRequest { ItemKey = "specialty:幽光星星" }, CancellationToken.None));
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

        await Assert.ThrowsAsync<KeyNotFoundException>(() => _capability.GetRunAsync("missing", CancellationToken.None));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => _capability.StopAsync("missing", CancellationToken.None));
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
        await Assert.ThrowsAsync<InvalidOperationException>(() => _capability.UpdateTeamAsync(new BgiQuickRunTeamUpdateRequest
        {
            Purpose = "Unknown", Mode = "Current"
        }, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _capability.UpdateTeamAsync(new BgiQuickRunTeamUpdateRequest
        {
            Purpose = "Characters", Character = "Fight", Mode = "Current"
        }, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _capability.UpdateTeamAsync(new BgiQuickRunTeamUpdateRequest
        {
            Purpose = "Collect", Mode = "Team", TeamId = "missing"
        }, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _capability.UpdateTeamAsync(new BgiQuickRunTeamUpdateRequest
        {
            Purpose = "Collect", Mode = "Condition"
        }, CancellationToken.None));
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
        await Assert.ThrowsAsync<KeyNotFoundException>(() => _capability.WaitForRunAsync("missing", 1, CancellationToken.None));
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
