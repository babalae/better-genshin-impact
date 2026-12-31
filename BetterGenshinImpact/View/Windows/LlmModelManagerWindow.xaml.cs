using BetterGenshinImpact.Core.Llm;
using BetterGenshinImpact.Helpers.Ui;
using BetterGenshinImpact.Service.Llm;
using BetterGenshinImpact.ViewModel.Windows;
using System.Linq;
using System.Windows;

namespace BetterGenshinImpact.View.Windows;

/// <summary>模型管理窗口：添加供应商、填写密钥、选择要使用的模型。</summary>
public partial class LlmModelManagerWindow
{
    /// <summary>建立窗口。</summary>
    /// <param name="viewModel">窗口的内容。</param>
    public LlmModelManagerWindow(LlmModelManagerViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
        SourceInitialized += (_, _) => WindowHelper.TryApplySystemBackdrop(this);
    }

    /// <summary>打开窗口，关闭后返回；所有修改立即保存。</summary>
    /// <param name="selected">打开时选中的供应商；为 null 时选中第一个。</param>
    public static void Open(LlmProvider? selected = null)
        => new LlmModelManagerWindow(new LlmModelManagerViewModel(App.GetService<LlmModelCatalog>()!, selected))
        {
            Owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive) ?? Application.Current.MainWindow
        }.ShowDialog();
}
