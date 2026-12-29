using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.GameTask.Cultivation;

namespace BetterGenshinImpact.ViewModel.Pages.QuickRun;

/// <summary>搜到的角色或武器。角色可以打开角色页；武器的材料直接列在下面，只在没有展开时提供按钮。</summary>
public sealed class QuickRunHeaderRowViewModel : QuickRunRowViewModel
{
    /// <summary>角色；是武器时为 null。</summary>
    public CultivationCharacter? Character { get; }

    /// <summary>武器；是角色时为 null。</summary>
    public CultivationWeapon? Weapon { get; }

    /// <inheritdoc />
    public override string Name => Character?.Name ?? Weapon!.Name;

    /// <inheritdoc />
    public override string TileKind => Character is null ? "weapon" : "character";

    /// <inheritdoc />
    public override string? TileIcon => Character is null ? Weapon!.Icon : Character.Icon;

    /// <summary>资料说明，例如“5 星 · 水 · 法器”。</summary>
    public string Description { get; }

    /// <summary>按钮文字；没有按钮时为空。</summary>
    public string ActionText { get; }

    /// <summary>是否有按钮。</summary>
    public bool HasAction => ActionText.Length > 0;

    /// <summary>建立角色标题。</summary>
    /// <param name="character">角色。</param>
    public QuickRunHeaderRowViewModel(CultivationCharacter character)
    {
        Character = character;
        Description = Describe(character);
        ActionText = I18nService.Instance.Translate("全部素材");
    }

    /// <summary>建立武器标题。</summary>
    /// <param name="weapon">武器。</param>
    /// <param name="isExpanded">材料是否已经列在下面。</param>
    public QuickRunHeaderRowViewModel(CultivationWeapon weapon, bool isExpanded)
    {
        Weapon = weapon;
        Description = string.Format(I18nService.Instance.Translate("{0} 星 · {1}"), weapon.Rarity, weapon.WeaponType);
        ActionText = isExpanded ? "" : I18nService.Instance.Translate("看材料");
    }

    /// <summary>角色的资料说明。</summary>
    /// <param name="character">角色。</param>
    /// <returns>说明。</returns>
    public static string Describe(CultivationCharacter character)
        => string.Format(I18nService.Instance.Translate("{0} 星 · {1} · {2}"), character.Rarity, character.Element, character.WeaponType);
}
