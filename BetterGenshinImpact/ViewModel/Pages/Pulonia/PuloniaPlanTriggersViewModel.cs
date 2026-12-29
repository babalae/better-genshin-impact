using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using BetterGenshinImpact.Model;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.ChildSession;
using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.View.Windows;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Pages.Pulonia;

/// <summary>
/// 一份计划的定时与快捷键触发配置：列表、独立草稿、启用开关和运行反馈。
/// 任务计划页的“触发方式”页签与一条龙的触发设置窗口共用此视图模型，保存经编辑会话写入同一文档。
/// </summary>
public partial class PuloniaPlanTriggersViewModel : ObservableObject, IDisposable
{
    /// <summary>新增草稿时的下一步说明。</summary>
    private const string NewTriggerMessage = "新触发器默认关闭，保存后在左侧打开开关。";
    /// <summary>负责保存计划文档的编辑会话。</summary>
    private readonly PuloniaPlanEditingSession _session;
    /// <summary>提供运行时状态的唯一调度宿主；测试中可为空。</summary>
    private readonly PuloniaTaskTriggerHost? _triggerHost;
    /// <summary>列表最后显示的配置版本，树编辑不覆盖尚未保存的触发器草稿。</summary>
    private string _triggerListRevision = "";
    /// <summary>最近一次读取的账号列表，用于选择为谁运行；还没有读取时为空。</summary>
    private IReadOnlyList<PuloniaGenshinAccountProfile> _accounts = [];
    /// <summary>卡片开关保存期间仅刷新列表，保留编辑器内其他尚未保存的字段。</summary>
    private bool _preserveTriggerDraft;
    /// <summary>当前编辑的计划；切换后重建列表并放弃旧计划的草稿。</summary>
    [ObservableProperty] private PuloniaTaskPlanDocumentViewModel? _document;
    /// <summary>当前计划的触发器列表。</summary>
    public ObservableCollection<PuloniaTaskTriggerItemViewModel> Triggers { get; } = [];
    /// <summary>选中的已保存触发器，新增草稿没有对应列表项。</summary>
    [ObservableProperty] private PuloniaTaskTriggerItemViewModel? _selectedTrigger;
    /// <summary>当前可修改的独立草稿。</summary>
    [ObservableProperty] private PuloniaTaskTriggerEditorViewModel? _triggerEditor;
    /// <summary>程序内调度、热键注册和错误反馈。</summary>
    [ObservableProperty] private string _triggerStatus = "定时与快捷键只在 BGI 运行时生效。";
    /// <summary>调度或热键注册是否有问题；有问题时直接显示 <see cref="TriggerStatus"/>，正常时只放在提示中。</summary>
    [ObservableProperty] private bool _hasTriggerProblem;
    /// <summary>最近一次保存、启用或删除的结果，以及新增草稿的下一步。</summary>
    [ObservableProperty] private string _message = "";
    /// <summary>正在保存触发配置，期间禁用触发器界面。</summary>
    [ObservableProperty] private bool _isBusy;

    /// <summary>桌面分身，用于提醒定时会停在输入密码的界面；测试中可为空。</summary>
    private readonly ChildSessionService? _desktop;
    /// <summary>定时会停在输入 Windows 密码这一步的提醒；不需要提醒时为空。</summary>
    [ObservableProperty] private string _desktopHint = "";
    /// <summary>是否可以保存登录密码来解决 <see cref="DesktopHint"/>。</summary>
    [ObservableProperty] private bool _canSaveDesktopPassword;

    /// <summary>建立触发配置视图模型，订阅文档变化和调度宿主反馈。</summary>
    /// <param name="session">编辑会话。</param>
    /// <param name="triggerHost">调度宿主；为空时只显示配置。</param>
    /// <param name="desktop">桌面分身；为空时不提醒能否自动登录。</param>
    public PuloniaPlanTriggersViewModel(PuloniaPlanEditingSession session, PuloniaTaskTriggerHost? triggerHost,
        ChildSessionService? desktop = null)
    {
        _desktop = desktop;
        _session = session;
        _triggerHost = triggerHost;
        _session.DocumentChanged += OnDocumentContentOrStateChanged;
        if (_triggerHost is not null) _triggerHost.Changed += OnTriggerHostChanged;
        _session.AccountService.AccountsChanged += OnAccountsChanged;
        _ = RefreshAccountsAsync();
    }

    /// <summary>账号列表变化（可能来自后台线程）后更新“为谁运行”。</summary>
    private void OnAccountsChanged(object? sender, EventArgs e)
        => Application.Current?.Dispatcher.InvokeAsync(RefreshAccountsAsync);

