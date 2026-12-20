using System.Collections.Specialized;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.AutoPathing.Model;
using BetterGenshinImpact.GameTask.SoloTask;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.QuickRun;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.View.Windows.Pulonia;
using BetterGenshinImpact.ViewModel.Combat;
using BetterGenshinImpact.ViewModel.Pages;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using BetterGenshinImpact.ViewModel.Pages.QuickRun;
using BetterGenshinImpact.ViewModel.SoloTaskSettings;
using Microsoft.Extensions.DependencyInjection;

namespace BetterGenshinImpact.UnitTest.Pulonia.QuickRun;

/// <summary>快速运行页面的操作流程：搜索、队伍引导、运行条、固定与移除、单项设置和队伍总览。</summary>
public sealed class QuickRunPageViewModelTests : IAsyncLifetime
{
    /// <summary>测试环境。</summary>
    private QuickRunTestEnvironment _environment = null!;

    /// <summary>被测页面。</summary>
    private QuickRunPageViewModel _page = null!;

    /// <summary>创建任务设置所用的容器。</summary>
    private ServiceProvider _services = null!;

    /// <summary>快速运行服务。</summary>
    private QuickRunService Service => _environment.Service;

    /// <summary>建立环境并打开页面。</summary>
    public async Task InitializeAsync()
    {
        ServerTimeHelper.Initialize(new ServerTimeProvider(TimeProvider.System, new AllConfig()));
        _environment = await QuickRunTestEnvironment.CreateAsync();
        var session = new PuloniaPlanEditingSession(_environment.Store, new PuloniaTaskClipboardService(), _environment.Tasks,
            _environment.Resources, _environment.Accounts);
        var teams = new CombatTeamService(session);
        _services = new ServiceCollection().AddSingleton<ICombatTeamService>(teams).BuildServiceProvider();
        _page = new QuickRunPageViewModel(Service, _environment.Tasks, session, _environment.Store,
            new SoloTaskRegistry([typeof(SoloTaskRegistry).Assembly]), teams, services: _services);
        await _page.OnNavigatedToAsync();
        Assert.Equal(string.Empty, _page.Message);
    }

    /// <summary>离开页面并清理。</summary>
    public async Task DisposeAsync()
    {
        await _page.OnNavigatedFromAsync();
        await _environment.DisposeAsync();
        await _services.DisposeAsync();
    }

    /// <summary>
    /// 从没设置过队伍开始：搜索后按 Enter，先说明有路线需要纳西妲，跳过后再选采集队伍，保存后直接运行；
    /// 队伍登记到战斗队伍目录，结束后显示结果并留在首页。
    /// </summary>
    [Fact]
    public async Task FirstRun_GuidesTeamsThenRuns()
    {
        Assert.True(_page is { IsHomeVisible: true, IsTeamSetupVisible: true, IsRecentEmpty: true, HasRunBar: false });

        // 1. 搜索特产：第一行就是它，列出谁需要它
        await SearchAsync("幽光星星");
        var row = Assert.IsType<QuickRunItemRowViewModel>(_page.SelectedResult);
        Assert.Equal(("幽光星星", "枫丹特产 · 还没选队伍", "可跑 3 条，约 12 个", "运行"), (row.Name, row.Description, row.StatusText, row.ActionText));
        Assert.Contains("那维莱特", row.Users);

        // 2. 需要特定角色：可以只跳过那一条
        await _page.ActivateSelectionCommand.ExecuteAsync(null);
        var guide = Assert.IsType<QuickRunTeamGuideViewModel>(_page.Panel);
        Assert.True(_page.IsPanelOpen && guide is { IsCharacterGap: true, CanSkip: true, IsCombatGap: false });
        Assert.Equal("跳过这 1 条，只跑其余 2 条", guide.SkipText);
        guide.IsSkipping = true;
        await guide.SaveAndRunCommand.ExecuteAsync(null);

        // 3. 接着选择采集队伍；没有填写时不能继续
        guide = Assert.IsType<QuickRunTeamGuideViewModel>(_page.Panel);
        Assert.False(guide.IsCharacterGap);
        await guide.SaveAndRunCommand.ExecuteAsync(null);
        Assert.NotEqual(string.Empty, guide.Message);
        guide.Team.PartyName = "采集队";
        await guide.SaveAndRunCommand.ExecuteAsync(null);
        Assert.False(_page.IsPanelOpen);
        await WaitForRunAsync();

        // 4. 按选择的队伍运行了两条路线，运行条说明结果
        Assert.Equal(["采集队", "采集队"], _environment.Executor.Executed.Select(task => (string?)task.Parameters["party_name"]));
        Assert.Equal(("完成：幽光星星", "ready", true, false), (_page.RunBar!.Title, _page.RunBar.StateKind, _page.RunBar.IsFinished, _page.RunBar.CanRerun));
        Assert.StartsWith("跑完 2 条路线，约 8 个，用时 ", _page.RunBar.Run.Detail);
        Assert.Equal("可跑 1/3 条，约 4 个", row.StatusText);

        // 5. 队伍登记为战斗队伍，打秘境用的队伍还没有选
        var team = (await _environment.Store.LoadCombatTeamsAsync()).Teams.Single(item => item.Setup.PartyName == "采集队");
        Assert.Equal(new QuickRunTeamChoice(QuickRunTeamMode.Team, team.Id), Service.Settings.Teams.Collect);
        Assert.Equal((true, "采集队", "还没选"), (_page.IsTeamSetupVisible, _page.CollectTeamText, _page.CombatTeamText));
        await _page.UseCurrentTeamCommand.ExecuteAsync(null);
        Assert.Equal((false, "采集队"), (_page.IsTeamSetupVisible, _page.CollectTeamText));
        Assert.Equal("幽光星星", Assert.Single(_page.RecentRows).Name);
    }

