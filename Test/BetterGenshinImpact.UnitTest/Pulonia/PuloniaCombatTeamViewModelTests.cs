using BetterGenshinImpact.GameTask.AutoBoss;
using BetterGenshinImpact.GameTask.AutoDomain;
using BetterGenshinImpact.GameTask.AutoFight;
using BetterGenshinImpact.GameTask.AutoLeyLineOutcrop;
using BetterGenshinImpact.GameTask.Common.Combat;
using BetterGenshinImpact.GameTask.ResinPlan;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Pulonia.Executors;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service;
using BetterGenshinImpact.ViewModel.Combat;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using BetterGenshinImpact.ViewModel.SoloTaskSettings;
using BetterGenshinImpact.ViewModel.Windows.Pulonia;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.Pulonia;

/// <summary>战斗队伍界面状态：任务卡片、计划默认队伍、管理窗口、摘要与高级设置；不启动主程序，不打开窗口。</summary>
public sealed class PuloniaCombatTeamViewModelTests : IDisposable
{
    /// <summary>本测试独占的目录，不接触用户真实数据。</summary>
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bgi-" + ShortId.Create(null, 8));

    /// <summary>任务卡片：默认跟随计划，选择队伍后写引用，改回默认后清除；只有选择变化才通知宿主提交。</summary>
    [Fact]
    public void Entry_SelectsTeamsAndShowsEffectiveSetup()
    {
        var service = new FakeCombatTeamService();
        var entry = new CombatTeamEntryViewModel(AutoBossTask.CombatCapability, null, service);
        var edits = 0;
        entry.PropertyChanged += (_, e) => edits += e.PropertyName == nameof(entry.Value) ? 1 : 0;

        // 1. 默认：先取全局默认，计划有默认队伍后取计划的；显示变化不是用户输入
        Assert.Equal(("默认（主队）", "队伍：主力 · 策略：按队伍匹配"), (entry.SelectedText, entry.Summary));
        entry.SetPlanTeam(service.Electro.Id);
        Assert.Equal(("默认（雷抗队）", 0, false), (entry.SelectedText, edits, entry.HasChanges));

        // 2. 首领不支持自动连招：对应队伍置灰并说明原因
        var combo = entry.Options.Single(option => option.Header == "连招队");
        Assert.False(combo.IsEnabled);
        Assert.Contains("自动连招", combo.Hint);

        // 3. 选择队伍写引用，再次选择同一支不重复通知
        Choose(entry, "主队");
        Choose(entry, "主队");
        Assert.Equal((service.Main.Id, "主队", 1), (entry.Value!.Value<string>("team_id"), entry.SelectedText, edits));
        Assert.Equal("主队", entry.Options.Single(option => option.IsSelected).Header);

        // 4. 改回默认后与载入时相同，不再有变化
        Choose(entry, "默认（雷抗队）");
        Assert.Equal((true, false, 2), (entry.Value is null, entry.HasChanges, edits));
    }

    /// <summary>单独设置写入具体值并显示“编辑”；另存为战斗队伍后改为引用；取消时不变。</summary>
    [Fact]
    public void Entry_EditsCustomSetup()
    {
        var service = new FakeCombatTeamService();
        var entry = new CombatTeamEntryViewModel(AutoDomainTask.CombatCapability, null, service);
        entry.EditCommand.Execute(null);
        Assert.Null(entry.Value);
        // 初始内容为当前生效的设置
        Assert.Equal("主力", service.LastEdited!.PartyName);

        service.EditResult = new CombatSetupEditResult(new CombatSetup { PartyName = "单独队" }, null);
        entry.EditCommand.Execute(null);
        Assert.Equal((true, "单独设置", "单独队"), (entry.IsCustom, entry.SelectedText, entry.Value!.Value<string>("party_name")));
        Assert.Contains("单独队", entry.Summary);

        service.EditResult = new CombatSetupEditResult(new CombatSetup(), service.Electro.Id);
        entry.EditCommand.Execute(null);
        Assert.Equal((false, "雷抗队"), (entry.IsCustom, entry.SelectedText));
    }

