using BetterGenshinImpact.Core.Config;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Windows;

public partial class AutoPickBlacklistConfigViewModel : AutoPickConfigWindowViewModelBase
{
    private const string DoNotPickFileName = "pick_black_lists.txt";
    private const string FuzzyDoNotPickFileName = "pick_fuzzy_black_lists.txt";
    private const string PickFileName = "pick_white_lists.txt";

    /// <summary>
    /// 正在编辑的账号设置，打开窗口后不随当前账号改变
    /// </summary>
    private readonly AccountConfig _account;

    [ObservableProperty] private bool _pickEnabled;

    [ObservableProperty] private string _doNotPickText;

    [ObservableProperty] private string _fuzzyDoNotPickText;

    [ObservableProperty] private string _pickText;

    public AutoPickBlacklistConfigViewModel(AccountConfig account)
    {
        _account = account;
        var config = account.AutoPickConfig;
        _pickEnabled = config.BlacklistModePickEnabled;
        _doNotPickText = Global.ReadAllTextIfExist(_account.GetListPath(DoNotPickFileName)) ?? string.Empty;
        _fuzzyDoNotPickText = Global.ReadAllTextIfExist(_account.GetListPath(FuzzyDoNotPickFileName)) ?? string.Empty;
        _pickText = Global.ReadAllTextIfExist(_account.GetListPath(PickFileName)) ?? string.Empty;
    }

    [RelayCommand]
    private void Save()
    {
        SaveAndClose(() =>
        {
            Global.WriteAllText(_account.GetListPath(DoNotPickFileName), DoNotPickText);
            Global.WriteAllText(_account.GetListPath(FuzzyDoNotPickFileName), FuzzyDoNotPickText);
            Global.WriteAllText(_account.GetListPath(PickFileName), PickText);
            _account.AutoPickConfig.BlacklistModePickEnabled = PickEnabled;
        });
    }
}
