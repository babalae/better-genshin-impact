using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.ResinPlan;
using BetterGenshinImpact.GameTask.ResinPlan.Calendar;
using BetterGenshinImpact.Service.I18n;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.ViewModel.SoloTaskSettings;

/// <summary>
/// 体力计划设置页的预览：按填写的体力、当前选择和活动日历，推算本次体力会用在哪里。
/// 填写的体力和模拟时间都不写入计划参数，因此不经过设置页的提交流程。
/// </summary>
public sealed partial class ResinPlanPreviewViewModel : ObservableObject
{
    /// <summary>日历显示的天数，从前一天开始。</summary>
    private const int CalendarDays = 21;

    /// <summary>每隔几天显示一个日期，避免窄窗口下文字重叠。</summary>
    private const int DayLabelInterval = 3;

    /// <summary>游戏每日刷新的时刻，日历按游戏日划分。</summary>
    private static readonly TimeSpan DailyReset = TimeSpan.FromHours(4);

    /// <summary>日历各行的活动及名称。</summary>
    private static (ResinCalendarEvent Event, string Name)[] CalendarEvents =>
    [
        (ResinCalendarEvent.LeyLineOverflow, T("地脉移涌")),
        (ResinCalendarEvent.MaterialOverflow, T("盛材移涌")),
        (ResinCalendarEvent.BlessingOverflow, T("祝圣移涌")),
        (ResinCalendarEvent.StygianBurst, T("紊乱爆发期"))
    ];

    /// <summary>上次填写的体力；切换任务会重建设置页，程序运行期间保留填写的内容。只在界面线程访问。</summary>
    private static (int Original, int Condensed) _lastStock = (200, 0);

    /// <summary>体力计划使用的服务器时间；隔离环境下为 null，使用本机时间。</summary>
    private readonly ResinPlanClock? _clock;

    /// <summary>活动日历服务；隔离环境下为 null，使用内置日历。</summary>
    private readonly ResinEventCalendarService? _calendar;

    /// <summary>最近一次的体力去向选择。</summary>
    private ResinPlanOptions _options = new();

    /// <summary>构造期间读取初始值，不触发重新推算。</summary>
    private readonly bool _isReady;

    /// <summary>填写的原粹树脂。</summary>
    [ObservableProperty] private int _original = _lastStock.Original;

    /// <summary>填写的浓缩树脂。</summary>
    [ObservableProperty] private int _condensed = _lastStock.Condensed;

    /// <summary>本次体力去向，按执行顺序排列。</summary>
    [ObservableProperty] private IReadOnlyList<ResinPlanPreviewUse> _uses = [];

    /// <summary>消耗与剩余的合计说明。</summary>
    [ObservableProperty] private string _summary = string.Empty;

    /// <summary>各设置行的预计结果，键为阶段名；没有内容的阶段为空列表。</summary>
    [ObservableProperty] private IReadOnlyDictionary<string, IReadOnlyList<ResinPlanPreviewLine>> _lines = GroupLines([]);

    /// <summary>日历的日期列。</summary>
    [ObservableProperty] private IReadOnlyList<ResinCalendarDay> _days = [];

    /// <summary>日历的活动行。</summary>
    [ObservableProperty] private IReadOnlyList<ResinCalendarRow> _calendarRows = [];

    /// <summary>日历数据来源说明。</summary>
    [ObservableProperty] private string _calendarSource = string.Empty;

    /// <summary>预览使用的服务器时间。</summary>
    [ObservableProperty] private string _timeText = string.Empty;

    /// <summary>是否使用模拟时间。</summary>
    [ObservableProperty] private bool _isSimulating;

    /// <summary>模拟的日期。</summary>
    [ObservableProperty] private DateTime _simulatedDate;

    /// <summary>模拟的小时。</summary>
    [ObservableProperty] private int _simulatedHour;

    /// <summary>模拟的分钟。</summary>
    [ObservableProperty] private int _simulatedMinute;

    /// <summary>是否显示模拟时间设置；只在附加调试器时显示。</summary>
    public bool CanSimulateTime => _clock?.CanSimulate == true;

