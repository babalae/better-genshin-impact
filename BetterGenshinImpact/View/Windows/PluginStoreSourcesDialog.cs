using System.Linq;
using System.Windows;
using BetterGenshinImpact.ViewModel.Pages.Plugins;

namespace BetterGenshinImpact.View.Windows;

/// <summary>
/// 商店源管理对话框的视图层入口：创建 <see cref="PluginStoreSourcesWindow"/> 并以模态方式显示。
/// </summary>
public sealed class PluginStoreSourcesDialog : IPluginStoreSourcesDialog
{
    /// <inheritdoc />
    public void Show(PluginStoreSourcesViewModel viewModel)
    {
        var window = new PluginStoreSourcesWindow(viewModel) { Owner = GetOwner() };
        try
        {
            window.ShowDialog();
        }
        finally
        {
            viewModel.Dispose();
        }
    }

    /// <summary>
    /// 优先使用活动窗口，使弹窗显示在打开入口的窗口上方。
    /// </summary>
    private static Window? GetOwner()
        => Application.Current?.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive)
           ?? Application.Current?.MainWindow;
}
