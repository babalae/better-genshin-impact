using System.Windows.Media;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.ViewModel.Games;
using CommunityToolkit.Mvvm.ComponentModel;
using Wpf.Ui.Controls;

namespace BetterGenshinImpact.ViewModel;

/// <summary>
/// 账号切换器中的一行：头像、名称、在哪里玩、正在做什么和一个按钮。
/// </summary>
/// <param name="id">账号 ID</param>
public sealed partial class AccountSwitcherItem(string id) : ObservableObject
{
    /// <summary>账号 ID。</summary>
    public string Id { get; } = id;

    /// <summary>账号名称。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AvatarText))]
    private string _name = "";

    /// <summary>头像底色。</summary>
    [ObservableProperty] private Brush _avatarBrush = AccountAvatar.GetBrush(0);

    /// <summary>是否为当前账号。</summary>
    [ObservableProperty] private bool _isCurrent;

    /// <summary>在哪里玩：游戏打开着时为实际所在的地方。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlaceName))]
    [NotifyPropertyChangedFor(nameof(PlaceIcon))]
    private GamePlace _place;

    /// <summary>名称下方的文字：游戏状态，没有打开时为最近一次运行。</summary>
    [ObservableProperty] private string _statusText = "";

    /// <summary>状态的轻重，决定文字颜色。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsAttention))]
    private GameStatusLevel _statusLevel;

    /// <summary>最该点的按钮；没有时为 null。</summary>
    [ObservableProperty] private GameActionItem? _action;

    /// <summary>在哪里玩的名称。</summary>
    public string PlaceName => GamePlaceText.GetName(Place);

    /// <summary>在哪里玩的图标。</summary>
    public SymbolRegular PlaceIcon => GamePlaceText.GetIcon(Place);

    /// <summary>是否需要用户处理。</summary>
    public bool NeedsAttention => StatusLevel == GameStatusLevel.Attention;

    /// <summary>头像中的文字。</summary>
    public string AvatarText => AccountAvatar.GetText(Name);
}
