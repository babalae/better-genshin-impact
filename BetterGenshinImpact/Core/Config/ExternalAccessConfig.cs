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
    /// 受限令牌能否运行任务：快速运行、脚本、独立任务、计划和自动演奏，以及停止和暂停。
    /// </summary>
    [ObservableProperty]
    private bool _limitedTokenCanRunTasks = true;

    /// <summary>
    /// 受限令牌能否操作游戏：打开和关闭游戏、截图和识别画面、键鼠、按键宏。
    /// </summary>
    [ObservableProperty]
    private bool _limitedTokenCanOperateGame = true;

    /// <summary>
    /// 受限令牌能否查看和编辑计划的内容与触发器。
    /// </summary>
    [ObservableProperty]
    private bool _limitedTokenCanEditPlans = true;

    /// <summary>
    /// 受限令牌能否查看和修改账号的设置、在哪里玩、实时触发功能、战斗队伍和路线完成记录。
    /// </summary>
    [ObservableProperty]
    private bool _limitedTokenCanChangeSettings = true;

    /// <summary>
    /// 受限令牌能否管理软件：日志、插件、脚本仓库、通知、下载和存储。
    /// </summary>
    [ObservableProperty]
    private bool _limitedTokenCanManageSoftware = true;

    /// <summary>
    /// 受限令牌能否退出软件。退出后只能在电脑上重新打开，因此默认不允许。
    /// </summary>
    [ObservableProperty]
    private bool _limitedTokenCanShutdown;
}