    /// <summary>预览使用的服务器时间。</summary>
    private DateTime Now => _clock?.Now ?? DateTime.Now;

    /// <summary>创建预览，并在后台更新活动日历。</summary>
    /// <param name="clock">体力计划使用的服务器时间。</param>
    /// <param name="calendar">活动日历服务。</param>
    public ResinPlanPreviewViewModel(ResinPlanClock? clock, ResinEventCalendarService? calendar)
    {
        _clock = clock;
        _calendar = calendar;
        var now = Now;
        _isSimulating = clock?.SimulatedTime is not null;
        _simulatedDate = now.Date;
        _simulatedHour = now.Hour;
        _simulatedMinute = now.Minute;
        _isReady = true;
        RefreshCalendar();
        _ = LoadCalendarAsync();
    }

    /// <summary>按新的选择重新推算。</summary>
    /// <param name="options">体力去向的选择。</param>
    public void Update(ResinPlanOptions options)
    {
        _options = options;
        Refresh();
    }

    /// <summary>填写的体力变化后重新推算。</summary>
    partial void OnOriginalChanged(int value) => OnStockChanged();

    /// <summary>填写的体力变化后重新推算。</summary>
    partial void OnCondensedChanged(int value) => OnStockChanged();

    /// <summary>开启或关闭模拟时间。</summary>
    partial void OnIsSimulatingChanged(bool value) => ApplySimulatedTime();

    /// <summary>修改模拟的日期。</summary>
    partial void OnSimulatedDateChanged(DateTime value) => ApplySimulatedTime();

    /// <summary>修改模拟的小时。</summary>
    partial void OnSimulatedHourChanged(int value) => ApplySimulatedTime();

    /// <summary>修改模拟的分钟。</summary>
    partial void OnSimulatedMinuteChanged(int value) => ApplySimulatedTime();

    /// <summary>记住填写的体力并重新推算。</summary>
    private void OnStockChanged()
    {
        _lastStock = (Original, Condensed);
        Refresh();
    }

    /// <summary>把模拟时间写入体力计划时钟，预览与之后的运行都会使用它。</summary>
    private void ApplySimulatedTime()
    {
        if (!_isReady || _clock is null)
        {
            return;
        }

        _clock.SimulatedTime = IsSimulating ? SimulatedDate.Date.AddHours(SimulatedHour).AddMinutes(SimulatedMinute) : null;
        RefreshCalendar();
        Refresh();
    }

    /// <summary>联网更新日历；失败时服务沿用内置数据。</summary>
    private async Task LoadCalendarAsync()
    {
        if (_calendar is null)
        {
            return;
        }

        await _calendar.LoadAsync();
        RefreshCalendar();
        Refresh();
    }

