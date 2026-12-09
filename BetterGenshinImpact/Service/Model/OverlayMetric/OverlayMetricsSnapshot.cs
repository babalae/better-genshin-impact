using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.Service.Model.OverlayMetric;

/// <summary>
/// 指标数值的告警级别，决定遮罩上数值的颜色。
/// </summary>
public enum OverlayMetricLevel
{
    /// <summary>正常</summary>
    Normal,

    /// <summary>需要注意</summary>
    Warning,

    /// <summary>异常</summary>
    Critical
}

/// <summary>
/// 遮罩指标栏中的单个指标。
/// </summary>
/// <param name="Name">指标栏中显示的短名称</param>
/// <param name="Value">格式化后的数值文本</param>
/// <param name="Level">数值的告警级别</param>
public sealed record OverlayMetricDisplayItem(string Name, string Value, OverlayMetricLevel Level = OverlayMetricLevel.Normal)
{
    public string DisplayText => $"{Name} {Value}";
}

/// <summary>
/// 遮罩指标栏中的一组指标，组与组之间用分隔线隔开。
/// </summary>
/// <param name="Name">分组名称</param>
/// <param name="Items">组内指标，按设置页顺序排列</param>
/// <param name="HasSeparator">是否在组前显示分隔线（第一组不显示）</param>
public sealed record OverlayMetricDisplayGroup(string Name, IReadOnlyList<OverlayMetricDisplayItem> Items, bool HasSeparator);

public sealed record OverlayMetricsSnapshot(IReadOnlyList<OverlayMetricDisplayGroup> Groups)
{
    public static OverlayMetricsSnapshot Empty { get; } = new([]);

    public string CombinedText => string.Join("   ", Groups.SelectMany(group => group.Items).Select(item => item.DisplayText));
}
