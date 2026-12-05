using System;
using System.Windows;
using BetterGenshinImpact.Helpers.Ui;
using BetterGenshinImpact.ViewModel.Pages.Plugins;
using Wpf.Ui.Controls;

namespace BetterGenshinImpact.View.Windows;

/// <summary>
/// 商店源管理窗口：只提供外框，内容绑定到 <see cref="PluginStoreSourcesViewModel"/>。
/// </summary>
public partial class PluginStoreSourcesWindow : FluentWindow
{
    /// <summary>
    /// 创建商店源管理窗口。
    /// </summary>
    /// <param name="viewModel">商店源管理 VM，作为窗口的 DataContext。</param>
    public PluginStoreSourcesWindow(PluginStoreSourcesViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
        SourceInitialized += OnSourceInitialized;
    }

    /// <summary>
    /// 跟随应用主题启用系统背景。
    /// </summary>
    private void OnSourceInitialized(object? sender, EventArgs e) => WindowHelper.TryApplySystemBackdrop(this);

    /// <summary>
    /// 关闭窗口。增删在操作时已经保存。
    /// </summary>
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
