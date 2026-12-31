using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.ComponentModel.DataAnnotations;

namespace BetterGenshinImpact.Core.Config;

/// <summary>
/// BetterGI 本机外部访问服务配置。
/// </summary>
[Serializable]
public partial class ExternalAccessConfig : ObservableValidator
{
    /// <summary>
    /// 是否启用 HTTP API。
    /// </summary>
    [ObservableProperty]
    private bool _httpApiEnabled;

    /// <summary>
    /// 是否启用 WebSocket 实时日志。
    /// </summary>
    [ObservableProperty]
    private bool _webSocketEnabled;

    /// <summary>
    /// 是否启用 MCP Streamable HTTP 服务。
    /// </summary>
    [ObservableProperty]
    private bool _mcpEnabled;

    /// <summary>
    /// 本机外部访问服务共享端口。
    /// </summary>
    [ObservableProperty]
    [NotifyDataErrorInfo]
    [Range(1024, 65535, ErrorMessage = "端口必须在 1024 到 65535 之间。")]
    private int _port = 30648;

    /// <summary>
    /// 受限令牌能否运行任务：开始和停止任务、打开和关闭游戏、开关功能。
    /// </summary>
    [ObservableProperty]
    private bool _limitedTokenCanControl = true;

    /// <summary>
    /// 受限令牌能否修改或删除计划、设置等保存的数据。
    /// </summary>
    [ObservableProperty]
    private bool _limitedTokenCanManage = true;

    /// <summary>
    /// 受限令牌能否直接操作键盘和鼠标。
    /// </summary>
    [ObservableProperty]
    private bool _limitedTokenCanInput = true;

    /// <summary>
    /// 受限令牌能否退出软件。退出后只能在电脑上重新打开，因此默认不允许。
    /// </summary>
    [ObservableProperty]
    private bool _limitedTokenCanShutdown;
}