    /// <summary>读取账号列表并更新列表和编辑区，保留还没有保存的选择；读取失败时保留上一次的内容。</summary>
    private async Task RefreshAccountsAsync()
    {
        try
        {
            _accounts = (await _session.LoadAccountDirectoryAsync()).Accounts;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return;
        }
        foreach (var item in Triggers) item.SetAccounts(_accounts);
        TriggerEditor?.SetAccounts(_accounts);
    }

    /// <summary>切换计划后重建列表。</summary>
    partial void OnDocumentChanged(PuloniaTaskPlanDocumentViewModel? value)
    {
        Message = "";
        Refresh(force: true);
    }

    /// <summary>当前计划被编辑、撤销或保存后刷新列表；只在触发配置变化时重建。</summary>
    private void OnDocumentContentOrStateChanged(object? sender, EventArgs e)
    {
        if (ReferenceEquals(sender, Document))
            Refresh();
    }

    /// <summary>切换计划或撤销触发配置后刷新列表，保留仍存在的选择。</summary>
    /// <param name="force">为 true 时无条件重建并放弃草稿。</param>
    private void Refresh(bool force = false)
    {
        var document = Document;
        var revision = document is null ? "" : document.Id + "/"
            + string.Join("|", document.Plan.Triggers.Select(trigger
                => trigger.Id + ":" + trigger.ActivatedAtUtc.UtcTicks));
        if (!force && revision == _triggerListRevision)
        {
            UpdateTriggerStatus();
            return;
        }
        _triggerListRevision = revision;
        var id = force ? null : SelectedTrigger?.Trigger.Id;
        var draft = !force && _preserveTriggerDraft ? TriggerEditor : null;
        SelectedTrigger = null;
        TriggerEditor = null;
        Triggers.Clear();
        if (document is not null)
            foreach (var trigger in document.Plan.Triggers) Triggers.Add(new PuloniaTaskTriggerItemViewModel(trigger, _accounts));
        SelectedTrigger = Triggers.FirstOrDefault(item => item.Trigger.Id == id)
            ?? (draft is not null ? null : Triggers.FirstOrDefault());
        if (draft is not null)
        {
            if (SelectedTrigger is not null) draft.SynchronizeEnabled(SelectedTrigger.Trigger);
            TriggerEditor = draft;
        }
        UpdateTriggerStatus();
    }

    /// <summary>列表选择建立草稿，不直接回写自动保存文档。</summary>
    partial void OnSelectedTriggerChanged(PuloniaTaskTriggerItemViewModel? value)
        => TriggerEditor = value is not null && Document is not null ? new PuloniaTaskTriggerEditorViewModel(value.Trigger, Document.Plan, _accounts) : null;

    /// <summary>更换草稿后重新判断是否需要提醒，并跟随草稿中“为谁运行”的变化。</summary>
    partial void OnTriggerEditorChanged(PuloniaTaskTriggerEditorViewModel? oldValue, PuloniaTaskTriggerEditorViewModel? newValue)
    {
        if (oldValue is not null) oldValue.PropertyChanged -= OnEditorPropertyChanged;
        if (newValue is not null) newValue.PropertyChanged += OnEditorPropertyChanged;
        UpdateDesktopHint();
    }

