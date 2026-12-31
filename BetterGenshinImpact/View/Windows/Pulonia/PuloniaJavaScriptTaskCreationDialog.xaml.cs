using System;
using System.Collections.Generic;
using System.Windows;
using BetterGenshinImpact.Helpers.Ui;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.ViewModel.Windows.Pulonia;
using Wpf.Ui.Controls;

namespace BetterGenshinImpact.View.Windows.Pulonia;

/// <summary>
/// 任务计划“添加 JS 脚本”窗口；确认前只编辑临时状态，不修改任务树。
/// </summary>
public partial class PuloniaJavaScriptTaskCreationDialog : FluentWindow
{
    /// <summary>
    /// 窗口使用的视图模型。
    /// </summary>
    public PuloniaJavaScriptTaskCreationDialogViewModel ViewModel { get; }

    /// <summary>
    /// 使用当前能力定义和资源索引服务建立窗口。
    /// </summary>
    /// <param name="definitions">已注册的任务能力。</param>
    /// <param name="resourceCatalog">资源索引服务。</param>
    public PuloniaJavaScriptTaskCreationDialog(IReadOnlyList<PuloniaTaskDefinition> definitions,
        PuloniaTaskResourceCatalog resourceCatalog)
    {
        ViewModel = new PuloniaJavaScriptTaskCreationDialogViewModel(definitions, resourceCatalog);
        DataContext = ViewModel;
        InitializeComponent();
        SourceInitialized += (_, _) => WindowHelper.TryApplySystemBackdrop(this);
        ViewModel.RequestClose += OnRequestClose;
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    /// <summary>
    /// 以模态方式显示窗口，仅在确认成功后返回完整结果。
    /// </summary>
    /// <param name="definitions">已注册的任务能力。</param>
    /// <param name="resourceCatalog">资源索引服务。</param>
    /// <param name="owner">所属窗口。</param>
    /// <returns>创建结果；用户取消时为空。</returns>
    public static PuloniaTaskCreationResult? Show(IReadOnlyList<PuloniaTaskDefinition> definitions,
        PuloniaTaskResourceCatalog resourceCatalog, Window owner)
    {
        var dialog = new PuloniaJavaScriptTaskCreationDialog(definitions, resourceCatalog) { Owner = owner };
        return dialog.ShowDialog() == true ? dialog.ViewModel.Result : null;
    }

    /// <summary>
    /// 窗口首次显示后再读取脚本索引，让读取状态能够先呈现。
    /// </summary>
    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        await ViewModel.InitializeAsync();
    }

    /// <summary>
    /// 响应视图模型的确认或取消请求。
    /// </summary>
    private void OnRequestClose(object? sender, bool result)
    {
        if (result && ViewModel.Result is null)
            return;
        DialogResult = result;
    }

    /// <summary>
    /// 窗口关闭时停止后台读取并解除事件订阅。
    /// </summary>
    private void OnClosed(object? sender, EventArgs e)
    {
        ViewModel.Close();
        ViewModel.RequestClose -= OnRequestClose;
        Closed -= OnClosed;
    }
}
