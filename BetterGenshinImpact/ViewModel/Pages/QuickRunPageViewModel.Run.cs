using BetterGenshinImpact.Service.I18n;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using BetterGenshinImpact.Core.Script.Settings;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.QuickRun;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.View.Windows;
using BetterGenshinImpact.ViewModel.Pages.QuickRun;
using BetterGenshinImpact.ViewModel.Windows.Pulonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.ViewModel.Pages;

/// <summary>快速运行页的运行部分：运行与确认、单项设置、队伍引导和运行条。</summary>
public sealed partial class QuickRunPageViewModel
{
    /// <summary>当前账号没有结束的快速运行，正在执行的在前。</summary>
    private IReadOnlyList<QuickRunRunSummary> _activeRuns = [];

    /// <summary>最近一次读取的全部运行，用于停止。</summary>
    private IReadOnlyList<PuloniaTaskRunView> _allRuns = [];

    /// <summary>运行条正在显示的运行；关闭后为 null。</summary>
    private string? _shownRunId;

    /// <summary>是否正在开始一次运行；等待设置窗口、冲突询问或游戏打开时不能再开始另一次。</summary>
    private bool _isStarting;

    /// <summary>右侧面板；没有打开时保留上一次内容，供收起动画使用。</summary>
    [ObservableProperty] private QuickRunPanelViewModel? _panel;

    /// <summary>右侧面板是否打开。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(GoBackCommand))]
    private bool _isPanelOpen;

    /// <summary>运行条；没有运行时为 null。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRunBar))]
    private QuickRunRunBarViewModel? _runBar;

    /// <summary>是否显示运行条。</summary>
    public bool HasRunBar => RunBar is not null;

    /// <summary>面板关闭后，设置可能已经修改，刷新各张卡片。</summary>
    partial void OnIsPanelOpenChanged(bool value)
    {
        if (!value) RefreshCards();
    }

    /// <summary>
    /// 执行一张卡片的动作：角色和武器打开素材页，选项进入选择页或选中，条目按现在的状态运行、确认或停止。
    /// 开始运行可能要等游戏打开，期间其他卡片仍然可用，重复运行由 <see cref="RunItemAsync"/> 忽略。
    /// </summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ActivateCardAsync(QuickRunCardViewModel card)
    {
        // 同一时间只有一张卡片等待确认
        foreach (var other in AllCards.OfType<QuickRunItemCardViewModel>().Where(other => other != card)) other.SetConfirming(false);
        switch (card)
        {
            case QuickRunTargetCardViewModel { Character: { } character }:
                OpenCharacter(character);
                break;
            case QuickRunTargetCardViewModel { Weapon: { } weapon }:
                OpenWeapon(weapon);
                break;
            case QuickRunOptionCardViewModel { Value: null } option:
                OpenChooser(option.Kind);
                break;
            case QuickRunOptionCardViewModel option:
                await ChooseAsync(option);
                break;
            case QuickRunItemCardViewModel { Item: { } item } itemCard:
                await ActivateItemAsync(itemCard, item);
                break;
        }
    }

    /// <summary>执行条目的动作。确认后运行时，路线忽略刷新，秘境照常进入。</summary>
    private async Task ActivateItemAsync(QuickRunItemCardViewModel card, QuickRunItem item)
    {
        switch (card.Action)
        {
            case QuickRunItemAction.Run:
                await RunItemAsync(item, new QuickRunOptions());
                break;
            case QuickRunItemAction.AskConfirm:
                card.SetConfirming(true);
                break;
            case QuickRunItemAction.ConfirmRun:
                card.SetConfirming(false);
                await RunItemAsync(item, new QuickRunOptions(IgnoresCooldown: item.IsRoute));
                break;
            case QuickRunItemAction.Stop:
                await StopAsync(card.RunId!);
                break;
            case QuickRunItemAction.SyncRepository:
                await SyncRepositoryAsync();
                break;
            case QuickRunItemAction.Open:
                OpenItemPage();
                break;
        }
    }

    /// <summary>
    /// 运行一个条目：脚本第一次运行先打开它的设置；还没有选过队伍时打开引导，保存后从这里重新开始。
    /// </summary>
    /// <param name="item">条目。</param>
    /// <param name="options">这一次的临时选择。</param>
    private async Task RunItemAsync(QuickRunItem item, QuickRunOptions options)
    {
        if (_isStarting) return;
        _isStarting = true;
        Message = string.Empty;
        try
        {
            if (item.Kind == QuickRunItemKind.Script && !_service.GetEntry(item).IsConfirmed && !await EditScriptSettingsAsync(item, isFirstRun: true))
                return;
            var preparation = await _service.PrepareAsync(item, options);
            if (preparation.Plan is null)
            {
                OpenPanel(new QuickRunTeamGuideViewModel(preparation, options, _service, _teamSaver, next => RunItemAsync(item, next)));
                return;
            }

            IsPanelOpen = false;
            if (await StartAsync(preparation) is not { } runId) return;
            _shownRunId = runId;
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            // 面板打开时页面上的说明会被挡住，改在面板里显示
            if (IsPanelOpen && Panel is { } panel) panel.Message = ex.Message;
            else Message = ex.Message;
            return;
        }
        finally
        {
            _isStarting = false;
        }

        if (IsHome) UpdateResults();
        await RefreshRunsAsync();
    }

