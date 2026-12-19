using System.Collections.Generic;

namespace BetterGenshinImpact.GameTask.AutoBoss;

/// <summary>
/// 自动首领讨伐支持的 Boss 数据，数据来源为 <see cref="AutoBossRouteCatalog"/> 读取的路线清单。
/// </summary>
public static class AutoBossData
{
    /// <summary>
    /// 按国家分组的可选 Boss 列表，UI 级联下拉只展示这里配置的目标。
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> CountryToBosses =>
        AutoBossRouteCatalog.CountryToBosses;

    /// <summary>
    /// 所有支持的 Boss 名称扁平列表。
    /// </summary>
    public static IReadOnlyList<string> SupportedBossNames => AutoBossRouteCatalog.SupportedBossNames;

    /// <summary>
    /// 判断 Boss 是否在支持列表中。
    /// </summary>
    /// <param name="bossName">Boss 名称。</param>
    /// <returns>支持该 Boss 时返回 true。</returns>
    public static bool IsSupportedBoss(string bossName)
    {
        return AutoBossRouteCatalog.Find(bossName) != null;
    }
}