    /// <summary>搜索角色直接带出素材，武器名也能搜；方向键移动选择，分类再点一次回到首页。</summary>
    [Fact]
    public async Task Search_ListsMaterialsOfCharacterAndWeapon()
    {
        await SearchAsync("那维");
        var header = Assert.IsType<QuickRunHeaderRowViewModel>(_page.SelectedResult);
        Assert.Equal("那维莱特", header.Name);
        var materials = _page.Results.OfType<QuickRunItemRowViewModel>().Where(row => row.IsIndented).ToArray();
        Assert.Contains(materials, row => row.Name == "幽光星星");
        Assert.Contains(materials, row => row.Name == "千年珍珠骏麟");
        _page.MoveSelectionCommand.Execute("1");
        Assert.Same(materials[0], _page.SelectedResult);
        _page.MoveSelectionCommand.Execute("-5");
        Assert.Same(header, _page.SelectedResult);

        // 角色页记住选过的武器，再次打开时沿用
        await _page.ActivateSelectionCommand.ExecuteAsync(null);
        Assert.True(_page is { IsCharacterVisible: true, IsListVisible: false });
        _page.Character!.SelectedWeapon = _page.Character.Weapons.Single(weapon => weapon.Name == "万世流涌大典");
        Assert.NotEmpty(_page.Character.WeaponRows);
        await WaitUntilAsync(() => Service.Settings.Characters.ContainsKey("那维莱特"));
        _page.CloseCharacterCommand.Execute(null);
        _page.OpenCharacterByNameCommand.Execute("那维莱特");
        Assert.Equal("万世流涌大典", _page.Character.SelectedWeapon.Name);
        _page.CloseCharacterCommand.Execute(null);

        await SearchAsync("万世流涌");
        Assert.Equal("万世流涌大典", Assert.IsType<QuickRunHeaderRowViewModel>(_page.Results[0]).Name);
        Assert.Contains(_page.Results.OfType<QuickRunItemRowViewModel>(), row => row.IsIndented);

        // 浏览分类时不预先选中，避免误按 Enter 运行
        var category = _page.Categories.Single(item => item.Category == QuickRunCategory.Specialties);
        _page.SelectCategoryCommand.Execute(category);
        Assert.Equal((true, string.Empty, null), (category.IsSelected, _page.SearchText, _page.SelectedResult));
        Assert.Contains(_page.Results, row => row.Name == "琉璃袋");
        _page.SelectCategoryCommand.Execute(category);
        Assert.True(_page.IsHomeVisible);

        // 首页只隐藏结果，方向键和 Enter 不会操作看不见的行
        _page.MoveSelectionCommand.Execute("1");
        Assert.Null(_page.SelectedResult);
    }