    /// <summary>引用的队伍不存在、默认队伍的策略不受支持、策略文件不存在时在卡片内说明；没有目录时不误报。</summary>
    [Fact]
    public void Entry_WarnsWhenSetupCannotRun()
    {
        var service = new FakeCombatTeamService();
        var missing = new CombatTeamEntryViewModel(AutoBossTask.CombatCapability, PuloniaCombatTeamResolver.CreateReference("cbt_missing"), service);
        Assert.Equal((CombatTeamText.Missing, "选择的战斗队伍已不存在，请重新选择。"), (missing.SelectedText, missing.Warning));

        var unsupported = new CombatTeamEntryViewModel(AutoBossTask.CombatCapability, null, service);
        unsupported.SetPlanTeam(service.Combo.Id);
        Assert.Contains("自动连招", unsupported.Warning);

        var noFile = new CombatTeamEntryViewModel(AutoBossTask.CombatCapability, new JObject { ["strategy"] = "没有这个策略文件" }, service);
        Assert.Contains("战斗策略不存在", noFile.Warning);

        var offline = new CombatTeamEntryViewModel(AutoBossTask.CombatCapability, PuloniaCombatTeamResolver.CreateReference("cbt_any"), null);
        Assert.Equal((false, false, "已指定"), (offline.HasWarning, offline.CanSelect, offline.SelectedText));
    }

    /// <summary>地脉花设置页：好感队要求战斗队伍填写队伍名；从指定队伍改回默认时写入 null，覆盖节点原来的选择。</summary>
    [Fact]
    public void LeyLineSettings_CheckFriendshipTeamAndWriteChanges()
    {
        var service = new FakeCombatTeamService();
        var original = new JObject
        {
            ["combat"] = PuloniaCombatTeamResolver.CreateReference(service.Unnamed.Id), ["country"] = "蒙德", ["ley_line_outcrop_type"] = "启示之花"
        };
        var settings = new AutoLeyLineOutcropSettingsViewModel(original, null, service);
        var edits = 0;
        settings.Edited += (_, _) => edits++;
        settings.SetPlanCombatTeam(service.Main.Id);
        Assert.Equal(0, edits);
        Assert.False(settings.CombatTeam!.HasWarning);

        // “当前队伍”没有填写队伍名，领奖后无法切回
        settings.FriendshipTeam = "好感";
        Assert.Equal((AutoLeyLineOutcropSettingsViewModel.FriendshipTeamHint, 1), (settings.CombatTeam.Warning, edits));
        Choose(settings.CombatTeam, "默认（主队）");
        Assert.Equal((false, 2), (settings.CombatTeam.HasWarning, edits));

        var changes = new JObject();
        settings.CollectChanges(changes);
        Assert.Equal((JTokenType.Null, "好感"), (changes["combat"]!.Type, changes.Value<string>("friendship_team")));
        Assert.Equal(2, changes.Count);
    }

    /// <summary>体力计划子任务：弹窗修改战斗队伍后整体写回子任务参数；摘要显示实际使用的队伍。</summary>
    [Fact]
    public void ResinPlanSubTask_WritesCombatTeam()
    {
        var service = new FakeCombatTeamService();
        var schema = (JObject)PuloniaSoloTestDefinitions.ResinPlan().ParameterSchema.SelectToken("properties.ley_line.properties.param")!;
        var parameters = new JObject
        {
            ["combat"] = PuloniaCombatTeamResolver.CreateReference(service.Unnamed.Id), ["country"] = "蒙德", ["friendship_team"] = ""
        };
        var dialog = new ResinPlanSubTaskSettingsViewModel(ResinPlanSubTaskSpec.LeyLine, schema, parameters, null, service, service.Main.Id);
        var team = dialog.Fields.Single(field => field.IsCombatTeam);
        Assert.Empty(team.Children);
        dialog.Fields.Single(field => field.Name == "friendship_team").TextValue = "好感";
        Assert.Null(dialog.TryBuild());
        Assert.Contains(AutoLeyLineOutcropSettingsViewModel.FriendshipTeamHint, dialog.ValidationMessage);
        Choose(team.CombatTeam!, "默认（主队）");
        var result = dialog.TryBuild();
        Assert.Equal((JTokenType.Null, "好感", "蒙德"), (result!["combat"]!.Type, result.Value<string>("friendship_team"), result.Value<string>("country")));

        var plan = new ResinPlanSettingsViewModel(new JObject
        {
            ["boss"] = new JObject { ["enabled"] = true, ["param"] = new JObject { ["combat"] = PuloniaCombatTeamResolver.CreateReference(service.Electro.Id) } }
        }, null, null, null, service);
        var edits = 0;
        plan.Edited += (_, _) => edits++;
        plan.SetPlanCombatTeam(service.Main.Id);
        Assert.Equal(("战斗队伍：雷抗队", "战斗队伍：主队（默认）", 0), (plan.Boss.Summary, plan.Domain.Summary, edits));
    }

