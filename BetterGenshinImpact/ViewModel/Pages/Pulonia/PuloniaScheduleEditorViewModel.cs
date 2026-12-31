using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using BetterGenshinImpact.Pulonia.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Pages.Pulonia;

/// <summary>
/// 定时触发的执行时间编辑器：默认使用“重复方式 + 时间”的简单设置，可切换为 Cron 表达式。
/// 两种模式都只输出 <see cref="Expression"/> 这一份 Cron，调度器不感知编辑模式。
/// </summary>
public partial class PuloniaScheduleEditorViewModel : ObservableObject
{
    /// <summary>从 Cron 回填简单设置时暂停自动生成表达式。</summary>
    private bool _loading;

    /// <summary>最终提交给调度器的五段 Cron 表达式。</summary>
    [ObservableProperty] private string _expression;

    /// <summary>是否使用 Cron 表达式编辑（高级模式）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSimple), nameof(IsWeekly), nameof(IsMonthly), nameof(IsEveryHours), nameof(IsLateMonthDay))]
    private bool _isAdvanced;

    /// <summary>简单设置的重复方式。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWeekly), nameof(IsMonthly), nameof(IsEveryHours), nameof(IsLateMonthDay))]
    private PuloniaSimpleRepeat _repeat;

    /// <summary>执行的小时；“每隔几小时”时为起始小时。</summary>
    [ObservableProperty] private int _hour = 4;

    /// <summary>执行的分钟。</summary>
    [ObservableProperty] private int _minute;

    /// <summary>每月执行的日期。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLateMonthDay))]
    private int _monthDay = 1;

    /// <summary>“每隔几小时”的间隔。</summary>
    [ObservableProperty] private int _intervalHours = 6;

    /// <summary>简单设置自身的错误（例如每周没有选择任何一天）；为空表示可以保存。</summary>
    [ObservableProperty] private string? _validationError;

    /// <summary>Cron 模式下当前输入的含义或错误说明。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CronError))]
    private string _cronMeaning = "";

    /// <summary>Cron 模式下当前输入是否无效。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CronError))]
    private bool _isCronInvalid;

    /// <summary>Cron 模式下输入框下方的错误；有效时为空，含义显示在执行预览中。</summary>
    public string CronError => IsCronInvalid ? CronMeaning : "";

    /// <summary>从无法用简单设置表示的 Cron 切回简单设置时的提示，说明原表达式会被替换。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReplaceNotice))]
    private string _replaceNotice = "";

    /// <summary>是否使用简单设置。</summary>
    public bool IsSimple => !IsAdvanced;

    /// <summary>是否需要选择星期；Cron 模式下不需要，下面两项相同。</summary>
    public bool IsWeekly => IsSimple && Repeat == PuloniaSimpleRepeat.Weekly;

    /// <summary>是否需要选择每月日期。</summary>
    public bool IsMonthly => IsSimple && Repeat == PuloniaSimpleRepeat.Monthly;

    /// <summary>是否为“每隔几小时”，时间含义变为起始时间。</summary>
    public bool IsEveryHours => IsSimple && Repeat == PuloniaSimpleRepeat.EveryHours;

    /// <summary>每月 29—31 日在部分月份不存在，需要提示会跳过。</summary>
    public bool IsLateMonthDay => IsMonthly && MonthDay > 28;

    /// <summary>是否显示替换提示。</summary>
    public bool HasReplaceNotice => ReplaceNotice.Length > 0;

    /// <summary>重复方式选项。</summary>
    public IReadOnlyDictionary<PuloniaSimpleRepeat, string> Repeats { get; } = new Dictionary<PuloniaSimpleRepeat, string>
    {
        [PuloniaSimpleRepeat.Daily] = "每天",
        [PuloniaSimpleRepeat.Weekly] = "每周",
        [PuloniaSimpleRepeat.Monthly] = "每月",
        [PuloniaSimpleRepeat.EveryHours] = "每隔几小时"
    };