    /// <summary>切换内容时原位更新，从不清空列表，界面才能沿用已经建立的行；放进列表的行已经算好状态。</summary>
    [Fact]
    public void Browse_UpdatesResultsInPlace()
    {
        var actions = new List<NotifyCollectionChangedAction>();
        _page.Results.CollectionChanged += (_, e) =>
        {
            actions.Add(e.Action);
            foreach (var row in e.NewItems?.OfType<QuickRunItemRowViewModel>() ?? []) Assert.NotEmpty(row.Description);
        };
        foreach (var category in _page.Categories)
        {
            _page.SelectCategoryCommand.Execute(category);
            Assert.Equal(Service.Index.Browse(category.Category).Select(result => result.Item?.Name ?? result.Character?.Name ?? result.Weapon!.Name),
                _page.Results.Select(row => row.Name));
        }

        Assert.DoesNotContain(NotifyCollectionChangedAction.Reset, actions);
        Assert.Contains(NotifyCollectionChangedAction.Replace, actions);
    }

    /// <summary>导航控件和 Loaded 都会通知进入页面，同一次进入只加载一遍；离开后再进入重新读取。</summary>
    [Fact]
    public async Task Open_LoadsOncePerVisit()
    {
        var index = Service.Index;
        await _page.OpenPageCommand.ExecuteAsync(null);
        Assert.Same(index, Service.Index);
        await _page.OnNavigatedFromAsync();
        await _page.OpenPageCommand.ExecuteAsync(null);
        Assert.NotSame(index, Service.Index);
    }

    /// <summary>没刷新时确认一次仍可运行；固定的排在最前，从首页移除后设置保留。</summary>
    [Fact]
    public async Task Recent_ConfirmsPinsAndRemoves()
    {
        await Service.UpdateAsync(settings =>
        {
            settings.Teams.Collect = new QuickRunTeamChoice(QuickRunTeamMode.Current);
            settings.Teams.Characters[QuickRunNeeds.Nahida] = new QuickRunTeamChoice(QuickRunTeamMode.Current);
        });
        foreach (var name in (string[])["琉璃袋", "幽光星星"])
        {
            await SearchAsync(name);
            await _page.ActivateSelectionCommand.ExecuteAsync(null);
            await WaitForRunAsync();
        }

        // 1. 最近运行的在前；全部没刷新，展开确认后再次运行
        Assert.Equal(["幽光星星", "琉璃袋"], _page.RecentRows.Select(row => row.Name));
        var row = _page.RecentRows[1];
        Assert.Equal(QuickRunRowAction.Confirm, row.Action);
        await _page.ActivateRowCommand.ExecuteAsync(row);
        Assert.True(row.IsConfirming && row.ConfirmText.Length > 0);
        var count = _environment.Executor.Executed.Count;
        await _page.ConfirmRunCommand.ExecuteAsync(row);
        await WaitForRunAsync();
        Assert.Equal(count + 1, _environment.Executor.Executed.Count);
        Assert.Equal(["琉璃袋", "幽光星星"], _page.RecentRows.Select(item => item.Name));

        // 2. 固定与移除
        await _page.TogglePinCommand.ExecuteAsync(_page.RecentRows[1]);
        Assert.Equal([("幽光星星", true), ("琉璃袋", false)], _page.RecentRows.Select(item => (item.Name, item.IsPinned)));
        await _page.RemoveRecentCommand.ExecuteAsync(_page.RecentRows[0]);
        Assert.Equal("琉璃袋", Assert.Single(_page.RecentRows).Name);
    }