    /// <summary>选择的账号变化后，“会怎么运行”随之更新。</summary>
    private void OnEditorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PuloniaTaskTriggerEditorViewModel.Steps)) UpdateDesktopHint();
    }

    /// <summary>为在桌面分身玩的账号设置定时，而且不确定能自动登录时，给出提醒；不阻止保存。</summary>
    private void UpdateDesktopHint()
    {
        var needsCheck = _desktop is { RequiresPassword: not false } && TriggerEditor is { UsesDesktop: true };
        CanSaveDesktopPassword = needsCheck && _desktop!.RequiresPassword == true;
        DesktopHint = !needsCheck ? ""
            : CanSaveDesktopPassword ? I18nService.Instance.Translate("上次打开桌面分身时需要输入 Windows 密码，定时会停在这一步")
            : I18nService.Instance.Translate("还没有打开过桌面分身，先打开一次，确认能自动登录 Windows");
    }

    /// <summary>保存 Windows 密码，之后定时打开桌面分身时自动登录。</summary>
    [RelayCommand]
    private async Task SaveDesktopPasswordAsync()
    {
        try
        {
            _desktop?.PromptAndSaveCredential(Application.Current.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            await ThemedMessageBox.WarningAsync(ex.Message, I18nService.Instance.Translate("没有保存登录密码"));
        }
        UpdateDesktopHint();
    }

    /// <summary>在 UI 线程合并最新的平台状态和当前计划的触发反馈。</summary>
    private void UpdateTriggerStatus()
    {
        TriggerStatus = _triggerHost?.Status ?? "调度服务不可用，定时与快捷键暂不会执行。";
        HasTriggerProblem = _triggerHost?.HasProblem ?? true;
        foreach (var item in Triggers)
        {
            item.Update(_triggerHost?.Statuses.FirstOrDefault(status => status.PlanId == Document?.Id && status.TriggerId == item.Trigger.Id));
            if (Document?.LastSaveError is { } error)
                item.RuntimeText = "配置尚未保存，仍按上次保存的设置执行：" + error;
        }
    }

    /// <summary>后台通知只安排 UI 工作，不从计时器线程修改可观察集合。</summary>
    private void OnTriggerHostChanged(object? sender, EventArgs e)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.HasShutdownStarted)
            dispatcher.BeginInvoke(new Action(UpdateTriggerStatus));
    }

    /// <summary>
    /// 新增默认关闭的每日 4 点定时草稿，为当前账号运行，服务器时区取该账号的服务器。
    /// </summary>
    [RelayCommand]
    private void AddScheduleTrigger()
    {
        if (Document is not { } document) return;
        var trigger = new PuloniaTaskTrigger();
        if (_accounts.FirstOrDefault(account => account.Id == _session.AccountService.CurrentAccountId) is { } account)
        {
            trigger.Accounts = [account.Id];
            trigger.ServerTimeZone = account.ServerTimeZone;
        }
        SelectedTrigger = null;
        TriggerEditor = new PuloniaTaskTriggerEditorViewModel(trigger, document.Plan, _accounts);
        Message = NewTriggerMessage;
    }

    /// <summary>新增默认关闭的快捷键草稿，默认采用软件推荐的键鼠监听模式和 F8；可在编辑区切换为全局热键。</summary>
    [RelayCommand]
    private void AddHotkeyTrigger()
    {
        if (Document is null) return;
        SelectedTrigger = null;
        TriggerEditor = new PuloniaTaskTriggerEditorViewModel(new PuloniaTaskTrigger
        { Kind = PuloniaTaskTriggerKind.Hotkey, HotkeyType = HotKeyTypeEnum.KeyboardMonitor, Hotkey = "F8" }, Document.Plan, _accounts);
        Message = NewTriggerMessage;
    }

    /// <summary>卡片开关独立修改启用状态并立即保存，不提交右侧尚未保存的配置字段。</summary>
    /// <param name="item">被切换的触发器卡片。</param>
    [RelayCommand]
    private async Task ToggleTriggerEnabledAsync(PuloniaTaskTriggerItemViewModel? item)
    {
        var document = Document;
        if (document is null || item is null || IsBusy || _session.IsBusy || !Triggers.Contains(item))
        {
            item?.RefreshEnabledBinding();
            return;
        }
        IsBusy = true;
        try
        {
            var saved = document.Plan.Triggers.FirstOrDefault(trigger => trigger.Id == item.Trigger.Id);
            if (saved is null) return;
            var trigger = saved.Clone();
            trigger.Enabled = !saved.Enabled;
            trigger.ActivatedAtUtc = DateTimeOffset.UtcNow;
            if (trigger.Enabled && trigger.BusyPolicy == PuloniaTaskBusyPolicy.StopCurrent)
            {
                var answer = await ThemedMessageBox.ShowAsync(I18nService.Instance.Translate("该触发器会停止当前任务，并在清理完成后执行新请求。确认启用？"),
                    I18nService.Instance.Translate("停止当前任务策略"), MessageBoxButton.YesNo, ThemedMessageBox.MessageBoxIcon.Warning, MessageBoxResult.No);
                if (answer != MessageBoxResult.Yes) return;
            }
            // 使用已保存字段构建候选；即使当前编辑草稿无效，也不会被开关操作带入计划。
            var candidate = PuloniaTaskJson.ClonePlan(document.Plan);
            candidate.Triggers[candidate.Triggers.FindIndex(value => value.Id == trigger.Id)] = trigger;
            PuloniaTaskValidator.ValidatePlan(candidate);
            _preserveTriggerDraft = true;
            document.ApplyMutation(() =>
                document.Plan.Triggers[document.Plan.Triggers.FindIndex(value => value.Id == trigger.Id)] = trigger,
                document.SelectedNode);
            if (await _session.SaveDocumentAsync(document))
                Message = $"触发器“{trigger.DisplayText}”已{(trigger.Enabled ? "启用" : "停用")}。右侧未保存的修改仍保留。";
            Refresh();
        }
        catch (Exception ex) { await ThemedMessageBox.ErrorAsync(ex.Message, I18nService.Instance.Translate("无法切换触发器状态")); }
        finally
        {
            _preserveTriggerDraft = false;
            item.RefreshEnabledBinding();
            IsBusy = false;
        }
    }

    /// <summary>校验草稿、纳入撤销并立即保存；只有保存成功后调度宿主才读取新配置。</summary>
    [RelayCommand]
    private async Task SaveTriggerAsync()
    {
        var document = Document;
        var editor = TriggerEditor;
        if (document is null || editor is null || IsBusy || _session.IsBusy || !editor.IsValid) return;
        try
        {
            var trigger = editor.CreateTrigger();
            if (trigger.BusyPolicy == PuloniaTaskBusyPolicy.StopCurrent && trigger.Enabled)
            {
                var answer = await ThemedMessageBox.ShowAsync(I18nService.Instance.Translate("该触发器到点会停止当前任务，并在清理完成后执行新请求。确认启用此策略？"),
                    I18nService.Instance.Translate("停止当前任务策略"), MessageBoxButton.YesNo, ThemedMessageBox.MessageBoxIcon.Warning, MessageBoxResult.No);
                if (answer != MessageBoxResult.Yes) return;
            }
            IsBusy = true;
            // 先校验候选整个计划，避免目标被树编辑删除后将无效草稿装入文档。
            var candidate = PuloniaTaskJson.ClonePlan(document.Plan);
            candidate.Triggers.RemoveAll(item => item.Id == trigger.Id);
            candidate.Triggers.Add(trigger);
            PuloniaTaskValidator.ValidatePlan(candidate);
            document.ApplyMutation(() =>
            {
                document.Plan.Triggers.RemoveAll(item => item.Id == trigger.Id);
                document.Plan.Triggers.Add(trigger);
            }, document.SelectedNode);
            if (await _session.SaveDocumentAsync(document))
            {
                Refresh();
                SelectedTrigger = Triggers.FirstOrDefault(item => item.Trigger.Id == trigger.Id);
                Message = trigger.Enabled ? "已保存，稍后开始生效。" : "已保存，打开左侧开关后开始生效。";
            }
        }
        catch (Exception ex) { await ThemedMessageBox.ErrorAsync(ex.Message, I18nService.Instance.Translate("触发配置无效")); }
        finally { IsBusy = false; }
    }

    /// <summary>删除需明确确认；右键菜单传入被点击项，底部按钮缺省使用当前选中触发器。</summary>
    /// <param name="item">要删除的触发器卡片；为空时使用当前选中项。</param>
    [RelayCommand]
    private async Task DeleteTriggerAsync(PuloniaTaskTriggerItemViewModel? item = null)
    {
        var document = Document;
        // 传入项必须仍在当前列表中，避免列表刷新后的过期引用误删其他触发器。
        var target = item is null ? SelectedTrigger : Triggers.Contains(item) ? item : null;
        var trigger = target?.Trigger;
        if (document is null || trigger is null || IsBusy || _session.IsBusy) return;
        var answer = await ThemedMessageBox.ShowAsync(string.Format(I18nService.Instance.Translate("删除触发器“{0}”？已保存的执行记录不会删除。"), trigger.DisplayText),
            I18nService.Instance.Translate("删除触发器"), MessageBoxButton.YesNo, ThemedMessageBox.MessageBoxIcon.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;
        document.ApplyMutation(() => document.Plan.Triggers.RemoveAll(saved => saved.Id == trigger.Id), document.SelectedNode);
        if (await _session.SaveDocumentAsync(document))
            Message = $"已删除触发器“{trigger.DisplayText}”。";
        Refresh();
    }

    /// <summary>放弃当前触发器草稿，恢复已保存配置；放弃新增时关闭表单并回到列表中的第一项。</summary>
    [RelayCommand]
    private void CancelTriggerEdit()
    {
        Message = "";
        TriggerEditor = SelectedTrigger is not null && Document is not null
            ? new PuloniaTaskTriggerEditorViewModel(SelectedTrigger.Trigger, Document.Plan, _accounts) : null;
        SelectedTrigger ??= Triggers.FirstOrDefault();
    }

    /// <summary>窗口关闭或页面释放时解除会话与调度宿主的事件订阅。</summary>
    public void Dispose()
    {
        _session.DocumentChanged -= OnDocumentContentOrStateChanged;
        _session.AccountService.AccountsChanged -= OnAccountsChanged;
        if (_triggerHost is not null) _triggerHost.Changed -= OnTriggerHostChanged;
    }
}
