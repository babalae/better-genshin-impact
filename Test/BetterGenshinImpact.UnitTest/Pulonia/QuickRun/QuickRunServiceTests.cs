using BetterGenshinImpact.GameTask.AutoPathing.Model;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.QuickRun;
using BetterGenshinImpact.Pulonia.Services;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.UnitTest.Pulonia.QuickRun;

/// <summary>快速运行的完整流程：检查队伍、提交不保存的计划、记录最近运行。使用临时目录和真实任务服务，不访问游戏。</summary>
public sealed class QuickRunServiceTests : IAsyncLifetime
{
    /// <summary>测试环境。</summary>
    private QuickRunTestEnvironment _environment = null!;

    /// <summary>计划与设置存储。</summary>
    private PuloniaTaskStore _store = null!;

    /// <summary>任务服务。</summary>
    private PuloniaTaskService _tasks = null!;

    /// <summary>被测服务。</summary>
    private QuickRunService _service = null!;

    /// <summary>受控的路线执行器。</summary>
    private QuickRunTestEnvironment.RouteExecutor _executor = null!;

    /// <summary>建立环境并读取设置和索引。</summary>
    public async Task InitializeAsync()
    {
        _environment = await QuickRunTestEnvironment.CreateAsync();
        (_store, _tasks, _service, _executor) = (_environment.Store, _environment.Tasks, _environment.Service, _environment.Executor);
        await _service.RefreshStateAsync();
        await _service.RefreshIndexAsync(updateCultivation: true);
    }

    /// <summary>停止服务并清理临时目录。</summary>
    public async Task DisposeAsync() => await _environment.DisposeAsync();

    /// <summary>
    /// 第一次采集：先要求选择需要特定角色的队伍；跳过那条路线后要求选择采集队伍；选好后直接运行，
    /// 不产生计划文件，历史归到快速运行，完成的路线进入 CD，条目记入最近运行。
    /// </summary>
    [Fact]
    public async Task Route_GuidesTeamThenRunsWithoutSavingPlan()
    {
        var item = _service.Index.Find("specialty:幽光星星")!;
        Assert.Equal("可跑 3 条，约 12 个", _service.GetStatus(item).Text);
        Assert.Equal("还没选队伍", _service.DescribeTeam(item));

        // 1. 路线正文里有一条需要纳西妲
        var check = await _service.PrepareAsync(item, new QuickRunOptions());
        Assert.Equal((null, QuickRunTeamGap.Characters, QuickRunNeeds.Nahida, 1, 3),
            (check.Plan, check.Gap, check.MissingCharacters, check.AffectedRoutes, check.TotalRoutes));

        // 2. 跳过它之后只缺采集队伍；选择当前队伍也算选过
        var skip = new QuickRunOptions(SkipsCharacterRoutes: true);
        Assert.Equal(QuickRunTeamGap.Collect, (await _service.PrepareAsync(item, skip)).Gap);
        await _service.UpdateAsync(settings => settings.Teams.Collect = new QuickRunTeamChoice(QuickRunTeamMode.Current));
        Assert.Equal("当前队伍", _service.DescribeTeam(item));

        // 3. 运行：只有两条路线，计划目录没有文件
        var run = await RunAsync(item, skip);
        Assert.Equal((PuloniaTaskRunStatus.Succeeded, PuloniaId.QuickRunPlanId, "幽光星星"), (run.Status, run.PlanId, run.PlanName));
        Assert.Equal(2, run.NodeResults.Count);
        Assert.Empty(await _store.ListPlansAsync());

        // 4. 最近运行与路线 CD
        await _service.RefreshStateAsync();
        Assert.NotNull(_service.Settings.Entries[item.Key].LastRunAt);
        Assert.Equal("可跑 1/3 条，约 4 个", _service.GetStatus(item).Text);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.PrepareAsync(item, skip));

        // 5. 指定过有纳西妲的队伍后，其余路线直接运行；已经采过的按 CD 跳过
        await _service.UpdateAsync(settings => settings.Teams.Characters[QuickRunNeeds.Nahida] = new QuickRunTeamChoice(QuickRunTeamMode.Current));
        run = await RunAsync(item, new QuickRunOptions());
        Assert.Equal([PuloniaTaskNodeStatus.Skipped, PuloniaTaskNodeStatus.Succeeded, PuloniaTaskNodeStatus.Skipped], run.NodeResults.Select(result => result.Status));