    /// <summary>运行中可以停止，后面提交的排队；缺少角色和切换队伍失败时说明原因并可以改队伍。</summary>
    [Fact]
    public async Task RunBar_ShowsProgressAndTeamProblems()
    {
        await Service.UpdateAsync(settings =>
        {
            settings.Teams.Collect = new QuickRunTeamChoice(QuickRunTeamMode.Current);
            settings.Teams.Characters[QuickRunNeeds.Nahida] = new QuickRunTeamChoice(QuickRunTeamMode.Current);
        });
        var executor = _environment.Executor;
        var gate = new TaskCompletionSource();
        executor.Gate = gate.Task;

        // 1. 运行中与排队
        await SearchAsync("幽光星星");
        var first = (QuickRunItemRowViewModel)_page.SelectedResult!;
        await _page.ActivateRowCommand.ExecuteAsync(first);
        await WaitUntilAsync(async () =>
        {
            await _page.RefreshRunsAsync();
            return _page.RunBar is { Run: { State: QuickRunRunState.Running, Detail: var detail } } && detail.StartsWith("第 1/3 条");
        });
        Assert.Equal(("运行中 1/3 条", "停止"), (first.StatusText, first.ActionText));
        await SearchAsync("琉璃袋");
        var second = (QuickRunItemRowViewModel)_page.SelectedResult!;
        await _page.ActivateRowCommand.ExecuteAsync(second);
        Assert.Equal(("正在运行：幽光星星", "后面还有 1 项排队"), (_page.RunBar!.Title, _page.RunBar.QueueText));
        Assert.Equal(("排队中", "取消"), (second.StatusText, second.ActionText));

        // 2. 取消排队，再停止正在执行的
        await _page.ActivateRowCommand.ExecuteAsync(second);
        await WaitUntilAsync(async () =>
        {
            await _page.RefreshRunsAsync();
            return _page.RunBar!.QueueText.Length == 0;
        });
        await _page.StopShownRunCommand.ExecuteAsync(null);
        await WaitForRunAsync();
        Assert.Equal(("已停止：幽光星星", true), (_page.RunBar!.Title, _page.RunBar.CanRerun));

        // 3. 缺少角色：只有那一条没有执行
        executor.Gate = Task.CompletedTask;
        executor.Result = task => task.Name.Contains("西")
            ? new PathingResult(false, 0, "队伍里没有纳西妲，没有执行这条路线。", reasonCode: PathingResult.ReasonCharacterMissing)
            : new PathingResult(true);
        await _page.RerunCommand.ExecuteAsync(null);
        await WaitForRunAsync();
        Assert.Equal(("队伍不对：幽光星星", "caution", true), (_page.RunBar!.Title, _page.RunBar.StateKind, _page.RunBar.CanChangeTeam));
        Assert.Equal("跑完 2 条，1 条没跑完：队伍里没有纳西妲，没有执行这条路线。", _page.RunBar.Run.Detail);

        // 4. 切换队伍失败：改队伍打开这一项的设置
        await Service.UpdateAsync(settings => settings.Entries["specialty:幽光星星"].IgnoresCooldown = true);
        executor.Result = _ => new PathingResult(false, 0, "切换队伍失败，无法执行路线。", reasonCode: PathingResult.ReasonPartySwitchFailed);
        await _page.RerunCommand.ExecuteAsync(null);
        await WaitForRunAsync();
        Assert.Equal("切换队伍失败。其余路线没有继续", _page.RunBar!.Run.Detail);
        await _page.EditShownRunCommand.ExecuteAsync(null);
        Assert.IsType<QuickRunRouteSettingsViewModel>(_page.Panel);
        _page.CloseRunBarCommand.Execute(null);
        Assert.False(_page.HasRunBar);
    }

    /// <summary>路线的单项设置立即保存，只影响这一项；恢复默认后沿用采集队伍。</summary>
    [Fact]
    public async Task RouteSettings_SaveImmediately()
    {
        await Service.UpdateAsync(settings => settings.Teams.Collect = new QuickRunTeamChoice(QuickRunTeamMode.Current));
        var item = Service.Index.Find("specialty:琉璃袋")!;
        await _page.OpenSettingsCommand.ExecuteAsync(new QuickRunItemRowViewModel(item));
        var panel = Assert.IsType<QuickRunRouteSettingsViewModel>(_page.Panel);
        Assert.Equal(("琉璃袋@甲", "1 条，约 9 个"), (panel.SelectedRoute!.Name, panel.SelectedRoute.Description));
        Assert.Equal("默认（当前队伍）", panel.Team.Selected!.Text);

        // 1. 换方案、没刷新也跑、单独使用一支队伍
        panel.SelectedRoute = panel.Routes.Single(route => route.Name == "琉璃袋@乙");
        panel.IgnoresCooldown = true;
        panel.Team.Selected = panel.Team.Options[^1];
        panel.Team.PartyName = "璃月队";
        await panel.SavePartyCommand.ExecuteAsync(null);
        Assert.Equal((string.Empty, false, "璃月队"), (panel.Message, panel.Team.IsEnteringName, panel.Team.Selected!.Text));
        var entry = Service.GetEntry(item);
        Assert.Equal((panel.SelectedRoute.Key, true), (entry.RouteOption, entry.IgnoresCooldown));
        Assert.Equal(QuickRunTeamMode.Current, Service.Settings.Teams.Collect!.Mode);

        // 2. 从面板运行：使用刚才的设置
        await panel.RunCommand.ExecuteAsync(null);
        await WaitForRunAsync();
        var task = Assert.Single(_environment.Executor.Executed);
        Assert.Equal(("01-琉璃袋-2个", "璃月队"), (task.Name, (string?)task.Parameters["party_name"]));

        // 3. 恢复默认，运行记录保留
        await panel.ResetCommand.ExecuteAsync(null);
        Assert.Equal(("琉璃袋@甲", false, "默认（当前队伍）"), (panel.SelectedRoute!.Name, panel.IgnoresCooldown, panel.Team.Selected!.Text));
        Assert.NotNull(Service.GetEntry(item).LastRunAt);
    }