    /// <summary>为检查时的账号提交运行，它的游戏没有打开时先打开。</summary>
    /// <param name="preparation">已经齐全的检查结果。</param>
    /// <returns>运行 ID；用户取消或失败时为 null，失败已经提示过。</returns>
    private async Task<string?> StartAsync(QuickRunPreparation preparation)
    {
        var (request, plan) = (PuloniaTaskRequest.CreateQuickRun(), preparation.Plan!);
        var runId = _session.Games is { } games
            ? await games.StartRunAsync([preparation.AccountId], plan.Name, request, plan: plan)
            : await _tasks.EnqueueAsync(request, transientPlan: plan);
        if (runId is not null) await _service.RecordStartedAsync(preparation, runId);
        return runId;
    }

    /// <summary>停止正在执行的运行，或取消排队。</summary>
    private async Task StopAsync(string runId)
    {
        try
        {
            if (_session.Games is { } games) await games.CancelRunAsync(runId);
            else await _tasks.RequestCancelAsync(runId);
            await RefreshRunsAsync();
        }
        catch (Exception ex) when (IsExpected(ex) || ex is KeyNotFoundException)
        {
            Message = I18nService.Instance.Translate("没有停止：") + ex.Message;
        }
    }

    /// <summary>有账号的游戏状态变化，可能来自任意线程；在桌面分身和网页版云原神中的运行由此得知变化。</summary>
    private void OnGamesChanged() => _runRefresh.Request();

    /// <summary>运行状态变化可能来自任意线程，合并后在界面线程刷新。</summary>
    private void OnRunChanged(object? sender, PuloniaTaskRunChangedEventArgs e) => _runRefresh.Request();

    /// <summary>读取进行中的运行，更新运行条和各张卡片；一次运行结束后重新读取路线完成记录。</summary>
    internal async Task RefreshRunsAsync()
    {
        _allRuns = (await _overview.ListAsync()).Runs;
        // 只显示当前账号的，换账号后各行可以为新账号运行
        var runs = QuickRunService.FindActiveRuns(_allRuns)
            .Where(run => _session.Games is not { } games || games.FindOwner(run.RunId) == games.CurrentAccountId)
            .Select(_service.Summarize).ToArray();
        var hasFinished = _activeRuns.Any(previous => runs.All(run => run.RunId != previous.RunId));
        _activeRuns = runs;

        // 1. 优先显示正在执行的；全部结束后保留刚结束的一次，直到用户关闭
        if (runs.FirstOrDefault() is { } active)
        {
            _shownRunId = active.RunId;
            RunBar = new QuickRunRunBarViewModel(active, runs.Length - 1, canRetry: false);
        }
        else if (_shownRunId is { } runId && _allRuns.FirstOrDefault(run => run.RunId == runId) is { } shown)
        {
            var finished = _service.Summarize(shown);
            // 很快结束的运行可能没有在进行中的列表里出现过
            hasFinished |= RunBar is not { Run.IsActive: false } bar || bar.Run.RunId != runId;
            RunBar = new QuickRunRunBarViewModel(finished, 0, canRetry: finished.Item is not null);
        }

        // 2. 路线完成记录和最近运行时间已经变化
        if (hasFinished) await _service.RefreshStateAsync();
        RefreshCards();
    }

    /// <summary>停止运行条显示的运行。</summary>
    [RelayCommand]
    private Task StopShownRunAsync() => RunBar is { } bar ? StopAsync(bar.Run.RunId) : Task.CompletedTask;

    /// <summary>关闭运行条。</summary>
    [RelayCommand]
    private void CloseRunBar()
    {
        _shownRunId = null;
        RunBar = null;
    }

    /// <summary>重新运行刚结束的条目；已经跑完的路线按刷新时间跳过。</summary>
    [RelayCommand]
    private Task RerunAsync() => RunBar?.Run.Item is { } item ? RunItemAsync(item, new QuickRunOptions()) : Task.CompletedTask;

    /// <summary>打开刚结束的条目的设置，改完可以直接再跑。</summary>
    [RelayCommand]
    private Task EditShownRunAsync() => RunBar?.Run.Item is { } item ? EditSettingsAsync(item) : Task.CompletedTask;

    /// <summary>打开条目的设置。参数是卡片的基类：各种卡片共用一个模板，按钮隐藏时也会检查命令，类型不符会抛出异常。</summary>
    [RelayCommand]
    private Task OpenSettingsAsync(QuickRunCardViewModel card) => card is QuickRunItemCardViewModel { Item: { } item } ? EditSettingsAsync(item) : Task.CompletedTask;