    /// <summary>小时选项，两位数显示。</summary>
    public IReadOnlyDictionary<int, string> Hours { get; } = Enumerable.Range(0, 24).ToDictionary(value => value, value => value.ToString("D2"));

    /// <summary>分钟选项，两位数显示。</summary>
    public IReadOnlyDictionary<int, string> Minutes { get; } = Enumerable.Range(0, 60).ToDictionary(value => value, value => value.ToString("D2"));

    /// <summary>每月日期选项。</summary>
    public IReadOnlyDictionary<int, string> MonthDays { get; } = Enumerable.Range(1, 31).ToDictionary(value => value, value => $"{value} 日");

    /// <summary>间隔小时选项，只提供能整除 24 的值。</summary>
    public IReadOnlyDictionary<int, string> IntervalHourOptions { get; }
        = PuloniaSimpleSchedule.IntervalHourOptions.ToDictionary(value => value, value => value == 1 ? "每 1 小时" : $"每 {value} 小时");

    /// <summary>星期多选项，周一在前。</summary>
    public ObservableCollection<PuloniaWeekdayOptionViewModel> WeekdayOptions { get; }

    /// <summary>Cron 模式下可一键填入的常用写法，同时充当示例。</summary>
    public IReadOnlyDictionary<string, string> CronExamples { get; } = new Dictionary<string, string>
    {
        ["每天 04:00"] = "0 4 * * *",
        ["每天 04:00 和 16:00"] = "0 4,16 * * *",
        ["工作日 09:00"] = "0 9 * * 1-5",
        ["每周一 04:00"] = "0 4 * * 1",
        ["每 6 小时"] = "0 */6 * * *",
        ["每 30 分钟"] = "*/30 * * * *"
    };

    /// <summary>使用已有表达式建立编辑器：能识别为简单日程时打开简单设置，否则打开 Cron 模式。</summary>
    /// <param name="expression">已保存的 Cron 表达式。</param>
    public PuloniaScheduleEditorViewModel(string expression)
    {
        _expression = expression;
        WeekdayOptions = new ObservableCollection<PuloniaWeekdayOptionViewModel>(PuloniaSimpleSchedule.WeekdayDisplayOrder
            .Select(value => new PuloniaWeekdayOptionViewModel(value, PuloniaSimpleSchedule.WeekdayName(value)[1..], ApplySimple)));
        if (PuloniaSimpleSchedule.TryParse(expression, out var simple))
            LoadSimple(simple);
        else
        {
            // 默认星期选周一（原神周常刷新日），便于之后切换到“每周”
            LoadSimple(new PuloniaSimpleSchedule());
            IsAdvanced = true;
        }
        RefreshCronMeaning();
    }

    /// <summary>切换到 Cron 模式：输入框直接带出当前设置对应的表达式。</summary>
    [RelayCommand]
    private void UseAdvanced()
    {
        // 简单设置有误时表达式仍保留上一次的有效值，进入 Cron 模式后由 Cron 校验接管
        ValidationError = null;
        ReplaceNotice = "";
        IsAdvanced = true;
        RefreshCronMeaning();
    }

    /// <summary>切换到简单设置：能识别的 Cron 原样回填；不能识别时提示原表达式将被替换。</summary>
    [RelayCommand]
    private void UseSimple()
    {
        var current = Expression.Trim();
        if (PuloniaSimpleSchedule.TryParse(current, out var simple))
        {
            LoadSimple(simple);
            ReplaceNotice = "";
        }
        else
            ReplaceNotice = string.IsNullOrEmpty(current)
                ? ""
                : $"原 Cron「{current}」无法用简单设置表示，已改为下面的设置。点“放弃修改”可以恢复。";
        IsAdvanced = false;
        ApplySimple();
    }

    /// <summary>填入一个常用 Cron 写法。</summary>
    /// <param name="expression">示例表达式。</param>
    [RelayCommand]
    private void ApplyCronExample(string expression) => Expression = expression;

