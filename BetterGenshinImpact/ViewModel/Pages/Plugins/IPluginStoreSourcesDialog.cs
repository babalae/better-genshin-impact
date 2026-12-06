namespace BetterGenshinImpact.ViewModel.Pages.Plugins;

/// <summary>
/// 商店源管理对话框。ViewModel 只提交对话框的 VM，窗口由视图层创建。
/// </summary>
public interface IPluginStoreSourcesDialog
{
    /// <summary>
    /// 以模态窗口显示商店源管理，关闭窗口后返回。增删在操作时立即保存。
    /// </summary>
    /// <param name="viewModel">对话框的 VM。</param>
    void Show(PluginStoreSourcesViewModel viewModel);
}
