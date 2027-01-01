using BetterGenshinImpact.ViewModel.Pages;
using System.Windows.Controls;
using System.Windows.Input;

namespace BetterGenshinImpact.View.Pages;

public partial class MusicPage : UserControl
{
    public MusicPageViewModel ViewModel { get; }

    public MusicPage(MusicPageViewModel viewModel)
    {
        ViewModel = viewModel;
        DataContext = this;
        InitializeComponent();
        Unloaded += OnUnloaded;
    }

    private void OnUnloaded(object sender, System.Windows.RoutedEventArgs e)
    {
        ViewModel.OnNavigatedFrom();
    }

    private void OnFavoriteButtonPreviewMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // 阻止快速连续切换星标时冒泡成 ListView 双击开播。
        e.Handled = true;
    }
}
