using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.Pulonia.Services;

namespace BetterGenshinImpact.ViewModel.Pages.Pulonia;

/// <summary>任务树与一条龙清单上的共享设置标记：本节点覆盖数量。</summary>
public partial class PuloniaTaskNodeViewModel
{
    /// <summary>本节点自身覆盖的共享设置项数量。</summary>
    public int SharedSettingCount => _model.Settings.Count;

    /// <summary>本节点是否有自身的共享设置覆盖。</summary>
    public bool HasSharedSettings => _model.Settings.Count > 0;

    /// <summary>
    /// 本节点是否提供共享设置入口：分组、计划根和引用总是提供；叶子只有能力使用共享设置时提供。
    /// </summary>
    public bool UsesSharedSettings => !IsLeaf || _document.GetSharedSettingUsage(this).Keys is { Count: > 0 };

    /// <summary>计划标题下共享设置入口的文字（取计划根节点）：有修改时带上项数。</summary>
    public string SharedSettingsEntryText => HasSharedSettings ? $"计划共享设置（{SharedSettingCount}）" : "计划共享设置";

    /// <summary>共享设置摘要：本节点修改的项数；非叶子补充向下传播说明。</summary>
    public string SharedSettingsSummary
        => (HasSharedSettings ? $"本节点修改了 {SharedSettingCount} 项" : "本节点没有修改，全部沿用上层设置")
           + (IsLeaf ? "" : "；修改会传给下面所有任务");

    /// <summary>悬停说明：本节点覆盖的设置名和值。</summary>
    public string SharedSettingsToolTip
    {
        get
        {
            if (!HasSharedSettings)
                return string.Empty;
            var lines = new List<string> { $"本节点覆盖 {SharedSettingCount} 项共享设置：" };
            lines.AddRange(_model.Settings.Properties().Take(12).Select(property =>
                "· " + (PuloniaSettingCatalog.TryGet(property.Name, out var definition) ? definition.DisplayName : property.Name)
                     + "：" + PuloniaSharedSettingText.Format(property.Name, property.Value, _document.CombatTeams)));
            if (SharedSettingCount > 12)
                lines.Add($"… 另有 {SharedSettingCount - 12} 项");
            return string.Join("\n", lines);
        }
    }

    /// <summary>共享设置变化后刷新标记。</summary>
    internal void NotifySharedSettingsChanged()
    {
        OnPropertyChanged(nameof(SharedSettingCount));
        OnPropertyChanged(nameof(HasSharedSettings));
        OnPropertyChanged(nameof(SharedSettingsEntryText));
        OnPropertyChanged(nameof(SharedSettingsToolTip));
        OnPropertyChanged(nameof(SharedSettingsSummary));
    }
}
