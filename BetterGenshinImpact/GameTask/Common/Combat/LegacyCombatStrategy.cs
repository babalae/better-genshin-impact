using BetterGenshinImpact.GameTask.AutoFight.Strategy;

namespace BetterGenshinImpact.GameTask.Common.Combat;

/// <summary>
/// JS 兼容：首领和幽境危战的参数各有“策略名称”和“策略路径”两个旧属性。
/// 显式设置过非空路径时以路径为准，否则以名称为准，两者的写入顺序不影响结果。
/// </summary>
internal sealed class LegacyCombatStrategy
{
    /// <summary>通过旧属性设置的策略名称；null 表示没有单独设置过，与当前策略相同。</summary>
    private string? _name;

    /// <summary>通过旧属性显式设置的策略路径；null 表示以名称为准。</summary>
    private string? _path;

    /// <summary>读取旧的策略名称属性。</summary>
    /// <param name="current">当前战斗设置中的策略。</param>
    /// <returns>策略名称。</returns>
    public string GetName(string current) => _name ?? current;

    /// <summary>读取旧的策略路径属性。</summary>
    /// <param name="current">当前战斗设置中的策略。</param>
    /// <returns>显式设置过的路径，或由当前策略解析得到的路径。</returns>
    public string GetPath(string current) => _path ?? CombatStrategyResolver.Parse(current).Path;

    /// <summary>写入旧的策略名称属性。</summary>
    /// <param name="value">策略名称；空值表示根据队伍自动选择。</param>
    /// <returns>应写入战斗设置的策略。</returns>
    public string SetName(string? value)
    {
        _name = string.IsNullOrWhiteSpace(value) ? CombatStrategyResolver.AutoSelectName : value;
        return _path ?? _name;
    }

    /// <summary>写入旧的策略路径属性。</summary>
    /// <param name="value">策略路径；空值表示改回以名称为准。</param>
    /// <param name="current">当前战斗设置中的策略，首次设置路径时记为名称。</param>
    /// <returns>应写入战斗设置的策略。</returns>
    public string SetPath(string? value, string current)
    {
        _name ??= current;
        _path = string.IsNullOrWhiteSpace(value) ? null : value;
        return _path ?? _name;
    }

    /// <summary>整体替换战斗设置后清除两个旧属性的记录。</summary>
    public void Reset()
    {
        _name = null;
        _path = null;
    }
}