    /// <summary>执行记录中的来源按界面文字显示；队伍名可以包含斜杠，其他来源不受影响。</summary>
    [Theory]
    [InlineData("combat_team/plan/主队", "主队，来自计划默认")]
    [InlineData("combat_team/global/甲/乙", "甲/乙，来自全局默认")]
    [InlineData("combat_team/task/雷抗队", "雷抗队，由本任务选择")]
    [InlineData("combat_team/custom", "本任务单独设置")]
    [InlineData("node_parameters", null)]
    public void RecordedSource_IsReadable(string source, string? expected)
        => Assert.Equal(expected, CombatTeamText.DescribeRecordedSource(source));

    /// <summary>计划默认战斗队伍：有战斗任务才显示，选择后可以撤销，任务摘要和有效参数来源随之变化。</summary>
    [Fact]
    public async Task DefaultTeam_IsUndoableAndRefreshesSummaries()
    {
        using var store = new PuloniaTaskStore(_directory);
        var (session, main, electro) = await CreateSessionAsync(store);
        var document = session.CreateOneDragonConfiguration("一条龙");
        var selector = new PuloniaDefaultCombatTeamViewModel(null);
        selector.SetDocument(document);
        Assert.Equal((true, $"全局默认（{main.Name}）"), (selector.IsVisible, selector.SelectedText));

        var boss = document.InsertNode(new PuloniaTask { Name = "首领", TaskType = PuloniaSoloTaskExecutor.ToTaskType(AutoBossTask.TaskId) }, document.RootNode, 0);
        Assert.Contains($"战斗队伍：{main.Name}（默认）", document.GetOneDragonConfigurationSummary(boss));
        selector.Options.Single(option => option.Header == electro.Name).Command!.Execute(null);
        Assert.Equal((electro.Id, electro.Name), (document.CombatTeamId, selector.SelectedText));
        Assert.Contains($"战斗队伍：{electro.Name}（默认）", document.GetOneDragonConfigurationSummary(boss));
        Assert.Equal($"{electro.Name}，来自计划默认", document.GetEffectiveParameterSources(boss).Single(item => item.Name == "combat").Source);

        document.UndoCommand.Execute(null);
        Assert.Equal((null, $"全局默认（{main.Name}）"), (document.CombatTeamId, selector.SelectedText));

        // 没有战斗任务和计划引用的计划不显示这一项
        var plain = new PuloniaTaskPlanDocumentViewModel(new PuloniaTaskPlan { Name = "采集" }, [], session.Clipboard, isNew: false);
        plain.SetDefinitions(session.TaskService.Definitions);
        plain.SetCombatTeams(session.CombatTeams);
        selector.SetDocument(plain);
        Assert.False(selector.IsVisible);
    }

