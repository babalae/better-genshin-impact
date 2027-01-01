using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.ViewModel.Windows.Pulonia;

/// <summary>
/// 设置项有效值的来源种类，编辑器据此显示来源图标；完整来源文字放在悬停说明中。
/// </summary>
public enum PuloniaSharedSettingSourceKind
{
    /// <summary>整条设置链都没有修改，使用默认值。</summary>
    Default,

    /// <summary>来自上层节点（计划、分组、引用）自身的修改。</summary>
    Inherited,

    /// <summary>本节点自身的修改。</summary>
    Own
}

/// <summary>
/// 设置项的有效值与来源。
/// </summary>
/// <param name="Value">有效值。</param>
/// <param name="Source">来源文字，例如“分组「蒙德」”。</param>
/// <param name="Kind">来源种类。</param>
public sealed record PuloniaSharedSettingEffectiveValue(JToken Value, string Source, PuloniaSharedSettingSourceKind Kind);
