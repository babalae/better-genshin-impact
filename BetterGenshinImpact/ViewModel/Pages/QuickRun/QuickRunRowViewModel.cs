using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.ViewModel.Pages.QuickRun;

/// <summary>结果列表中的一行：角色或武器标题，或者一个可以运行的条目。</summary>
public abstract class QuickRunRowViewModel : ObservableObject
{
    /// <summary>名称。</summary>
    public abstract string Name { get; }

    /// <summary>色块文字，没有图标或图标还没有载入时显示。</summary>
    public string TileText => QuickRunText.GetTileText(Name);

    /// <summary>色块种类键，决定颜色。</summary>
    public abstract string TileKind { get; }

    /// <summary>图标地址；没有时只显示色块文字。</summary>
    public abstract string? TileIcon { get; }

    /// <summary>是否缩进显示，表示属于上面的角色或武器。</summary>
    public bool IsIndented { get; init; }

    /// <summary>作为角色或武器标题；不是标题时为 null。结果列表为两种行各保留一份控件，用它决定显示哪一份。</summary>
    public QuickRunHeaderRowViewModel? AsHeader => this as QuickRunHeaderRowViewModel;

    /// <summary>作为可以运行的条目；不是条目时为 null。</summary>
    public QuickRunItemRowViewModel? AsItem => this as QuickRunItemRowViewModel;

    /// <summary>读屏和键盘选择时的名称。</summary>
    /// <returns>名称。</returns>
    public override string ToString() => Name;
}