    /// <summary>管理窗口：整个目录是一份草稿，保存后通知全部计划；默认队伍和仍被使用的队伍不能删除。</summary>
    [Fact]
    public async Task Manager_EditsWholeDirectoryAsDraft()
    {
        using var store = new PuloniaTaskStore(_directory);
        var (session, main, electro) = await CreateSessionAsync(store);
        var document = session.CreateOneDragonConfiguration("一条龙");
        document.CombatTeamId = electro.Id;
        var manager = new PuloniaCombatTeamManagerViewModel(session, electro.Id);
        await manager.LoadCommand.ExecuteAsync(null);
        Assert.Equal((2, electro.Id, false, true), (manager.Teams.Count, manager.SelectedTeam!.Id, manager.IsDirty, manager.IsLoaded));
        Assert.Contains("一条龙", manager.SelectedTeam.UsageText);

        // 1. 未保存的计划仍在使用的队伍、全局默认队伍都不能删除
        manager.DeleteCommand.Execute(null);
        Assert.Contains("仍在使用", manager.Message);
        manager.SelectedTeam = manager.Teams.Single(team => team.Id == main.Id);
        manager.DeleteCommand.Execute(null);
        Assert.Contains("全局默认队伍不能删除", manager.Message);
        Assert.Equal((2, false), (manager.Teams.Count, manager.IsDirty));

        // 2. 新建、复制、改名、设为默认，切换队伍不丢失修改；名称重复时保存失败并保留草稿
        manager.NewCommand.Execute(null);
        manager.SelectedTeam!.Setup.PartyName = "水队";
        manager.DuplicateCommand.Execute(null);
        Assert.Equal(("新战斗队伍 副本", "水队"), (manager.SelectedTeam.Name, manager.SelectedTeam.Setup.PartyName));
        manager.SelectedTeam.Name = electro.Name;
        await manager.SaveCommand.ExecuteAsync(null);
        Assert.Contains("重复", manager.Message);
        Assert.True(manager.IsDirty);
        manager.SelectedTeam.Name = "水队";
        manager.SetDefaultCommand.Execute(null);
        await manager.SaveCommand.ExecuteAsync(null);
        Assert.Equal((false, "水队", 4), (manager.IsDirty, manager.SelectedTeam!.Name, manager.Teams.Count));

        // 3. 会话和文档立即使用新目录，磁盘内容一致
        Assert.Equal("水队", document.CombatTeams!.DefaultTeam.Name);
        Assert.Equal("水队", (await store.LoadCombatTeamsAsync()).DefaultTeam.Name);

        // 4. 放弃修改恢复已保存的内容
        manager.SelectedTeam.Setup.PartyName = "改错了";
        await manager.DiscardCommand.ExecuteAsync(null);
        Assert.Equal(("水队", false), (manager.SelectedTeam!.Setup.PartyName, manager.IsDirty));
    }

    /// <summary>单独设置弹窗：策略不受支持时不能确定；另存后返回新队伍，失败时保留输入。</summary>
    [Fact]
    public async Task SetupDialog_ValidatesAndSavesAsTeam()
    {
        using var store = new PuloniaTaskStore(_directory);
        var (session, main, _) = await CreateSessionAsync(store);
        var closed = new List<bool>();
        var dialog = new CombatSetupDialogViewModel(new CombatSetup { Strategy = AutoFightParam.ComboStrategyName }, AutoBossTask.CombatCapability, session.AddCombatTeamAsync);
        dialog.RequestClose += (_, confirmed) => closed.Add(confirmed);
        dialog.ConfirmCommand.Execute(null);
        Assert.Contains("自动连招", dialog.Message);
        Assert.Empty(closed);

        dialog.Editor.Strategy = "根据队伍自动选择";
        dialog.Editor.PartyName = " 新队 ";
        await dialog.SaveAsTeamAsync(main.Name, dialog.Editor.Value);
        Assert.Contains("另存失败", dialog.Message);
        Assert.Empty(closed);
        await dialog.SaveAsTeamAsync("新队", dialog.Editor.Value);
        Assert.Equal([true], closed);
        Assert.Equal("新队", session.CombatTeams!.Find(dialog.Result!.SavedTeamId)!.Setup.PartyName);
    }