    /// <summary>重新推算体力去向，并分到各设置行。</summary>
    private void Refresh()
    {
        // 1. 推算
        var calendar = _calendar?.Current ?? ResinEventCalendar.BuiltIn;
        var preview = ResinPlanPreview.Create(_options, calendar.CreateReport(Now),
            new ResinPlanStock(Original, ResinPlanBudget.OriginalCapacity, Condensed));

        // 2. 体力去向：只列出会执行的步骤
        var runs = preview.Steps.Where(step => step.State == ResinPlanPreviewState.Run).ToList();
        Uses = runs.Select((step, index) => new ResinPlanPreviewUse(DescribeName(step.Item), DescribeUse(step), index == 0)).ToArray();
        var left = Format("剩余 {0} 原粹、{1} 浓缩", preview.Left.Original, preview.Left.KnownCondensed);
        var dependsOnDemand = runs.Any(step => step.Item.DependsOnDemand);
        var summary = preview.SpentPoints == 0 ? Format("按当前设置不会消耗体力，{0}", left)
            : dependsOnDemand ? Format("最多消耗 {0} 点体力，{1}", preview.SpentPoints, left) : Format("预计消耗 {0} 点体力，{1}", preview.SpentPoints, left);
        if (dependsOnDemand)
        {
            // 养成需求只有游戏内才知道，同时说明需求不足时体力去哪里
            var standby = preview.Steps.Where(step => step.State == ResinPlanPreviewState.Standby).Select(step => DescribeName(step.Item)).ToArray();
            summary += standby.Length > 0
                ? Format("。养成需求用不完时，剩余体力用于：{0}", string.Join("、", standby))
                : T("。养成需求用不完时，剩余体力保留");
        }

        Summary = summary;

        // 3. 各设置行的结果
        var lines = preview.Steps.Select(step => (step.Item.Stage, Line: new ResinPlanPreviewLine(Describe(step), step.State))).ToList();
        if (_options.EventPriority && lines.All(line => line.Stage != ResinPlanStage.Event))
        {
            lines.Add((ResinPlanStage.Event, new ResinPlanPreviewLine(T("当前没有进行中的移涌活动或紊乱爆发期。"), ResinPlanPreviewState.Skip)));
        }

        // 爆发期的危战已提前到活动阶段，在它自己的设置行说明，避免看起来没有安排
        if (preview.Steps.Any(step => step.Item is { Stage: ResinPlanStage.Event, Overflow: null, SkipCode: null }))
        {
            lines.Add((ResinPlanStage.Stygian, new ResinPlanPreviewLine(T("紊乱爆发期进行中，已提前执行，见上方“活动双倍”。"), ResinPlanPreviewState.Run)));
        }

        Lines = GroupLines(lines);
    }

    /// <summary>重新生成日历；当前时间或日历数据变化后调用。</summary>
    private void RefreshCalendar()
    {
        var now = Now;
        var calendar = _calendar?.Current ?? ResinEventCalendar.BuiltIn;
        var today = (now - DailyReset).Date;
        var dates = Enumerable.Range(-1, CalendarDays).Select(offset => today.AddDays(offset)).ToArray();
        Days = dates.Select(date => new ResinCalendarDay(
            (date - today).Days % DayLabelInterval == 0 ? date.ToString("M/d") : string.Empty, date == today)).ToArray();
        CalendarRows = CalendarEvents.Select(row =>
        {
            var window = calendar.FindCurrentOrNext(row.Event, now);
            return new ResinCalendarRow(row.Name, DescribeWindow(calendar, row.Event, window, now), window?.Contains(now) == true,
                dates.Select(date => new ResinCalendarCell(
                    calendar.IsOpen(row.Event, date + DailyReset, date.AddDays(1) + DailyReset), date == today)).ToArray());
        }).ToArray();
        TimeText = _clock?.SimulatedTime is null ? Format("服务器时间 {0:yyyy-MM-dd HH:mm}", now) : Format("模拟时间 {0:yyyy-MM-dd HH:mm}", now);
        CalendarSource = _calendar?.IsUpdated == true
            ? T("移涌活动时间来自原神 WIKI（BWIKI），紊乱爆发期按版本周期推算。")
            : T("移涌活动使用内置数据，紊乱爆发期按版本周期推算。");
    }

    /// <summary>描述活动的开放时间。</summary>
    /// <param name="calendar">活动日历。</param>
    /// <param name="kind">活动。</param>
    /// <param name="window">正在进行或即将开始的一期。</param>
    /// <param name="now">当前服务器时间。</param>
    /// <returns>说明文字。</returns>
    private static string DescribeWindow(ResinEventCalendar calendar, ResinCalendarEvent kind, ResinEventWindow? window, DateTime now)
    {
        if (window is null)
        {
            return calendar.FindPrevious(kind, now) is { } previous
                ? Format("暂无排期，上次 {0:yyyy/M/d}", previous.Start)
                : T("暂无排期");
        }

        return window.Contains(now)
            ? Format("进行中，{0:M/d HH:mm} 结束", window.End)
            : Format("{0:M/d HH:mm} 开始", window.Start);
    }

