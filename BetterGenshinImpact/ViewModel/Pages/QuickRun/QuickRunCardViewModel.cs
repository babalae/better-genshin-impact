using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.ViewModel.Pages.QuickRun;

/// <summary>
/// 一张卡片：角色、武器、可以运行的条目，或者等待选择的一项。全部种类共用一个界面模板，
/// 列表滚动和切换内容时只更换数据，因此模板用到的属性都在这里声明，没有的内容使用默认值。
/// </summary>
public abstract partial class QuickRunCardViewModel : ObservableObject
{
    /// <summary>名称。</summary>
    public abstract string Name { get; }

    /// <summary>名称下方的一行小字，例如“秘境·苍白的遗荣”；没有时为空。</summary>
    public virtual string Caption => string.Empty;

    /// <summary>色块文字，没有图标或图标还没有载入时显示。</summary>
    public string TileText => QuickRunText.GetTileText(Name);

    /// <summary>色块种类键，决定没有图标时的颜色。</summary>
    public abstract string TileKind { get; }

    /// <summary>图标地址；没有时只显示色块文字。</summary>
    public abstract string? TileIcon { get; }

    /// <summary>稀有度，1 到 5，决定图标的底色；没有收录时为 0。</summary>
    public virtual int Rarity => 0;

    /// <summary>名称下方是否有小字和按钮；角色和武器只有名称。</summary>
    public virtual bool HasFooter => true;

    /// <summary>是否可以收藏。</summary>
    public virtual bool CanPin => true;

    /// <summary>按钮文字；不能执行时说明原因，例如“需手动挑战”。</summary>
    public virtual string ActionText => string.Empty;

    /// <summary>按钮是否可以点击。</summary>
    public virtual bool HasAction => true;

    /// <summary>是否用强调色显示按钮。</summary>
    public virtual bool IsPrimaryAction => false;

    /// <summary>按钮上是否带播放图标。</summary>
    public virtual bool HasPlayIcon => false;

    /// <summary>是否已经收藏。</summary>
    [ObservableProperty] private bool _isPinned;

    /// <summary>是否被键盘选中。</summary>
    [ObservableProperty] private bool _isSelected;

    /// <summary>是否可以打开设置；可以时点图片也打开设置。</summary>
    [ObservableProperty] private bool _canEditSettings;

    /// <summary>左上角的角标，例如“明天”“运行中”；没有时为空。</summary>
    [ObservableProperty] private string _badgeText = string.Empty;

    /// <summary>角标颜色键：ready 可以运行，running 进行中，其余为中性。</summary>
    [ObservableProperty] private string _statusKind = string.Empty;

    /// <summary>卡片下方的提示，等待确认时出现；没有时为空。</summary>
    [ObservableProperty] private string _notice = string.Empty;

    /// <summary>鼠标停留时的完整说明。</summary>
    [ObservableProperty] private string _toolTip = string.Empty;

    /// <summary>读屏和键盘选择时的名称。</summary>
    /// <returns>名称。</returns>
    public override string ToString() => Name;
}
