using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.View.Pages;
using BetterGenshinImpact.ViewModel.Pages;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Wpf.Ui;

namespace BetterGenshinImpact.ViewModel.Windows.CommandPalette;

/// <summary>
/// “快速查找”：输入文字，从各种内容中找到一条并打开，见 Docs/design/command-palette.md。
/// 窗口每次打开都会重新创建，本对象一直保留，因此再次打开时还是上次的输入。
/// </summary>
/// <param name="sources">全部内容来源</param>
/// <param name="navigationService">导航服务</param>
/// <param name="quickRunPage">取得快速运行页，用到时才创建</param>
/// <param name="logger">日志</param>
public sealed partial class CommandPaletteViewModel(
    IEnumerable<ICommandPaletteSource> sources,
    INavigationService navigationService,
    Func<QuickRunPageViewModel> quickRunPage,
    ILogger<CommandPaletteViewModel> logger) : ObservableObject
{
    /// <summary>每种内容最多显示多少条。</summary>
    private const int MaxCountPerSource = 30;

    /// <summary>搜索序号，只显示最后一次输入的结果。</summary>
    private int _version;

    /// <summary>输入的文字。</summary>
    [ObservableProperty]
    private string _query = string.Empty;

    /// <summary>当前列出的条目。</summary>
    [ObservableProperty]
    private IReadOnlyList<CommandPaletteItem> _items = [];

    /// <summary>当前选中的条目。</summary>
    [ObservableProperty]
    private CommandPaletteItem? _selectedItem;

    /// <summary>没有输入，列出的是推荐条目。</summary>
    [ObservableProperty]
    private bool _isSuggesting;

    /// <summary>有输入但没有找到。</summary>
    [ObservableProperty]
    private bool _isEmpty;

    /// <summary>右下角的数量，没有输入或没有找到时为空。</summary>
    [ObservableProperty]
    private string _countText = string.Empty;

    /// <summary>请求关闭窗口。</summary>
    public event EventHandler? CloseRequested;

    /// <summary>输入后立即更新。</summary>
    partial void OnQueryChanged(string value) => RefreshCommand.Execute(null);

    /// <summary>更新列表并选中第一条；打开窗口和输入时调用。</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task RefreshAsync()
    {
        var version = ++_version;
        var query = Query.Trim();
        try
        {
            // 1. 依次搜索各种内容；期间又有新的输入时放弃本次结果
            var items = new List<CommandPaletteItem>();
            foreach (var source in sources) items.AddRange(await source.SearchAsync(query, MaxCountPerSource));
            if (version != _version) return;

            // 2. 更新列表
            Items = items;
            SelectedItem = items.FirstOrDefault();
            IsSuggesting = query.Length == 0;
            IsEmpty = query.Length > 0 && items.Count == 0;
            CountText = query.Length == 0 || items.Count == 0 ? string.Empty
                : items.Count >= MaxCountPerSource ? string.Format(I18nService.Instance.Translate("显示前 {0} 项"), items.Count)
                : string.Format(I18nService.Instance.Translate("找到 {0} 项"), items.Count);
        }
        catch (Exception exception)
        {
            // 由输入触发，没有调用方可以处理
            logger.LogError(exception, "快速查找失败");
        }
    }

    /// <summary>移动选择，到头后从另一端继续。</summary>
    /// <param name="step">1 为向下，-1 为向上</param>
    [RelayCommand]
    private void MoveSelection(string step)
    {
        if (Items.Count == 0) return;
        var index = SelectedItem is null ? -1 : Items.ToList().IndexOf(SelectedItem);
        SelectedItem = Items[(index + int.Parse(step) + Items.Count) % Items.Count];
    }

    /// <summary>关闭窗口并执行一条；没有指定时执行选中的。</summary>
    /// <param name="item">点击的条目</param>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ActivateAsync(CommandPaletteItem? item)
    {
        if ((item ?? SelectedItem) is not { } target) return;
        Close();
        try
        {
            await target.ExecuteAsync();
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "快速查找：打开“{Title}”失败", target.Title);
        }
    }

    /// <summary>没有找到时，带着输入的文字去快速运行搜索。</summary>
    [RelayCommand]
    private void SearchInQuickRun()
    {
        Close();
        quickRunPage().SearchText = Query.Trim();
        navigationService.Navigate(typeof(QuickRunPage));
    }

    /// <summary>关闭窗口。</summary>
    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, EventArgs.Empty);
}