    /// <summary>表达式变化后刷新含义说明。</summary>
    partial void OnExpressionChanged(string value) => RefreshCronMeaning();

    /// <summary>重复方式变化后重新生成表达式。</summary>
    partial void OnRepeatChanged(PuloniaSimpleRepeat value) => ApplySimple();

    /// <summary>小时变化后重新生成表达式。</summary>
    partial void OnHourChanged(int value) => ApplySimple();

    /// <summary>分钟变化后重新生成表达式。</summary>
    partial void OnMinuteChanged(int value) => ApplySimple();

    /// <summary>每月日期变化后重新生成表达式。</summary>
    partial void OnMonthDayChanged(int value) => ApplySimple();

    /// <summary>间隔变化后重新生成表达式。</summary>
    partial void OnIntervalHoursChanged(int value) => ApplySimple();

    /// <summary>把简单日程回填到各个选择框，不触发重新生成。</summary>
    /// <param name="schedule">识别出的简单日程。</param>
    private void LoadSimple(PuloniaSimpleSchedule schedule)
    {
        _loading = true;
        try
        {
            Repeat = schedule.Repeat;
            Hour = schedule.Hour;
            Minute = schedule.Minute;
            MonthDay = schedule.MonthDay;
            IntervalHours = schedule.IntervalHours;
            // 非“每周”时保留默认的周一，避免切到“每周”后什么都没选
            var weekdays = schedule.Repeat == PuloniaSimpleRepeat.Weekly ? schedule.Weekdays : [1];
            foreach (var option in WeekdayOptions)
                option.IsSelected = weekdays.Contains(option.Value);
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>简单设置任一选项变化后生成表达式；设置有误时保留旧表达式并给出错误。</summary>
    private void ApplySimple()
    {
        if (_loading || IsAdvanced)
            return;
        var schedule = new PuloniaSimpleSchedule
        {
            Repeat = Repeat,
            Hour = Hour,
            Minute = Minute,
            MonthDay = MonthDay,
            IntervalHours = IntervalHours,
            Weekdays = WeekdayOptions.Where(option => option.IsSelected).Select(option => option.Value).ToHashSet()
        };
        try
        {
            Expression = schedule.ToCron();
            ValidationError = null;
        }
        catch (FormatException ex)
        {
            ValidationError = ex.Message;
        }
    }

    /// <summary>校验 Cron 并给出普通话含义，错误时显示原因。</summary>
    private void RefreshCronMeaning()
    {
        try
        {
            _ = new PuloniaCronExpression(Expression.Trim());
            CronMeaning = "含义：" + PuloniaCronDescriber.Describe(Expression);
            IsCronInvalid = false;
        }
        catch (FormatException ex)
        {
            CronMeaning = ex.Message;
            IsCronInvalid = true;
        }
    }
}

/// <summary>星期多选中的一项。</summary>
public partial class PuloniaWeekdayOptionViewModel : ObservableObject
{
    /// <summary>选中状态变化后的回调，由编辑器重新生成表达式。</summary>
    private readonly Action _changed;

    /// <summary>Cron 星期数值，0 为周日。</summary>
    public int Value { get; }

    /// <summary>按钮上显示的短名称，例如“一”。</summary>
    public string Name { get; }

    /// <summary>是否选中。</summary>
    [ObservableProperty] private bool _isSelected;

    /// <summary>建立星期选项。</summary>
    /// <param name="value">Cron 星期数值。</param>
    /// <param name="name">短名称。</param>
    /// <param name="changed">选中状态变化回调。</param>
    public PuloniaWeekdayOptionViewModel(int value, string name, Action changed)
    {
        Value = value;
        Name = name;
        _changed = changed;
    }

    /// <summary>通知编辑器重新生成表达式。</summary>
    partial void OnIsSelectedChanged(bool value) => _changed();
}
