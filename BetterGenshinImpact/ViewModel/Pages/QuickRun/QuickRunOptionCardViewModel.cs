using BetterGenshinImpact.Service.I18n;

namespace BetterGenshinImpact.ViewModel.Pages.QuickRun;

/// <summary>为角色选择什么。</summary>
public enum QuickRunChoiceKind
{
    /// <summary>武器。</summary>
    Weapon,

    /// <summary>圣遗物。</summary>
    Artifact
}

/// <summary>选择武器或圣遗物：角色页上还没有选择时的加号卡片，以及选择页中的一个选项。</summary>
/// <param name="kind">选择什么。</param>
/// <param name="value">选项名称；是加号卡片时为 null。</param>
/// <param name="caption">名称下方的小字。</param>
/// <param name="icon">图标地址。</param>
/// <param name="rarity">稀有度。</param>
public sealed class QuickRunOptionCardViewModel(QuickRunChoiceKind kind, string? value, string caption, string? icon = null, int rarity = 0)
    : QuickRunCardViewModel
{
    /// <summary>选择什么。</summary>
    public QuickRunChoiceKind Kind { get; } = kind;

    /// <summary>选项名称；是加号卡片时为 null，点击后打开选择页。</summary>
    public string? Value { get; } = value;

    /// <inheritdoc />
    public override string Name => Value ?? GetName(Kind);

    /// <inheritdoc />
    public override string Caption { get; } = caption;

    /// <inheritdoc />
    public override string TileKind => Value is null ? "add" : Kind == QuickRunChoiceKind.Weapon ? "weapon" : "domain";

    /// <inheritdoc />
    public override string? TileIcon { get; } = icon;

    /// <inheritdoc />
    public override int Rarity { get; } = rarity;

    /// <inheritdoc />
    public override bool HasFooter => Value is null || Caption.Length > 0;

    /// <inheritdoc />
    public override bool CanPin => false;

    /// <summary>只有加号卡片有按钮；选项点击卡片即可选中。</summary>
    public override string ActionText => Value is null ? I18nService.Instance.Translate("选择") : string.Empty;

    /// <summary>选择内容的名称。</summary>
    /// <param name="kind">选择什么。</param>
    /// <returns>“武器”或“圣遗物”。</returns>
    public static string GetName(QuickRunChoiceKind kind)
        => kind == QuickRunChoiceKind.Weapon ? I18nService.Instance.Translate("武器") : I18nService.Instance.Translate("圣遗物");
}
