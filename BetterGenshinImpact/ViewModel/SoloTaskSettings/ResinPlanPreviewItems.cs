using System.Collections.Generic;
using BetterGenshinImpact.GameTask.ResinPlan;

namespace BetterGenshinImpact.ViewModel.SoloTaskSettings;

/// <summary>设置行下方的一条预计结果。</summary>
/// <param name="Text">说明文字。</param>
/// <param name="State">预计结果，决定显示样式。</param>
public sealed record ResinPlanPreviewLine(string Text, ResinPlanPreviewState State);

/// <summary>“本次体力去向”中的一项。</summary>
/// <param name="Name">步骤名称。</param>
/// <param name="CostText">消耗说明。</param>
/// <param name="IsFirst">是否为第一项，第一项前不显示箭头。</param>
public sealed record ResinPlanPreviewUse(string Name, string CostText, bool IsFirst);

/// <summary>活动日历的一天。</summary>
/// <param name="Text">日期文字；从当前游戏日起每隔几天显示一次，其余为空。</param>
/// <param name="IsToday">是否为当前游戏日。</param>
public sealed record ResinCalendarDay(string Text, bool IsToday);

/// <summary>活动日历中某个活动的一天。</summary>
/// <param name="IsOpen">当天活动是否开放。</param>
/// <param name="IsToday">是否为当前游戏日。</param>
public sealed record ResinCalendarCell(bool IsOpen, bool IsToday);

/// <summary>活动日历的一行。</summary>
/// <param name="Name">活动名称。</param>
/// <param name="StatusText">进行中、即将开始或暂无排期的说明。</param>
/// <param name="IsActive">当前是否正在进行。</param>
/// <param name="Cells">与日期列对应的每一天。</param>
public sealed record ResinCalendarRow(string Name, string StatusText, bool IsActive, IReadOnlyList<ResinCalendarCell> Cells);
