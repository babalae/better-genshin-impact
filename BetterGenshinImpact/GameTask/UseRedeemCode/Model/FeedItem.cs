using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.GameTask.UseRedeemCode.Model;

/// <summary>
/// 一条兑换码动态，对应远程 codes.json 中的一项，也直接用于兑换码窗口显示。
/// </summary>
public partial class FeedItem : ObservableObject
{
    [ObservableProperty] private string _title = string.Empty;

    [ObservableProperty] private string _content = string.Empty;

    [ObservableProperty] private string _time = string.Empty;

    [ObservableProperty] private string _tag = string.Empty;

    [ObservableProperty] private bool _hasTag = false;

    [ObservableProperty] private List<string> _codes = new();

    [ObservableProperty] private string _valid = string.Empty;
}