        // 6. 全部没刷新时仍可强行运行
        await _service.RefreshStateAsync();
        Assert.Equal(QuickRunAvailability.NeedsConfirm, _service.GetStatus(item).Availability);
        run = await RunAsync(item, new QuickRunOptions(IgnoresCooldown: true));
        Assert.All(run.NodeResults, result => Assert.Equal(PuloniaTaskNodeStatus.Succeeded, result.Status));
    }

    /// <summary>切换队伍失败时停止整个条目；队伍里缺少角色时只跳过那一条。失败原因保留在节点结果中。</summary>
    [Fact]
    public async Task Route_StopsOnPartySwitchFailureOnly()
    {
        var item = _service.Index.Find("specialty:幽光星星")!;
        await _service.UpdateAsync(settings => settings.GetOrAddEntry(item.Key).Team = new QuickRunTeamChoice(QuickRunTeamMode.Current));

        _executor.Result = _ => new PathingResult(false, 0, "队伍里没有纳西妲，没有执行这条路线。", reasonCode: PathingResult.ReasonCharacterMissing);
        var run = await RunAsync(item, new QuickRunOptions());
        Assert.Equal(3, run.NodeResults.Count);
        Assert.All(run.NodeResults, result => Assert.Equal((PathingResult.ReasonCharacterMissing, "队伍里没有纳西妲，没有执行这条路线。"), (result.ReasonCode, result.Message)));

        _executor.Result = _ => new PathingResult(false, 0, "切换队伍失败，无法执行路线。", reasonCode: PathingResult.ReasonPartySwitchFailed);
        run = await RunAsync(item, new QuickRunOptions());
        Assert.Equal(PuloniaTaskRunStatus.Failed, run.Status);
        Assert.Equal(PathingResult.ReasonPartySwitchFailed, Assert.Single(run.NodeResults).ReasonCode);
    }

    /// <summary>运行结束时日志窗口有一行结果：写明完成、因路线 CD 跳过和失败的条数与用时，没有全部完成时附上原因。</summary>
    [Fact]
    public async Task Run_LogsResultWhenFinished()
    {
        var item = _service.Index.Find("specialty:幽光星星")!;
        await _service.UpdateAsync(settings => settings.GetOrAddEntry(item.Key).Team = new QuickRunTeamChoice(QuickRunTeamMode.Current));

        // 1. 一条失败，其余继续
        _executor.Result = task => task.Name.StartsWith("02") ? new PathingResult(false, 0, "队伍里没有纳西妲，没有执行这条路线。",
            reasonCode: PathingResult.ReasonCharacterMissing) : new PathingResult(true);
        await RunAsync(item, new QuickRunOptions());
        var (level, text) = _environment.Logger.Entries[^1];
        Assert.Equal(LogLevel.Warning, level);
        Assert.Matches("^→ 幽光星星 没有全部完成：完成 2 条路线，失败 1 条，用时 0 分 \\d+ 秒。任务“.+”失败：队伍里没有纳西妲，没有执行这条路线。$", text);

        // 2. 再跑一次只补没完成的，已完成的因路线 CD 跳过
        _executor.Result = _ => new PathingResult(true);
        await RunAsync(item, new QuickRunOptions());
        (level, text) = _environment.Logger.Entries[^1];
        Assert.Equal(LogLevel.Information, level);
        Assert.Matches("^→ 幽光星星 运行完成：完成 1 条路线，因路线 CD 跳过 2 条，用时 0 分 \\d+ 秒$", text);
    }

    /// <summary>秘境和首领：默认战斗队伍没有填写也没有确认过时先询问，确认后生成计划。</summary>
    [Fact]
    public async Task Domain_AsksForCombatTeamOnce()
    {
        var item = _service.Index.Find("boss:急冻树")!;
        Assert.Equal(QuickRunTeamGap.Combat, (await _service.PrepareAsync(item, new QuickRunOptions())).Gap);
        await _service.UpdateAsync(settings => settings.Teams.IsCombatConfirmed = true);
        Assert.Equal("默认队伍（当前队伍）", _service.DescribeTeam(item));
        Assert.Equal("急冻树", (string?)(await _service.PrepareAsync(item, new QuickRunOptions())).Plan!.RootTask.Children[0].Parameters["boss_name"]);
        // 脚本在自己的设置里决定队伍，不询问
        var script = _service.Index.Search("示例脚本", _ => false)[0].Item!;
        Assert.Equal("javascript", (await _service.PrepareAsync(script, new QuickRunOptions())).Plan!.RootTask.Children[0].TaskType);
    }

    /// <summary>最近运行只保留规定条数，固定的不受影响；有设置的条目去掉运行时间后仍保留设置。快速运行的 ID 不能用于保存计划。</summary>
    [Fact]
    public async Task Store_TrimsRecentEntries()
    {
        var start = DateTimeOffset.Now.AddDays(-1);
        var settings = await _store.UpdateQuickRunAsync(value =>
        {
            for (var i = 0; i < QuickRunSettings.MaxRecentCount + 3; i++)
                value.GetOrAddEntry("food:" + i).LastRunAt = start.AddMinutes(i);
            value.Entries["food:0"].IsPinned = true;
            value.Entries["food:1"].RouteOption = "official/x";
            value.Characters["那维莱特"] = new QuickRunCharacterChoice { Weapon = "万世流涌大典" };
            value.Teams.Characters[QuickRunNeeds.Mining] = new QuickRunTeamChoice(QuickRunTeamMode.Team, "cbt_x");
        });
        var loaded = await _store.LoadQuickRunAsync();
        Assert.Equal(settings.Entries.Keys.Order(), loaded.Entries.Keys.Order());
        Assert.Equal(QuickRunSettings.MaxRecentCount, loaded.Entries.Values.Count(entry => entry is { IsPinned: false, LastRunAt: not null }));
        Assert.True(loaded.Entries["food:0"].IsPinned);
        Assert.Equal(("official/x", null), (loaded.Entries["food:1"].RouteOption, loaded.Entries["food:1"].LastRunAt));
        Assert.DoesNotContain("food:2", loaded.Entries.Keys);
        Assert.Equal("万世流涌大典", loaded.Characters["那维莱特"].Weapon);
        Assert.Equal("cbt_x", loaded.Teams.Characters[QuickRunNeeds.Mining].TeamId);

        await Assert.ThrowsAsync<InvalidDataException>(() => _store.SavePlanAsync(new PuloniaTaskPlan { Id = PuloniaId.QuickRunPlanId }));
    }

    /// <summary>检查之后窗口换了账号，运行仍记给检查时的账号；指定账号的服务不随窗口变化，也不会换成别的账号。</summary>
    [Fact]
    public async Task Account_StaysWhileWindowSwitches()
    {
        var accounts = await _store.LoadAccountSettingsAsync();
        accounts.Accounts.Add(new PuloniaGenshinAccountProfile { Name = "小号", Uid = "100000002" });
        await new PuloniaAccountService(_store, new PuloniaInstanceKeyProvider(PuloniaInstanceKey.Primary))
            .SaveAccountsAsync(accounts, new Dictionary<string, (string, string)>());
        var (first, second) = (accounts.Accounts[0].Id, accounts.Accounts[1].Id);
        var item = _service.Index.Find("specialty:幽光星星")!;
        await _service.UpdateAsync(settings => settings.Teams.Collect = new QuickRunTeamChoice(QuickRunTeamMode.Current));
        var preparation = await _service.PrepareAsync(item, new QuickRunOptions(SkipsCharacterRoutes: true));
        Assert.Equal((first, true), (preparation.AccountId, preparation.Plan is not null));
        var fixedService = _service.ForAccount(first);
        await fixedService.RefreshStateAsync();

        // 1. 页面换到小号之后才记录
        _environment.Configs.CurrentAccountId = second;
        await _service.RefreshStateAsync();
        await _service.RecordStartedAsync(preparation, "run_1");
        Assert.Empty(_service.Settings.Entries);
        Assert.Contains(item.Key, (await _store.LoadQuickRunAsync(accountId: first)).Entries.Keys);

        // 2. 指定了大号的服务仍然读写大号
        await fixedService.UpdateAsync(settings => settings.GetOrAddEntry(item.Key).IsPinned = true);
        Assert.True((await _store.LoadQuickRunAsync(accountId: first)).Entries[item.Key].IsPinned);
        Assert.Empty((await _store.LoadQuickRunAsync(accountId: second)).Entries);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => _service.ForAccount("acc_none").RefreshStateAsync());
    }

    /// <summary>检查、提交并等待一次运行结束。</summary>
    private async Task<PuloniaTaskRunView> RunAsync(QuickRunItem item, QuickRunOptions options)
    {
        var preparation = await _service.PrepareAsync(item, options);
        Assert.NotNull(preparation.Plan);
        var id = await _tasks.EnqueueAsync(PuloniaTaskRequest.CreateQuickRun(), transientPlan: preparation.Plan);
        await _service.RecordStartedAsync(preparation, id);
        return await _tasks.WaitForCompletionAsync(id).WaitAsync(TimeSpan.FromSeconds(20));
    }
}
