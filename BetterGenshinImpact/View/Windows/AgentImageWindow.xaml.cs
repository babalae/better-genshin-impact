using BetterGenshinImpact.Helpers.Ui;
using BetterGenshinImpact.ViewModel.Windows;
using System.Linq;
using System.Windows;
using System.Windows.Input;

namespace BetterGenshinImpact.View.Windows;

/// <summary>放大查看助手截取的画面。</summary>
public partial class AgentImageWindow
{
    /// <summary>建立窗口。</summary>
    public AgentImageWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => WindowHelper.TryApplySystemBackdrop(this);
    }

    /// <summary>显示画面；窗口已经打开时换成新的内容。不阻止操作主窗口，助手正在运行时可以一边看一边停止。</summary>
    /// <param name="viewModel">要显示的内容。</param>
    public static void Show(AgentImageWindowViewModel viewModel)
    {
        var window = Application.Current.Windows.OfType<AgentImageWindow>().FirstOrDefault() ?? new AgentImageWindow { Owner = Application.Current.MainWindow };
        window.DataContext = viewModel;
        window.Show();
        window.Activate();
    }

    /// <summary>按 Esc 关闭。</summary>
    private void CloseWindow(object sender, ExecutedRoutedEventArgs e) => Close();
}
