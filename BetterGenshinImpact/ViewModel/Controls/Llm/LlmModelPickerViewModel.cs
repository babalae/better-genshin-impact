using BetterGenshinImpact.Core.Llm;
using BetterGenshinImpact.Service.Llm;
using BetterGenshinImpact.View.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.ViewModel.Controls.Llm;

/// <summary>列表中的一个模型。</summary>
/// <param name="Selection">模型和它的供应商。</param>
/// <param name="IsSelected">是否为正在使用的模型。</param>
public sealed record LlmModelChoice(LlmModelSelection Selection, bool IsSelected);

/// <summary>列表中的一个供应商和它的模型。</summary>
/// <param name="Provider">供应商。</param>
/// <param name="Choices">模型。</param>
public sealed record LlmModelGroup(LlmProvider Provider, IReadOnlyList<LlmModelChoice> Choices);

/// <summary>选择模型，对应 LlmModelPicker 控件。每项功能各有一个，分别记住自己的选择。</summary>
public sealed partial class LlmModelPickerViewModel : ObservableObject
{
    /// <summary>超过这个数量时才显示搜索框。</summary>
    private const int SearchThreshold = 8;

    /// <summary>供应商和模型。</summary>
    private readonly LlmModelCatalog _catalog;

    /// <summary>读取这项功能保存的选择。</summary>
    private readonly Func<LlmModelReference?> _read;

    /// <summary>保存这项功能的选择。</summary>
    private readonly Action<LlmModelReference> _write;

    /// <summary>是否包括只能用于自动连招的发鱼站。</summary>
    private readonly bool _allowsFishRelief;

    /// <summary>实际使用的模型；还没有添加时为 null。</summary>
    [ObservableProperty]
    private LlmModelSelection? _current;

    /// <summary>按供应商分组的模型，每次打开时重新生成。</summary>
    [ObservableProperty]
    private IReadOnlyList<LlmModelGroup> _groups = [];

    /// <summary>搜索的文字。</summary>
    [ObservableProperty]
    private string _searchText = string.Empty;

    /// <summary>是否显示搜索框。</summary>
    [ObservableProperty]
    private bool _showsSearch;

    /// <summary>建立选择器。</summary>
    /// <param name="catalog">供应商和模型。</param>
    /// <param name="read">读取这项功能保存的选择。</param>
    /// <param name="write">保存这项功能的选择。</param>
    /// <param name="allowsFishRelief">是否包括只能用于自动连招的发鱼站。</param>
    public LlmModelPickerViewModel(LlmModelCatalog catalog, Func<LlmModelReference?> read, Action<LlmModelReference> write, bool allowsFishRelief = false)
    {
        _catalog = catalog;
        _read = read;
        _write = write;
        _allowsFishRelief = allowsFishRelief;
        catalog.Changed += UpdateCurrent;
        UpdateCurrent();
    }

    /// <summary>打开列表时重新生成内容。</summary>
    [RelayCommand]
    private void Open()
    {
        SearchText = string.Empty;
        ShowsSearch = _catalog.Config.List(_allowsFishRelief).Count() > SearchThreshold;
        UpdateGroups();
    }

    /// <summary>选择一个模型，从下一次使用时生效。</summary>
    [RelayCommand]
    private void Select(LlmModelChoice choice)
    {
        _write(choice.Selection.Reference);
        UpdateCurrent();
    }

    /// <summary>打开模型管理。</summary>
    [RelayCommand]
    private void Manage() => LlmModelManagerWindow.Open(Current?.Provider);

    /// <summary>搜索时更新列表。</summary>
    partial void OnSearchTextChanged(string value) => UpdateGroups();

    /// <summary>更新实际使用的模型。</summary>
    private void UpdateCurrent() => Current = _catalog.Config.Find(_read(), _allowsFishRelief);

    /// <summary>按搜索的文字生成列表，供应商名称和模型名称都可以搜索。</summary>
    private void UpdateGroups()
    {
        var search = SearchText.Trim();
        Groups = _catalog.Config.List(_allowsFishRelief)
            .Where(item => $"{item.Provider.Name} {item.Model.Name}".Contains(search, StringComparison.OrdinalIgnoreCase))
            .GroupBy(item => item.Provider)
            .Select(group => new LlmModelGroup(group.Key, group.Select(item => new LlmModelChoice(item, item == Current)).ToArray()))
            .ToArray();
    }
}
