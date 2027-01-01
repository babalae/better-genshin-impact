using BetterGenshinImpact.Pulonia.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using Wpf.Ui.Controls;

namespace BetterGenshinImpact.ViewModel.Games;

/// <summary>
/// 启动页“在哪里玩”的一个选项。
/// </summary>
/// <param name="place">在哪里玩</param>
public sealed partial class GamePlaceOption(GamePlace place) : ObservableObject
{
    /// <summary>在哪里玩。</summary>
    public GamePlace Place { get; } = place;

    /// <summary>名称。</summary>
    public string Name { get; } = GamePlaceText.GetName(place);

    /// <summary>与其他选项的主要区别。</summary>
    public string Description { get; } = GamePlaceText.GetDescription(place);

    /// <summary>图标。</summary>
    public SymbolRegular Icon { get; } = GamePlaceText.GetIcon(place);

    /// <summary>是否为当前账号所选。</summary>
    [ObservableProperty] private bool _isSelected;
}
