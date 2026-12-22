using System.Collections.Generic;
using BetterGenshinImpact.GameTask.Cultivation;

namespace BetterGenshinImpact.Pulonia.QuickRun;

/// <summary>一条搜索结果：角色、武器或条目，三者只有一个有值。</summary>
/// <param name="Character">角色；打开角色页。</param>
/// <param name="Weapon">武器；只是标题，它的材料列在下面。</param>
/// <param name="Item">可以运行的条目。</param>
public sealed record QuickRunSearchResult(CultivationCharacter? Character = null, CultivationWeapon? Weapon = null, QuickRunItem? Item = null);

/// <summary>一个角色的素材，分组与角色页相同。</summary>
/// <param name="Character">角色资料。</param>
/// <param name="Talents">天赋：天赋书、怪物掉落、周本材料。</param>
/// <param name="Ascension">角色突破：地方特产、首领材料。</param>
public sealed record QuickRunCharacterMaterials(CultivationCharacter Character, IReadOnlyList<QuickRunItem> Talents,
    IReadOnlyList<QuickRunItem> Ascension);

/// <summary>首页的浏览分类。</summary>
public enum QuickRunCategory
{
    /// <summary>角色。</summary>
    Characters,

    /// <summary>武器。</summary>
    Weapons,

    /// <summary>天赋书和武器材料秘境。</summary>
    Domains,

    /// <summary>圣遗物秘境。</summary>
    Artifacts,

    /// <summary>首领。</summary>
    Bosses,

    /// <summary>地方特产。</summary>
    Specialties,

    /// <summary>怪物掉落。</summary>
    Monsters,

    /// <summary>矿物与食材。</summary>
    MineralsAndFood,

    /// <summary>脚本。</summary>
    Scripts
}
