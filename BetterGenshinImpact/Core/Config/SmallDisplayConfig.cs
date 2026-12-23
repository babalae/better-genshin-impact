using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.Core.Config;

/// <summary>电脑在局域网内使用的 SD2 连接。</summary>
public sealed partial class SmallDisplayConfig : ObservableObject
{
    /// <summary>是否向小屏幕发送任务状态。</summary>
    [ObservableProperty]
    private bool _enabled;

    /// <summary>已配对设备的地址和凭证，一次更新整条记录。</summary>
    [ObservableProperty]
    private SmallDisplayConnection? _connection;
}

/// <summary>保存配对信息，避免后台读取到来自不同设备的地址与凭证。</summary>
public sealed record SmallDisplayConnection(string Address, string DeviceId, string Token);
