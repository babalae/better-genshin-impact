using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using BetterGenshinImpact.Model;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.ViewModel.Pages.Pulonia;

/// <summary>触发器草稿编辑器；简单设置与 Cron 模式都生成同一份 Cron，不在输入未校验时修改计划。</summary>
public partial class PuloniaTaskTriggerEditorViewModel : ObservableObject
{
    /// <summary>保存前的独立副本，保留稳定身份。</summary>
    private readonly PuloniaTaskTrigger _original;
    /// <summary>批量初始化时避免反复计算预览。</summary>
    private bool _initializing = true;
    /// <summary>启用开关，只有保存后才影响调度。</summary>
    [ObservableProperty] private bool _enabled;
    /// <summary>原神服务器时区。</summary>
    [ObservableProperty] private PuloniaTaskServerTimeZone _serverTimeZone = PuloniaTaskServerTimeZone.UtcPlus8;
    /// <summary>捕获控件使用的类型化热键。</summary>
    [ObservableProperty] private HotKey _hotkey;
    /// <summary>复用软件现有的两种热键模式。</summary>
    [ObservableProperty] private HotKeyTypeEnum _hotkeyType;
    /// <summary>运行范围，空字符串表示整个计划。</summary>
    [ObservableProperty] private string _targetTaskId = "";
    // 原“账号参数资料”下拉框已删除：运行账户由计划的运行账户设置和游戏里的 UID 决定，触发器不能覆盖。
    /// <summary>触发后允许延迟启动的分钟数。</summary>
    [ObservableProperty] private string _windowMinutes = "360";
    /// <summary>是否补触发。</summary>
    [ObservableProperty] private bool _catchUp = true;
    /// <summary>忙碌策略。</summary>
    [ObservableProperty] private PuloniaTaskBusyPolicy _busyPolicy;
    /// <summary>预览标题：定时为时间规则，快捷键为按键；配置无效时说明需要修改。</summary>
    [ObservableProperty] private string _previewTitle = "";
    /// <summary>预览说明：运行范围、执行实例与计算时间用的时区；配置无效时为空。</summary>
    [ObservableProperty] private string _previewDetail = "";
    /// <summary>接下来几次执行时间；快捷键触发或配置无效时为空。</summary>
    [ObservableProperty] private IReadOnlyList<PuloniaTriggerNextRun> _nextRuns = [];
    /// <summary>配置无效的原因，有效时为空；不把非法配置提交到存储。</summary>
    [ObservableProperty] private string _previewError = "";
    /// <summary>当前草稿是否通过全部校验。</summary>
    [ObservableProperty] private bool _isValid;

    /// <summary>定时触发使用的执行时间编辑器（简单设置 / Cron），其表达式是唯一日程数据源。</summary>
    public PuloniaScheduleEditorViewModel ScheduleEditor { get; }

    /// <summary>是否编辑热键配置。</summary>
    public bool IsHotkey => _original.Kind == PuloniaTaskTriggerKind.Hotkey;
    /// <summary>是否编辑日程配置。</summary>
    public bool IsSchedule => !IsHotkey;
    /// <summary>捕获控件识别的类型名称，与快捷键设置页保持一致。</summary>
    public string HotkeyTypeName => HotkeyType.ToChineseName();
    /// <summary>快捷键类型选项，使用界面展示的本地化名称。</summary>
    public IReadOnlyDictionary<HotKeyTypeEnum, string> HotkeyTypes { get; } = new Dictionary<HotKeyTypeEnum, string>
    {
        [HotKeyTypeEnum.KeyboardMonitor] = HotKeyTypeEnum.KeyboardMonitor.ToLocalizedName(),
        [HotKeyTypeEnum.GlobalRegister] = HotKeyTypeEnum.GlobalRegister.ToLocalizedName()
    };
    /// <summary>当前热键类型支持的输入及生效条件。</summary>
    public string HotkeyHelp => HotkeyType == HotKeyTypeEnum.GlobalRegister
        ? "支持组合键或功能键；普通键要搭配 Ctrl / Alt / Win，F12 为系统保留。"
        : "支持键盘单键或鼠标侧键，不支持组合键；启动功能、开启键鼠监听且游戏在前台时生效。";
    /// <summary>原神服务器使用的固定时区选项。</summary>
    public IReadOnlyDictionary<PuloniaTaskServerTimeZone, string> ServerTimeZones { get; }
        = new Dictionary<PuloniaTaskServerTimeZone, string>
        {
            [PuloniaTaskServerTimeZone.UtcPlus8] = "UTC+8｜天空岛/世界树",
            [PuloniaTaskServerTimeZone.Europe] = "UTC+1｜欧服",
            [PuloniaTaskServerTimeZone.America] = "UTC-5｜美服"
        };
    /// <summary>忙碌策略的用户文本。</summary>
    public IReadOnlyDictionary<PuloniaTaskBusyPolicy, string> BusyPolicies { get; } = new Dictionary<PuloniaTaskBusyPolicy, string>
    {
        [PuloniaTaskBusyPolicy.Skip] = "跳过或合并（推荐）",
        [PuloniaTaskBusyPolicy.QueueOnce] = "运行完后再排一次",
        [PuloniaTaskBusyPolicy.StopCurrent] = "停止当前任务，优先执行"
    };
    /// <summary>完整计划或编辑树内可选子树。</summary>
    public IReadOnlyDictionary<string, string> Targets { get; }

