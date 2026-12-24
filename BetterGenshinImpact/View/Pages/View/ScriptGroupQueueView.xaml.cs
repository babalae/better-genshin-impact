using System.Windows.Controls;
using BetterGenshinImpact.ViewModel.Pages;

namespace BetterGenshinImpact.View.Pages.View;

public partial class ScriptGroupQueueView : UserControl
{
    public ScriptGroupQueueView(ScriptControlViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}