    /// <summary>描述一个步骤的预计结果。</summary>
    /// <param name="step">预览步骤。</param>
    /// <returns>说明文字；活动行包含多个步骤，前面加上步骤名称。</returns>
    private static string Describe(ResinPlanPreviewStep step)
    {
        // 排程给出的跳过原因本身已写明活动名称
        if (step.State == ResinPlanPreviewState.Skip)
        {
            return T(step.Message);
        }

        var text = step switch
        {
            { CraftedCount: > 0 } => Format("用 {0} 原粹合成 {1} 个浓缩", step.CraftedCount * ResinPlanBudget.CondensedPoints, step.CraftedCount),
            { State: ResinPlanPreviewState.Standby } => Format("备用：养成需求提前满足时，最多用 {0}", DescribeCost(step.Cost!)),
            { Item.DependsOnDemand: true } => Format("按养成需求领取，最多用 {0}", DescribeCost(step.Cost!)),
            _ => step.Cost!.IsClaimCountApproximate
                ? Format("约领取 {0} 次，用 {1}", step.Cost.Claims, DescribeCost(step.Cost))
                : Format("领取 {0} 次，用 {1}", step.Cost.Claims, DescribeCost(step.Cost))
        };
        if (step.Item.Stage != ResinPlanStage.Event)
        {
            return text;
        }

        return step.Item.DomainName.Length > 0
            ? $"{T(step.Item.Name)}（{step.Item.DomainName}）：{text}"
            : $"{T(step.Item.Name)}：{text}";
    }

    /// <summary>步骤名称；选定了首领或秘境时一并写出。</summary>
    /// <param name="item">排程步骤。</param>
    /// <returns>名称。</returns>
    private static string DescribeName(ResinPlanItem item)
        => item.Overflow is null && (item.Stage == ResinPlanStage.Boss || item.DomainName.Length > 0)
            ? $"{T(item.Name)}·{item.Target}"
            : T(item.Name);

    /// <summary>“本次体力去向”中一项的消耗说明。</summary>
    /// <param name="step">会执行的预览步骤。</param>
    /// <returns>消耗说明。</returns>
    private static string DescribeUse(ResinPlanPreviewStep step)
        => step.CraftedCount > 0 ? Format("{0} 个", step.CraftedCount)
            : step.Item.DependsOnDemand ? Format("最多 {0}", DescribeCost(step.Cost!))
            : DescribeCost(step.Cost!);

    /// <summary>描述消耗的树脂。</summary>
    /// <param name="cost">预计消耗。</param>
    /// <returns>例如“2 浓缩 + 60 原粹”。</returns>
    private static string DescribeCost(ResinPlanCost cost)
    {
        var parts = new List<string>();
        if (cost.CondensedClaims > 0)
        {
            parts.Add(Format("{0} 浓缩", cost.CondensedClaims));
        }

        if (cost.OriginalPoints > 0)
        {
            parts.Add(Format("{0} 原粹", cost.OriginalPoints));
        }

        return string.Join(" + ", parts);
    }

    /// <summary>按阶段名分组；每个阶段都有对应的键，供界面按索引绑定。</summary>
    /// <param name="lines">阶段与结果。</param>
    /// <returns>分组结果。</returns>
    private static IReadOnlyDictionary<string, IReadOnlyList<ResinPlanPreviewLine>> GroupLines(
        IReadOnlyList<(ResinPlanStage Stage, ResinPlanPreviewLine Line)> lines)
        => Enum.GetValues<ResinPlanStage>().ToDictionary(stage => stage.ToString(),
            IReadOnlyList<ResinPlanPreviewLine> (stage) => lines.Where(line => line.Stage == stage).Select(line => line.Line).ToArray());

    /// <summary>按界面语言翻译固定文字；没有译文时保持中文。</summary>
    /// <param name="key">简体中文原文。</param>
    /// <returns>译文。</returns>
    private static string T(string key) => I18nService.Instance.Translate(key);

    /// <summary>翻译带占位符的文字并填入内容。</summary>
    /// <param name="key">简体中文原文。</param>
    /// <param name="args">占位符内容。</param>
    /// <returns>译文。</returns>
    private static string Format(string key, params object[] args) => string.Format(T(key), args);
}