    /// <summary>计划的运行账户设置；指定账户时执行实例只能选一个（同一账户不能同时运行）。</summary>
    private readonly string? _planAccountId;

    /// <summary>正在由编辑器批量设置执行实例的选择，选项回调不重复处理。</summary>
    private bool _applyingInstanceSelection;

    /// <summary>
    /// 定时触发器的执行实例选项（统筹设计 9.5）：主实例、桌面分身与已建立的云原神实例，不要求在线；热键触发器不使用。
    /// </summary>
    public ObservableCollection<PuloniaTriggerInstanceOptionViewModel> InstanceOptions { get; } = [];

    /// <summary>执行实例是否可多选：计划没有指定账户时可选多个，指定账户时只能选一个。</summary>
    public bool IsInstanceMultiSelect => _planAccountId is null;

    /// <summary>执行实例的说明文字。</summary>
    public string InstanceHint => IsHotkey
        ? "计划热键只在主实例生效。"
        : (IsInstanceMultiSelect ? "" : "计划指定了运行账户，同一账户不能同时在多个实例运行，只能选一个执行实例。")
          + "到点时由执行实例自己检查并运行，实例需要开着；没开时，启动后按补触发规则处理。";

    /// <summary>从计划和触发器建立独立草稿。</summary>
    /// <param name="trigger">要编辑的触发器</param>
    /// <param name="plan">触发器所属计划</param>
    /// <param name="instances">可选为执行实例的实例；为空时只有主实例</param>
    public PuloniaTaskTriggerEditorViewModel(PuloniaTaskTrigger trigger, PuloniaTaskPlan plan,
        IReadOnlyList<(string Key, string Name)>? instances = null)
    {
        _original = trigger.Clone();
        _planAccountId = plan.AccountId;
        BuildInstanceOptions(instances ?? [(PuloniaInstanceKey.Primary, PuloniaInstanceKey.Describe(PuloniaInstanceKey.Primary))]);
        ScheduleEditor = new PuloniaScheduleEditorViewModel(trigger.Cron);
        ScheduleEditor.PropertyChanged += OnScheduleEditorPropertyChanged;
        Enabled = trigger.Enabled; ServerTimeZone = trigger.ServerTimeZone;
        HotkeyType = trigger.HotkeyType; Hotkey = HotKey.FromString(trigger.Hotkey);
        TargetTaskId = trigger.TargetTaskId ?? "";
        WindowMinutes = trigger.WindowMinutes.ToString(CultureInfo.InvariantCulture);
        CatchUp = trigger.CatchUp; BusyPolicy = trigger.BusyPolicy;
        var targets = new Dictionary<string, string> { [""] = "整个计划" };
        AddTargets(plan.RootTask, targets, 0);
        Targets = targets;
        _initializing = false;
        RefreshPreview();
    }

    /// <summary>
    /// 建立执行实例选项并按已保存的配置选中：执行实例为空表示只在主实例执行；指定账户的计划只保留第一个。
    /// 已保存但不在列表中的实例也加入，便于看到并取消。
    /// </summary>
    /// <param name="instances">可选的实例</param>
    private void BuildInstanceOptions(IReadOnlyList<(string Key, string Name)> instances)
    {
        var saved = _original.Instances.Count == 0 ? [PuloniaInstanceKey.Primary] : _original.Instances.ToList();
        if (!IsInstanceMultiSelect && saved.Count > 1)
            saved = [saved[0]];
        var rows = instances.ToList();
        foreach (var key in saved.Where(key => rows.All(row => row.Key != key)))
            rows.Add((key, PuloniaInstanceKey.Describe(key)));
        _applyingInstanceSelection = true;
        try
        {
            foreach (var (key, name) in rows)
                InstanceOptions.Add(new PuloniaTriggerInstanceOptionViewModel(key, name, OnInstanceSelectionChanged)
                {
                    IsMultiSelect = IsInstanceMultiSelect, IsSelected = saved.Contains(key)
                });
        }
        finally
        {
            _applyingInstanceSelection = false;
        }
    }

