using System.Collections.Generic;
using BetterGenshinImpact.GameTask.Cultivation;

namespace BetterGenshinImpact.Pulonia.QuickRun;

/// <summary>一条搜索结果：角色、武器或条目，三者只有一个有值。</summary>
/// <param name="Character">角色；打开角色页。</param>
/// <param name="Weapon">武器；打开武器页，列出它的材料。</param>
/// <param name="Item">可以运行的条目。</param>
public sealed record QuickRunSearchResult(CultivationCharacter? Character = null, CultivationWeapon? Weapon = null, QuickRunItem? Item = null);

/// <summary>浏览分类时的一组内容。</summary>
/// <param name="Name">组名，例如“枫丹”“单手剑”；只有一组、不需要标题时为空字符串。</param>
/// <param name="Results">组内的内容，后上线的在前。</param>
public sealed record QuickRunGroup(string Name, IReadOnlyList<QuickRunSearchResult> Results);

/// <summary>一个角色的素材，分组与角色页相同。</summary>
/// <param name="Character">角色资料。</param>
/// <param name="Talents">天赋：天赋书、怪物掉落、周本材料。</param>
/// <param name="Ascension">角色突破：地方特产、首领材料、经验书和摩拉。</param>
public sealed record QuickRunCharacterMaterials(CultivationCharacter Character, IReadOnlyList<QuickRunItem> Talents,
    IReadOnlyList<QuickRunItem> Ascension);

/// <summary>浏览分类。</summary>
public enum QuickRunCategory
{
    /// <summary>常用：收藏的和最近运行过的，由界面按用户的记录列出。</summary>
    Home,

    /// <summary>角色。</summary>
    Characters,

    /// <summary>武器。</summary>
    Weapons,

    /// <summary>天赋书秘境。</summary>
    TalentDomains,

    /// <summary>武器材料秘境。</summary>
    WeaponDomains,

    /// <summary>圣遗物套装。</summary>
    Artifacts,

    /// <summary>征讨领域，也就是周本。</summary>
    WeeklyBosses,

    /// <summary>首领。</summary>
    Bosses,

    /// <summary>怪物掉落。</summary>
    Monsters,

    /// <summary>地方特产。</summary>
    Specialties,

    /// <summary>脚本。</summary>
    Scripts,

    /// <summary>矿物与食材。</summary>
    MineralsAndFood
}