    /// <summary>共享设置“使用战斗队伍”：按引用生效，队伍决定的各项置灰并写出实际取值，角色位仍可设置，被引用的队伍不能删除。</summary>
    [Fact]
    public async Task SharedSettings_UseCombatTeam()
    {
        using var store = new PuloniaTaskStore(_directory);
        var (session, _, electro) = await CreateSessionAsync(store);
        var document = session.CreateOneDragonConfiguration("一条龙");
        using var editor = new PuloniaSharedSettingsEditorViewModel(new PuloniaNodeSharedSettingsTarget(document.RootNode), session);
        var rows = editor.Categories.SelectMany(category => category.Rows).ToDictionary(row => row.Key);
        Assert.False(rows["fight.strategy_name"].HasDisabledReason);

        // 1. 选择来源后先使用默认队伍
        rows[PuloniaSettingCatalog.PartySourceKey].SelectedChoice = rows[PuloniaSettingCatalog.PartySourceKey].Choices.Single(choice => choice.Label == "使用战斗队伍");
        Assert.True(document.UsesCombatTeams);
        Assert.Equal(["默认（主队）", "主队", "雷抗队"], rows[PuloniaSettingCatalog.PartyTeamKey].Choices.Select(choice => choice.Label));
        Assert.Contains("主队", rows["fight.strategy_name"].DisabledReason);

        // 2. 换成另一支队伍：只保存引用，队伍名、策略和打法由它决定，角色位仍可设置
        rows[PuloniaSettingCatalog.PartyTeamKey].SelectedChoice = rows[PuloniaSettingCatalog.PartyTeamKey].Choices.Single(choice => choice.Label == electro.Name);
        Assert.Equal(["party.source", "party.team"], document.RootNode.Model.Settings.Properties().Select(item => item.Name).Order());
        Assert.Equal("由战斗队伍“雷抗队”决定：雷抗", rows["party.party_name"].DisabledReason);
        Assert.Equal("由战斗队伍“雷抗队”决定：2 号位", rows["fight.guardian_avatar"].DisabledReason);
        Assert.False(rows["fight.strategy_name"].IsEditable);
        Assert.True(rows["party.main_avatar_index"].IsEditable);

        // 3. 使用位置能查到，提示文字显示名称而不是编号
        Assert.Equal(["计划“一条龙”"], session.GetCombatTeamUsages(electro.Id));
        Assert.Contains("战斗队伍：雷抗队", document.RootNode.SharedSettingsToolTip);
    }

    /// <summary>适配这台电脑的参数：平时显示全局配置且不写入任务，单独设置后可以恢复；任务设置卡片不再显示它们。</summary>
    [Fact]
    public void AdaptationParameters_FollowGlobalUntilOverridden()
    {
        var domain = PuloniaSoloTestDefinitions.OneDragonCandidates().Single(item => item.TaskType == PuloniaSoloTaskExecutor.ToTaskType(AutoDomainTask.TaskId));
        Assert.Equal(4, domain.AdvancedParameters.Count);
        Assert.DoesNotContain(PuloniaTaskSettingsEditorViewModel.CreateFields(domain, new JObject()), field => domain.AdvancedParameters.Contains(field.Name));

        var plan = new PuloniaTaskPlan { Name = "秘境" };
        plan.RootTask.Children.Add(new PuloniaTask { Name = "秘境", TaskType = domain.TaskType });
        var document = new PuloniaTaskPlanDocumentViewModel(plan, [], new PuloniaTaskClipboardService(), isNew: false);
        document.SetDefinitions([domain]);
        using var advanced = new PuloniaTaskNodeAdvancedSettingsViewModel(document, document.RootNode.Children[0], null);
        var delay = advanced.AdaptationParameters.Single(item => item.Field.Name == "fight_end_delay");
        Assert.Equal((4, false, 5), (advanced.AdaptationParameters.Count, delay.IsOverridden, delay.Field.NumberValue));

        // 值没有变化的通知不产生单独设置；输入期间保留同一个编辑字段，不打断焦点
        var walk = advanced.AdaptationParameters.Single(item => item.Field.Name == "walk_to_f");
        walk.Field.BooleanValue = true;
        Assert.Empty(plan.RootTask.Children[0].Parameters);
        delay.Field.NumberValue = 8;
        Assert.Same(delay, advanced.AdaptationParameters.Single(item => item.Field.Name == "fight_end_delay"));
        Assert.Equal((true, 8), (delay.IsOverridden, plan.RootTask.Children[0].Parameters.Value<double>("fight_end_delay")));
        delay.RestoreCommand.Execute(null);
        Assert.Empty(document.RootNode.Children[0].Model.Parameters);
        Assert.Equal(5, advanced.AdaptationParameters.Single(item => item.Field.Name == "fight_end_delay").Field.NumberValue);
    }

