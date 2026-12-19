using System.Windows.Input;

namespace BetterGenshinImpact.ViewModel.Combat;

/// <summary>战斗队伍下拉菜单中的一项；菜单内容变化时整体重建，因此是不可变对象。</summary>
public sealed class CombatTeamOptionViewModel
{
    /// <summary>显示文字；分隔项为空。</summary>
    public string Header { get; init; } = string.Empty;

    /// <summary>不可选择的原因，显示在右侧；可选择时为空。</summary>
    public string Hint { get; init; } = string.Empty;

    /// <summary>是否为当前选中项。</summary>
    public bool IsSelected { get; init; }

    /// <summary>是否可以点击。</summary>
    public bool IsEnabled { get; init; } = true;

    /// <summary>是否为分隔项。</summary>
    public bool IsSeparator { get; init; }

    /// <summary>点击后执行的命令；分隔项为 null。</summary>
    public ICommand? Command { get; init; }

    /// <summary>建立分隔项。</summary>
    /// <returns>分隔项。</returns>
    public static CombatTeamOptionViewModel Separator() => new() { IsSeparator = true, IsEnabled = false };

    /// <summary>调试与无障碍读屏时显示菜单文字。</summary>
    /// <returns>菜单文字；分隔项返回“分隔线”。</returns>
    public override string ToString() => IsSeparator ? "分隔线" : Header;
}
