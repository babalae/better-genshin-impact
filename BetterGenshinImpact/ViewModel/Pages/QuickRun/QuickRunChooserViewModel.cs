using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using BetterGenshinImpact.Helpers.Extensions;
using BetterGenshinImpact.Pulonia.QuickRun;
using BetterGenshinImpact.Service.I18n;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.ViewModel.Pages.QuickRun;

/// <summary>选择武器或圣遗物的页面：按组列出全部选项，可以输入名称查找，点一下就选中并返回角色页。</summary>
public sealed partial class QuickRunChooserViewModel : ObservableObject
{
    /// <summary>全部选项。</summary>
    private readonly IReadOnlyList<QuickRunSection> _sections;

    /// <summary>一行几列。</summary>
    private int _columns;

    /// <summary>页面标题。</summary>
    public string Title { get; }

    /// <summary>查找文字。</summary>
    [ObservableProperty] private string _searchText = string.Empty;

    /// <summary>没有找到时的说明；有结果时为空。</summary>
    [ObservableProperty] private string _emptyText = string.Empty;

    /// <summary>界面显示的行。</summary>
    public ObservableCollection<QuickRunListRowViewModel> Rows { get; } = [];

    /// <summary>建立选择页。</summary>
    /// <param name="kind">选择什么。</param>
    /// <param name="sections">全部选项。</param>
    /// <param name="columns">一行几列。</param>
    public QuickRunChooserViewModel(QuickRunChoiceKind kind, IReadOnlyList<QuickRunSection> sections, int columns)
    {
        _sections = sections;
        _columns = columns;
        Title = kind == QuickRunChoiceKind.Weapon ? I18nService.Instance.Translate("选择武器") : I18nService.Instance.Translate("选择圣遗物");
        UpdateRows();
    }

    /// <summary>窗口宽度改变后重新排列。</summary>
    /// <param name="columns">一行几列。</param>
    public void SetColumns(int columns)
    {
        _columns = columns;
        UpdateRows();
    }

    /// <summary>输入后立即筛选；选项都在内存中，不需要等待停顿。</summary>
    partial void OnSearchTextChanged(string value) => UpdateRows();

    /// <summary>按名称和小字（圣遗物为秘境名称）筛选并重新排列。</summary>
    private void UpdateRows()
    {
        var query = QuickRunIndex.Normalize(SearchText);
        Rows.ReplaceWith(QuickRunListRowViewModel.Create(_sections.Select(section => section with
        {
            Cards = section.Cards.Where(card => QuickRunIndex.Normalize(card.Name + " " + card.Caption).Contains(query)).ToArray()
        }), _columns));
        EmptyText = Rows.Count > 0 ? string.Empty : string.Format(I18nService.Instance.Translate("没有找到“{0}”。"), SearchText.Trim());
    }
}
