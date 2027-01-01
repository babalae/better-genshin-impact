using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using BetterGenshinImpact.GameTask.Cultivation;
using BetterGenshinImpact.Helpers.Extensions;
using BetterGenshinImpact.Pulonia.QuickRun;
using BetterGenshinImpact.Service.I18n;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.ViewModel.Pages.QuickRun;

/// <summary>角色页或武器页：列出全部素材，每张卡片都能直接运行。角色还可以选择武器和圣遗物，选一次后记住。</summary>
public sealed partial class QuickRunDetailViewModel : ObservableObject
{
    /// <summary>条目索引。</summary>
    private readonly QuickRunIndex _index;

    /// <summary>各组卡片，内容改变时整体更换。</summary>
    private IReadOnlyList<QuickRunSection> _sections = [];

    /// <summary>一行几列。</summary>
    private int _columns;

    /// <summary>角色资料；是武器页时为 null。</summary>
    public CultivationCharacter? Character { get; }

    /// <summary>武器资料；是角色页时为 null。</summary>
    public CultivationWeapon? Weapon { get; }

    /// <summary>名称。</summary>
    public string Name => Character?.Name ?? Weapon!.Name;

    /// <summary>资料说明，例如“5 星 · 水 · 法器”。</summary>
    public string Description => Character is null ? QuickRunTargetCardViewModel.Describe(Weapon!) : QuickRunTargetCardViewModel.Describe(Character);

    /// <summary>横幅图片地址；武器和没有收录的角色为 null，改为在名称旁显示图标。</summary>
    public string? Banner => Character?.Banner;

    /// <summary>是否有横幅。</summary>
    public bool HasBanner => Banner is not null;

    /// <summary>图标地址；没有时只显示色块文字。</summary>
    public string? TileIcon => Character is null ? Weapon!.Icon : Character.Icon;

    /// <summary>色块文字，没有图标或图标还没有载入时显示。</summary>
    public string TileText => QuickRunText.GetTileText(Name);

    /// <summary>色块种类键。</summary>
    public string TileKind => Character is null ? "weapon" : "character";

    /// <summary>是否已经收藏。</summary>
    [ObservableProperty] private bool _isPinned;

    /// <summary>为角色选择的武器；没有选择时为 null。</summary>
    public CultivationWeapon? SelectedWeapon { get; private set; }

    /// <summary>为角色选择的圣遗物；没有选择时为 null。</summary>
    public QuickRunItem? SelectedArtifact { get; private set; }

    /// <summary>界面显示的行。</summary>
    public ObservableCollection<QuickRunListRowViewModel> Rows { get; } = [];

    /// <summary>全部条目卡片，用于刷新状态。</summary>
    public IEnumerable<QuickRunItemCardViewModel> Cards => _sections.SelectMany(section => section.Cards).OfType<QuickRunItemCardViewModel>();

    /// <summary>建立角色页。</summary>
    /// <param name="character">角色。</param>
    /// <param name="index">条目索引。</param>
    /// <param name="choice">上次为这个角色选择的武器和圣遗物。</param>
    /// <param name="columns">一行几列。</param>
    public QuickRunDetailViewModel(CultivationCharacter character, QuickRunIndex index, QuickRunCharacterChoice? choice, int columns)
    {
        (Character, _index, _columns) = (character, index, columns);
        SelectedWeapon = choice?.Weapon is { } weapon ? index.Cultivation.Weapons.GetValueOrDefault(weapon) : null;
        SelectedArtifact = choice?.Artifact is { } artifact ? index.Find(QuickRunItem.GetArtifactKey(artifact)) : null;
        UpdateSections();
    }

    /// <summary>建立武器页。</summary>
    /// <param name="weapon">武器。</param>
    /// <param name="index">条目索引。</param>
    /// <param name="columns">一行几列。</param>
    public QuickRunDetailViewModel(CultivationWeapon weapon, QuickRunIndex index, int columns)
    {
        (Weapon, _index, _columns) = (weapon, index, columns);
        UpdateSections();
    }

    /// <summary>为角色选择武器或圣遗物。</summary>
    /// <param name="kind">选择什么。</param>
    /// <param name="name">武器或套装名称。</param>
    public void Choose(QuickRunChoiceKind kind, string name)
    {
        if (kind == QuickRunChoiceKind.Weapon) SelectedWeapon = _index.Cultivation.Weapons.GetValueOrDefault(name);
        else SelectedArtifact = _index.Find(QuickRunItem.GetArtifactKey(name));
        UpdateSections();
    }

    /// <summary>窗口宽度改变后重新排列。</summary>
    /// <param name="columns">一行几列。</param>
    public void SetColumns(int columns)
    {
        _columns = columns;
        Rows.ReplaceWith(QuickRunListRowViewModel.Create(_sections, columns));
    }

    /// <summary>按当前选择重建各组卡片。</summary>
    private void UpdateSections()
    {
        _sections = Character is null
            ? [new QuickRunSection(I18nService.Instance.Translate("武器突破"), CreateCards(_index.GetMaterials(Weapon!)))]
            : CreateCharacterSections(Character);
        SetColumns(_columns);
    }

    /// <summary>角色页的四组：天赋与突破并排，武器与圣遗物并排，后一组上下对齐。</summary>
    /// <param name="character">角色。</param>
    private QuickRunSection[] CreateCharacterSections(CultivationCharacter character)
    {
        const string growthRow = "growth", gearRow = "gear";
        var materials = _index.GetMaterials(character);
        var talents = CreateCards(materials.Talents);
        QuickRunCardViewModel[] weapon = SelectedWeapon is null
            ? [new QuickRunOptionCardViewModel(QuickRunChoiceKind.Weapon, null, I18nService.Instance.Translate("选择后显示素材"))]
            : CreateCards(_index.GetMaterials(SelectedWeapon));
        QuickRunCardViewModel[] artifact = SelectedArtifact is null
            ? [new QuickRunOptionCardViewModel(QuickRunChoiceKind.Artifact, null, I18nService.Instance.Translate("选择后显示套装"))]
            : CreateCards([SelectedArtifact]);
        var left = Math.Max(talents.Length, weapon.Length);
        return
        [
            new QuickRunSection(I18nService.Instance.Translate("天赋"), talents) { RowKey = growthRow, MinColumns = left },
            new QuickRunSection(I18nService.Instance.Translate("角色突破"), CreateCards(materials.Ascension)) { RowKey = growthRow },
            new QuickRunSection(QuickRunOptionCardViewModel.GetName(QuickRunChoiceKind.Weapon), weapon)
            {
                Detail = SelectedWeapon?.Name ?? I18nService.Instance.Translate("未选择"), Choice = QuickRunChoiceKind.Weapon,
                RowKey = gearRow, MinColumns = left
            },
            new QuickRunSection(QuickRunOptionCardViewModel.GetName(QuickRunChoiceKind.Artifact), artifact)
            {
                Detail = SelectedArtifact?.Name ?? I18nService.Instance.Translate("未选择"), Choice = QuickRunChoiceKind.Artifact, RowKey = gearRow
            }
        ];
    }

    /// <summary>建立条目卡片。</summary>
    private static QuickRunItemCardViewModel[] CreateCards(IReadOnlyList<QuickRunItem> items)
        => items.Select(item => new QuickRunItemCardViewModel(item)).ToArray();
}