    /// <summary>用户勾选或取消执行实例：只能单选时选中一个即取消其他；然后重新校验。</summary>
    /// <param name="option">变化的选项</param>
    private void OnInstanceSelectionChanged(PuloniaTriggerInstanceOptionViewModel option)
    {
        if (_applyingInstanceSelection)
            return;
        if (!IsInstanceMultiSelect && option.IsSelected)
        {
            _applyingInstanceSelection = true;
            try
            {
                foreach (var other in InstanceOptions.Where(other => !ReferenceEquals(other, option)))
                    other.IsSelected = false;
            }
            finally
            {
                _applyingInstanceSelection = false;
            }
        }
        if (!_initializing) RefreshPreview();
    }

    /// <summary>以稳定节点 ID 建立范围选项，不把运行地址或外部引用展开节点写回计划。</summary>
    private static void AddTargets(PuloniaTask task, Dictionary<string, string> targets, int depth)
    {
        if (depth > 0) targets[task.Id] = new string('　', depth - 1) + task.Name;
        foreach (var child in task.Children) AddTargets(child, targets, depth + 1);
    }

    /// <summary>字段变化后更新预览。</summary>
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_initializing || e.PropertyName is nameof(PreviewTitle) or nameof(PreviewDetail) or nameof(NextRuns)
                or nameof(PreviewError) or nameof(IsValid)) return;
        RefreshPreview();
    }

    /// <summary>表达式或简单设置的校验结果变化后刷新父编辑器的校验与执行预览。</summary>
    private void OnScheduleEditorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_initializing && e.PropertyName is nameof(PuloniaScheduleEditorViewModel.Expression)
                or nameof(PuloniaScheduleEditorViewModel.ValidationError))
            RefreshPreview();
    }

    /// <summary>切换类型时清空不兼容的旧键值并等待用户重新捕获，同步输入规则、帮助和预览，不将组合键偷偷转换成监听单键。</summary>
    partial void OnHotkeyTypeChanged(HotKeyTypeEnum value)
    {
        if (!_initializing) Hotkey = HotKey.None;
        OnPropertyChanged(nameof(HotkeyTypeName));
        OnPropertyChanged(nameof(HotkeyHelp));
    }

    /// <summary>卡片开关只同步已保存的启用状态与生效点，其他未保存字段继续保留为草稿。</summary>
    public void SynchronizeEnabled(PuloniaTaskTrigger saved)
    {
        _original.Enabled = saved.Enabled;
        _original.ActivatedAtUtc = saved.ActivatedAtUtc;
        Enabled = saved.Enabled;
    }

    /// <summary>解析整数输入，不允许浮点截断或静默修正。</summary>
    private static int Number(string value, string label, int min, int max)
    {
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var result) || result < min || result > max)
            throw new FormatException($"{label}必须是 {min}—{max} 的整数。");
        return result;
    }

    /// <summary>创建已校验的提交副本，并用当前时间标记本次配置版本。</summary>
    public PuloniaTaskTrigger CreateTrigger()
    {
        var result = BuildTrigger();
        result.ActivatedAtUtc = DateTimeOffset.UtcNow;
        return result;
    }

    /// <summary>构造用于校验和预览的草稿，不改变配置版本。</summary>
    private PuloniaTaskTrigger BuildTrigger()
    {
        var result = _original.Clone();
        result.Enabled = Enabled; result.ServerTimeZone = ServerTimeZone;
        result.Hotkey = Hotkey.ToString(); result.HotkeyType = HotkeyType;
        result.TargetTaskId = string.IsNullOrEmpty(TargetTaskId) ? null : TargetTaskId;
        result.WindowMinutes = Number(WindowMinutes, "允许延迟启动（分钟）", 1, 10080);
        result.CatchUp = CatchUp; result.BusyPolicy = BusyPolicy;
        if (IsSchedule)
        {
            // 简单设置有误（如每周未选任何一天）时阻止保存，提示比 Cron 解析错误更直观
            if (ScheduleEditor.ValidationError is { } scheduleError)
                throw new FormatException(scheduleError);
            result.Cron = ScheduleEditor.Expression.Trim();
            // 执行实例：只选主实例时保存为空（只在主实例执行），否则按列表顺序保存所选实例键
            var selected = InstanceOptions.Where(option => option.IsSelected).Select(option => option.InstanceKey).ToList();
            if (selected.Count == 0)
                throw new FormatException("请至少选择一个执行实例。");
            result.Instances = selected is [PuloniaInstanceKey.Primary] ? [] : selected;
        }
        else
            // 计划热键只在主实例生效，热键触发器没有执行实例
            result.Instances = [];
        PuloniaTaskSchedule.Validate(result);
        // 计划校验不检查键位组合，保存前由热键规则拦截当前模式不支持的键。
        if (IsHotkey)
            PuloniaTaskHotkeyValidator.Validate(result);
        return result;
    }

    /// <summary>预览触发规则、运行位置和接下来五次执行（服务器时间，与本机时间不同时附注本机时间）；非法配置展示原因并阻止保存。</summary>
    private void RefreshPreview()
    {
        try
        {
            var trigger = BuildTrigger();
            var scope = Targets.TryGetValue(TargetTaskId, out var target) ? target.Trim('　') : "运行范围已不存在";
            if (IsHotkey)
            {
                ShowPreview("按下 " + trigger.Hotkey, $"{scope} · {PuloniaInstanceKey.Describe(PuloniaInstanceKey.Primary)}", []);
                return;
            }
            var nextRuns = ListNextRuns(trigger);
            var instances = string.Join("、", InstanceOptions.Where(option => option.IsSelected).Select(option => option.InstanceName));
            ShowPreview(PuloniaCronDescriber.Describe(trigger.Cron),
                $"{scope} · {instances} · 服务器时间 UTC{((int)trigger.ServerTimeZone).ToString("+0;-0", CultureInfo.InvariantCulture)}"
                + (nextRuns.Count > 0 ? "" : " · 未来八年没有可执行时间"), nextRuns);
        }
        catch (Exception ex)
        {
            ShowPreview("设置还不完整", "", [], ex.Message);
        }
    }

    /// <summary>更新预览的各部分；没有错误时允许保存。</summary>
    /// <param name="title">预览标题</param>
    /// <param name="detail">预览说明</param>
    /// <param name="nextRuns">接下来几次执行时间</param>
    /// <param name="error">配置无效的原因；有效时为空</param>
    private void ShowPreview(string title, string detail, IReadOnlyList<PuloniaTriggerNextRun> nextRuns, string error = "")
    {
        PreviewTitle = title;
        PreviewDetail = detail;
        NextRuns = nextRuns;
        PreviewError = error;
        IsValid = error.Length == 0;
    }

    /// <summary>按触发器的服务器时区计算接下来五次执行时间。</summary>
    /// <param name="trigger">已校验的定时触发器</param>
    /// <returns>按先后排列的执行时间；没有可执行时间时为空。</returns>
    private static IReadOnlyList<PuloniaTriggerNextRun> ListNextRuns(PuloniaTaskTrigger trigger)
    {
        var utcOffset = PuloniaTaskSchedule.GetUtcOffset(trigger.ServerTimeZone);
        var cron = new PuloniaCronExpression(trigger.Cron);
        var culture = CultureInfo.GetCultureInfo("zh-CN");
        var runs = new List<PuloniaTriggerNextRun>();
        var after = DateTimeOffset.UtcNow;
        for (var index = 0; index < 5; index++)
        {
            var next = cron.Next(after, utcOffset);
            if (next is null) break;
            var server = next.Value.ToOffset(utcOffset);
            // 本机时区与服务器时区不同时附注本机时间，避免用户按本机时钟误判
            var localOffset = TimeZoneInfo.Local.GetUtcOffset(next.Value);
            var localText = localOffset == utcOffset ? "" : "本机 " + next.Value.ToOffset(localOffset).ToString("MM-dd HH:mm", culture);
            runs.Add(new PuloniaTriggerNextRun(server.ToString("MM-dd ddd", culture), server.ToString("HH:mm", culture), localText, index == 0));
            after = next.Value;
        }
        return runs;
    }
}

/// <summary>执行预览中的一次执行时间。</summary>
/// <param name="Date">服务器日期与星期，例如“12-24 周四”。</param>
/// <param name="Time">服务器时刻，例如“04:00”。</param>
/// <param name="LocalText">与服务器时区不同时附注的本机时间；相同时为空。</param>
/// <param name="IsFirst">是否为最近一次，界面用强调色标出。</param>
public sealed record PuloniaTriggerNextRun(string Date, string Time, string LocalText, bool IsFirst);
