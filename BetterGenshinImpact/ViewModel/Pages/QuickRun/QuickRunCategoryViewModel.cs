using BetterGenshinImpact.Pulonia.QuickRun;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.ViewModel.Pages.QuickRun;

/// <summary>首页的浏览分类按钮。</summary>
/// <param name="category">分类。</param>
/// <param name="name">显示名称。</param>
public sealed partial class QuickRunCategoryViewModel(QuickRunCategory category, string name) : ObservableObject
{
    /// <summary>分类。</summary>
    public QuickRunCategory Category { get; } = category;

    /// <summary>显示名称。</summary>
    public string Name { get; } = name;

    /// <summary>是否正在浏览这个分类。</summary>
    [ObservableProperty] private bool _isSelected;
}
