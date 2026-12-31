using CommunityToolkit.Mvvm.ComponentModel;
using System;

namespace BetterGenshinImpact.Core.Config;

/// <summary>
/// 不属于具体功能的账号设置
/// </summary>
[Serializable]
public partial class AccountGeneralConfig : ObservableObject
{
    //自动领取派遣任务城市
    [ObservableProperty]
    private string _autoFetchDispatchAdventurersGuildCountry = "无";

    /// <summary>
    /// 米游社登录信息，每个账号对应自己的通行证
    /// </summary>
    [ObservableProperty]
    private MiyousheConfig _miyousheConfig = new();
}

/// <summary>
/// 米游社登录信息，用于读取札记等数据
/// </summary>
public partial class MiyousheConfig : ObservableObject
{
    //cookie
    [ObservableProperty]
    private string _cookie = "";

    //与调度器日志处相互同步cookie
    [ObservableProperty]
    private bool _logSyncCookie = true;
}