    /// <summary>首领使用独立任务的设置，只保存改过的内容；恢复默认后清除。</summary>
    [Fact]
    public async Task BossSettings_SaveOnlyChanges()
    {
        var item = Service.Index.Find("boss:急冻树")!;
        await _page.OpenSettingsCommand.ExecuteAsync(new QuickRunItemRowViewModel(item));
        var panel = Assert.IsType<QuickRunSoloSettingsViewModel>(_page.Panel);
        Assert.False(panel.IsArtifactDomain);
        ((AutoBossSettingsViewModel)panel.Settings).ReturnToStatueAfterEachRound = true;
        await WaitUntilAsync(() => Service.GetEntry(item).Parameters is not null);
        Assert.Equal("return_to_statue_after_each_round", Assert.Single(Service.GetEntry(item).Parameters!.Properties()).Name);
        await panel.ResetCommand.ExecuteAsync(null);
        Assert.Null(Service.GetEntry(item).Parameters);
        Assert.False(((AutoBossSettingsViewModel)panel.Settings).ReturnToStatueAfterEachRound);
    }

    /// <summary>队伍总览：在任意一行填写的队伍，其余行都能选；打秘境的队伍写为全局默认战斗队伍。</summary>
    [Fact]
    public async Task TeamOverview_SavesPurposes()
    {
        _page.OpenTeamsCommand.Execute(null);
        var overview = Assert.IsType<QuickRunTeamOverviewViewModel>(_page.Panel);
        var (combat, collect) = (overview.Purposes[0], overview.Purposes[2]);
        Assert.Equal("还没选，运行时再问", combat.Team.Selected!.Text);

        combat.Team.Selected = combat.Team.Options[^1];
        combat.Team.PartyName = "国家队";
        await combat.SavePartyCommand.ExecuteAsync(null);
        Assert.Equal(("国家队", true), ((await _environment.Store.LoadCombatTeamsAsync()).DefaultTeam.Setup.PartyName, Service.TeamResolver.IsCombatReady));
        Assert.Equal("国家队", combat.Team.Selected!.Text);

        collect.Team.Selected = collect.Team.Options.Single(option => option.Text == "国家队");
        await WaitUntilAsync(() => Service.Settings.Teams.Collect is { Mode: QuickRunTeamMode.Team });
        var nahida = overview.Characters.Single(row => row.Character == QuickRunNeeds.Nahida);
        nahida.Team.Selected = nahida.Team.Options.Single(option => option.Text == "用当前队伍，不切换");
        await WaitUntilAsync(() => Service.Settings.Teams.Characters.ContainsKey(QuickRunNeeds.Nahida));
        await WaitUntilAsync(() => !ReferenceEquals(nahida.Team.Selected, null) && nahida.Team.Selected.Text == "用当前队伍，不切换");
        nahida.Team.Selected = nahida.Team.Options[0];
        await WaitUntilAsync(() => !Service.Settings.Teams.Characters.ContainsKey(QuickRunNeeds.Nahida));
        _page.ClosePanelCommand.Execute(null);
        Assert.False(_page.IsTeamSetupVisible);
    }

    /// <summary>输入搜索文字并等待结果。</summary>
    private async Task SearchAsync(string text)
    {
        _page.SearchText = text;
        await WaitUntilAsync(() => _page.ResultsKey == text);
    }

    /// <summary>等待正在进行的运行全部结束并刷新页面。</summary>
    private Task WaitForRunAsync() => WaitUntilAsync(async () =>
    {
        await _page.RefreshRunsAsync();
        return _page.RunBar is { IsFinished: true };
    });

    /// <summary>等待条件成立。</summary>
    private static Task WaitUntilAsync(Func<bool> condition) => WaitUntilAsync(() => Task.FromResult(condition()));

    /// <summary>等待条件成立，最多 20 秒。</summary>
    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "等待超时");
            await Task.Delay(20);
        }
    }
}
