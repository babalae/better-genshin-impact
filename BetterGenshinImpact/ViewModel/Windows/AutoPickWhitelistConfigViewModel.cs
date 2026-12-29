using BetterGenshinImpact.Core.Config;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Windows;

public partial class AutoPickWhitelistConfigViewModel : AutoPickConfigWindowViewModelBase
{
    private const string PickFileName = "pick_whitelist_mode_pick_lists.txt";
    private const string DoNotPickFileName = "pick_whitelist_mode_do_not_pick_lists.txt";

    /// <summary>
    /// 正在编辑的账号设置，打开窗口后不随当前账号改变
    /// </summary>
    private readonly AccountConfig _account;

    [ObservableProperty] private bool _doNotPickEnabled;

    [ObservableProperty] private string _pickText;

    [ObservableProperty] private string _doNotPickText;

    public AutoPickWhitelistConfigViewModel(AccountConfig account)
    {
        _account = account;
        var config = account.AutoPickConfig;
        _doNotPickEnabled = config.WhitelistModeDoNotPickEnabled;
        _pickText = Global.ReadAllTextIfExist(_account.GetListPath(PickFileName)) ?? string.Empty;
        _doNotPickText = Global.ReadAllTextIfExist(_account.GetListPath(DoNotPickFileName)) ?? string.Empty;
    }

    [RelayCommand]
    private void Save()
    {
        SaveAndClose(() =>
        {
            Global.WriteAllText(_account.GetListPath(PickFileName), PickText);
            Global.WriteAllText(_account.GetListPath(DoNotPickFileName), DoNotPickText);
            _account.AutoPickConfig.WhitelistModeDoNotPickEnabled = DoNotPickEnabled;
        });
    }
}
