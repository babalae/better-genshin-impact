using BetterGenshinImpact.GameTask.Cultivation;
using BetterGenshinImpact.Service.I18n;

namespace BetterGenshinImpact.ViewModel.Pages.QuickRun;

/// <summary>角色或武器的卡片：只有名称，点开后列出它的全部素材。</summary>
public sealed class QuickRunTargetCardViewModel : QuickRunCardViewModel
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

    /// <inheritdoc />
    public override int Rarity => Character?.Rarity ?? Weapon!.Rarity;

    /// <inheritdoc />
    public override bool HasFooter => false;

    /// <summary>建立角色卡片。</summary>
    /// <param name="character">角色。</param>
    public QuickRunTargetCardViewModel(CultivationCharacter character)
    {
        Character = character;
        ToolTip = character.Name + "\n" + Describe(character);
    }

    /// <summary>建立武器卡片。</summary>
    /// <param name="weapon">武器。</param>
    public QuickRunTargetCardViewModel(CultivationWeapon weapon)
    {
        Weapon = weapon;
        ToolTip = weapon.Name + "\n" + Describe(weapon);
    }

    /// <summary>角色的资料说明，例如“5 星 · 水 · 法器”。</summary>
    /// <param name="character">角色。</param>
    /// <returns>说明。</returns>
    public static string Describe(CultivationCharacter character)
        => string.Format(I18nService.Instance.Translate("{0} 星 · {1} · {2}"), character.Rarity, character.Element, character.WeaponType);

    /// <summary>武器的资料说明，例如“5 星 · 法器”。</summary>
    /// <param name="weapon">武器。</param>
    /// <returns>说明。</returns>
    public static string Describe(CultivationWeapon weapon)
        => string.Format(I18nService.Instance.Translate("{0} 星 · {1}"), weapon.Rarity, weapon.WeaponType);
}