    /// <summary>执行菜单中的一项。</summary>
    private static void Choose(CombatTeamEntryViewModel entry, string header)
        => entry.Options.Single(option => option.Header == header).Command!.Execute(null);

    /// <summary>建立含“主队”“雷抗队”的目录和已加载的编辑会话。</summary>
    private static async Task<(PuloniaPlanEditingSession Session, PuloniaCombatTeam Main, PuloniaCombatTeam Electro)> CreateSessionAsync(PuloniaTaskStore store)
    {
        var settings = await store.LoadCombatTeamsAsync();
        var main = settings.Teams[0];
        main.Name = "主队";
        var electro = new PuloniaCombatTeam
        {
            Name = "雷抗队", Setup = new CombatSetup { PartyName = "雷抗", GuardianAvatar = "2", GuardianAvatarHold = true }
        };
        settings.Teams.Add(electro);
        await store.SaveCombatTeamsAsync(settings);
        var accounts = new PuloniaAccountService(store, new PuloniaInstanceKeyProvider(PuloniaInstanceKey.Primary));
        var service = new PuloniaTaskService(store, new PuloniaTaskBuilder(store), [new SoloDefinitionsExecutor()],
            new PuloniaGameTaskCoordinator(null!), new TaskStopService(NullLogger<TaskStopService>.Instance), accountService: accounts);
        var session = new PuloniaPlanEditingSession(store, new PuloniaTaskClipboardService(), service, new PuloniaTaskResourceCatalog(), accounts);
        Assert.Null(await session.ReloadCombatTeamsAsync());
        return (session, main, electro);
    }

    /// <summary>删除当前测试创建的独占临时目录。</summary>
    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    /// <summary>只提供独立任务能力定义的执行器替身，不执行任务。</summary>
    private sealed class SoloDefinitionsExecutor : IPuloniaTaskExecutor
    {
        /// <inheritdoc />
        public IReadOnlyList<PuloniaTaskDefinition> Definitions { get; } = PuloniaSoloTestDefinitions.OneDragonCandidates();

        /// <inheritdoc />
        public Task<PuloniaTaskOutcome> ExecuteAsync(PuloniaTaskPreparedTask task, PuloniaTaskExecutionContext context, CancellationToken ct)
            => throw new NotSupportedException();
    }
}

/// <summary>战斗队伍服务替身：提供“主队”（全局默认）、“雷抗队”“连招队”和“当前队伍”，弹窗直接返回预设结果。</summary>
internal sealed class FakeCombatTeamService : ICombatTeamService
{
    /// <summary>全局默认队伍。</summary>
    public PuloniaCombatTeam Main { get; } = new() { Name = "主队", Setup = new CombatSetup { PartyName = "主力" } };

    /// <summary>普通队伍。</summary>
    public PuloniaCombatTeam Electro { get; } = new() { Name = "雷抗队", Setup = new CombatSetup { PartyName = "雷抗" } };

    /// <summary>没有填写队伍名的队伍，使用游戏内当前队伍。</summary>
    public PuloniaCombatTeam Unnamed { get; } = new() { Name = "当前队伍" };

    /// <summary>使用自动连招的队伍，只有部分任务支持。</summary>
    public PuloniaCombatTeam Combo { get; } = new() { Name = "连招队", Setup = new CombatSetup { Strategy = AutoFightParam.ComboStrategyName } };

    /// <inheritdoc />
    public PuloniaCombatTeamSettings? Teams { get; }

    /// <summary>“单独设置”弹窗的预设结果；为空表示取消。</summary>
    public CombatSetupEditResult? EditResult { get; set; }

    /// <summary>最近一次打开弹窗时的初始内容。</summary>
    public CombatSetup? LastEdited { get; private set; }

    /// <summary>建立四支队伍的目录。</summary>
    public FakeCombatTeamService() => Teams = new PuloniaCombatTeamSettings { DefaultTeamId = Main.Id, Teams = [Main, Electro, Combo, Unnamed] };

    /// <inheritdoc />
    public CombatSetupEditResult? EditSetup(CombatSetup setup, CombatSetupCapability capability)
    {
        LastEdited = setup;
        return EditResult;
    }

    /// <inheritdoc />
    public void ManageTeams(string? selectTeamId = null) { }
}