    /// <summary>按条目种类打开设置：路线、秘境、首领和地脉花在右侧面板，脚本使用它自己的设置窗口。</summary>
    private async Task EditSettingsAsync(QuickRunItem item)
    {
        Message = string.Empty;
        try
        {
            if (item.Kind == QuickRunItemKind.Script)
                await EditScriptSettingsAsync(item, isFirstRun: false);
            else if (item.IsRoute)
                OpenPanel(new QuickRunRouteSettingsViewModel(item, _service, _teamSaver, () => RunItemAsync(item, new QuickRunOptions())));
            else
                OpenPanel(new QuickRunSoloSettingsViewModel(item, _service, _tasks, _registry, _services, () => RunItemAsync(item, new QuickRunOptions())));
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Message = ex.Message;
        }
    }

    /// <summary>打开队伍总览。</summary>
    [RelayCommand]
    private void OpenTeams() => OpenPanel(new QuickRunTeamOverviewViewModel(_service, _teamSaver));

    /// <summary>打开战斗队伍窗口修改策略和打法，关闭后刷新总览。</summary>
    [RelayCommand]
    private async Task ManageTeamsAsync()
    {
        _combatTeams?.ManageTeams();
        await _service.RefreshStateAsync();
        if (Panel is QuickRunTeamOverviewViewModel overview) overview.Reload();
        RefreshCards();
    }

    /// <summary>两种用途都使用游戏里当前的队伍，用于只有一支队伍或暂时不想设置的用户。</summary>
    [RelayCommand]
    private async Task UseCurrentTeamAsync()
    {
        try
        {
            await _service.UpdateAsync(settings =>
            {
                settings.Teams.IsCombatConfirmed = true;
                settings.Teams.Collect ??= new QuickRunTeamChoice(QuickRunTeamMode.Current);
            });
            RefreshCards();
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Message = I18nService.Instance.Translate("没有保存：") + ex.Message;
        }
    }

    /// <summary>关闭右侧面板。</summary>
    [RelayCommand]
    private void ClosePanel() => IsPanelOpen = false;

    /// <summary>打开右侧面板。</summary>
    private void OpenPanel(QuickRunPanelViewModel panel)
    {
        Panel = panel;
        IsPanelOpen = true;
    }

    /// <summary>
    /// 打开脚本自己的设置：有 HTML 设置页时打开页面，否则使用基础表单；没有设置项的脚本直接视为已经确认。
    /// </summary>
    /// <param name="item">脚本条目。</param>
    /// <param name="isFirstRun">是否为第一次运行前的确认。</param>
    /// <returns>是否继续运行；用户取消时为 false。</returns>
    private async Task<bool> EditScriptSettingsAsync(QuickRunItem item, bool isFirstRun)
    {
        if (_dialogs is null) return true;
        const string title = "脚本设置";
        var (owner, entry) = (_service.AccountId, _service.GetEntry(item));
        JObject? saved = null;
        using (var preview = await PuloniaTaskResourcePreviewLoader.LoadJavaScriptTaskAsync(
                   new PuloniaTask { Name = item.Name, TaskType = "javascript", Resource = item.Script!.Resource }, null, includeSettingsPage: true))
        {
            // 1. 脚本作者实现的设置页：关闭窗口后使用最后一次保存的内容
            var isHandled = false;
            if (preview.HasSettingsHtml)
            {
                var reason = preview.SettingsPage is { } page
                    ? _dialogs.EditJavaScriptHtmlSettings(new ScriptSettingsEditRequest(page, "pulonia", false,
                        () => saved ?? entry.Parameters ?? new JObject(), settings => saved = settings))
                    : preview.SettingsPageError;
                isHandled = reason is null;
                if (isHandled && saved is null)
                {
                    if (!isFirstRun) return true;
                    if (ThemedMessageBox.Question(I18nService.Instance.Translate("设置页没有保存设置，仍然运行吗？"), title, MessageBoxButton.YesNo) != MessageBoxResult.Yes) return false;
                }
                else if (!isHandled)
                {
                    if (preview.JavaScriptSettingItems.Count == 0) throw new InvalidOperationException(I18nService.Instance.Translate("无法打开脚本设置页面：") + reason);
                    ThemedMessageBox.Warning(string.Format(I18nService.Instance.Translate("无法打开脚本设置页面：{0}\n将改用基础设置表单。"), reason), title);
                }
            }

            // 2. 基础表单
            if (!isHandled)
            {
                if (preview.JavaScriptSettingsError is { } error) throw new InvalidOperationException(I18nService.Instance.Translate("无法读取脚本设置：") + error);
                if (preview.JavaScriptSettingItems.Count > 0)
                {
                    saved = _dialogs.EditJavaScriptSettings(new PuloniaJsScriptSettingsDialogViewModel(item.Name,
                        preview.JavaScriptSettingItems, entry.Parameters, isCreation: false));
                    if (saved is null) return false;
                }
                else if (!isFirstRun)
                {
                    ThemedMessageBox.Information(I18nService.Instance.Translate("此脚本没有可以修改的设置。"), title);
                    return true;
                }
            }
        }

        // 3. 记住设置，以后运行不再询问
        await _service.UpdateAsync(settings =>
        {
            var target = settings.GetOrAddEntry(item.Key);
            target.Name = item.Name;
            target.IsConfirmed = true;
            if (saved is not null) target.Parameters = saved.Count > 0 ? (JObject)saved.DeepClone() : null;
        }, owner);
        return true;
    }
}
