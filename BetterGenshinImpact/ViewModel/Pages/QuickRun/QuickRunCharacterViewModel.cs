using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.GameTask.Cultivation;
using BetterGenshinImpact.Pulonia.QuickRun;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.ViewModel.Pages.QuickRun;

/// <summary>角色页：一个角色的天赋、突破、武器和圣遗物素材，每一行都能直接运行。</summary>
public sealed partial class QuickRunCharacterViewModel : ObservableObject
{
    /// <summary>条目索引。</summary>
    private readonly QuickRunIndex _index;

    /// <summary>武器或圣遗物改变后的处理：保存选择并刷新行，由页面提供。</summary>
    private readonly Action<QuickRunCharacterViewModel> _choiceChanged;

    /// <summary>角色资料。</summary>
    public CultivationCharacter Character { get; }

    /// <summary>名称。</summary>
    public string Name => Character.Name;

    /// <summary>头像地址；没有时只显示色块文字。</summary>
    public string? TileIcon => Character.Icon;

    /// <summary>色块文字，没有头像或头像还没有载入时显示。</summary>
    public string TileText => QuickRunText.GetTileText(Name);

    /// <summary>色块种类键。</summary>
    public string TileKind => "character";

    /// <summary>资料说明。</summary>
    public string Description => QuickRunHeaderRowViewModel.Describe(Character);

    /// <summary>天赋素材。</summary>
    public IReadOnlyList<QuickRunItemRowViewModel> Talents { get; }

    /// <summary>角色突破素材。</summary>
    public IReadOnlyList<QuickRunItemRowViewModel> Ascension { get; }

    /// <summary>角色能用的武器，后上线的在前。</summary>
    public IReadOnlyList<CultivationWeapon> Weapons { get; }

    /// <summary>可选的圣遗物秘境，后开放的在前。</summary>
    public IReadOnlyList<QuickRunItem> Artifacts { get; }

    /// <summary>选择的武器。</summary>
    [ObservableProperty] private CultivationWeapon? _selectedWeapon;

    /// <summary>选择的圣遗物秘境。</summary>
    [ObservableProperty] private QuickRunItem? _selectedArtifact;

    /// <summary>武器素材；没有选择武器时为空。</summary>
    [ObservableProperty] private IReadOnlyList<QuickRunItemRowViewModel> _weaponRows = [];

    /// <summary>圣遗物秘境；没有选择时为空。</summary>
    [ObservableProperty] private IReadOnlyList<QuickRunItemRowViewModel> _artifactRows = [];

    /// <summary>全部行。</summary>
    public IEnumerable<QuickRunItemRowViewModel> Rows => [.. Talents, .. Ascension, .. WeaponRows, .. ArtifactRows];

    /// <summary>建立角色页。</summary>
    /// <param name="character">角色。</param>
    /// <param name="index">条目索引。</param>
    /// <param name="choice">上次为这个角色选择的武器和圣遗物。</param>
    /// <param name="choiceChanged">选择改变后的处理。</param>
    public QuickRunCharacterViewModel(CultivationCharacter character, QuickRunIndex index, QuickRunCharacterChoice? choice,
        Action<QuickRunCharacterViewModel> choiceChanged)
    {
        _index = index;
        _choiceChanged = choiceChanged;
        Character = character;
        var materials = index.GetMaterials(character);
        Talents = CreateRows(materials.Talents);
        Ascension = CreateRows(materials.Ascension);
        Weapons = index.GetWeapons(character);
        Artifacts = index.Browse(QuickRunCategory.Artifacts).Select(result => result.Item!).ToArray();
        _selectedWeapon = Weapons.FirstOrDefault(weapon => weapon.Name == choice?.Weapon);
        _selectedArtifact = Artifacts.FirstOrDefault(item => item.Target == choice?.ArtifactDomain);
        UpdateChoiceRows();
    }

    /// <summary>选择武器后列出它的材料。</summary>
    partial void OnSelectedWeaponChanged(CultivationWeapon? value) => OnChoiceChanged();

    /// <summary>选择圣遗物后列出对应秘境。</summary>
    partial void OnSelectedArtifactChanged(QuickRunItem? value) => OnChoiceChanged();

    /// <summary>刷新所选武器和圣遗物的行，并通知页面保存。</summary>
    private void OnChoiceChanged()
    {
        UpdateChoiceRows();
        _choiceChanged(this);
    }

    /// <summary>按选择重建武器和圣遗物的行。</summary>
    private void UpdateChoiceRows()
    {
        WeaponRows = SelectedWeapon is null ? [] : CreateRows(_index.GetMaterials(SelectedWeapon));
        ArtifactRows = SelectedArtifact is null ? [] : CreateRows([SelectedArtifact]);
    }

    /// <summary>建立条目行。</summary>
    private static QuickRunItemRowViewModel[] CreateRows(IReadOnlyList<QuickRunItem> items)
        => items.Select(item => new QuickRunItemRowViewModel(item)).ToArray();
}
