using BetterGenshinImpact.Core.Llm;
using BetterGenshinImpact.GameTask.AutoCombo.ComboBuild;
using BetterGenshinImpact.GameTask.Runtime.WebPage;
using BetterGenshinImpact.GameTask.UseRedeemCode;
using BetterGenshinImpact.Service.Agent;
using BetterGenshinImpact.Service.Notification;
using CommunityToolkit.Mvvm.ComponentModel;
using Fischless.GameCapture;
using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace BetterGenshinImpact.Core.Config;

/// <summary>
/// 软件设置：全部账号共用，保存在 <c>User/config.json</c>。
/// 换一个账号可能需要不同的设置放在 <see cref="AccountConfig"/>；两部分组合成 <see cref="AllConfig"/> 使用
/// </summary>
[Serializable]
public partial class SoftwareConfig : ObservableObject
{
    /// <summary>
    ///     窗口捕获的方式
    /// </summary>
    [ObservableProperty]
    private string _captureMode = CaptureModes.BitBlt.ToString();

    /// <summary>
    ///     网页版云原神的截图方式，只有网页版实例读取，不影响本地原神
    /// </summary>
    [ObservableProperty]
    private CloudWebCaptureMode _cloudWebCaptureMode = CloudWebCaptureMode.VideoStream;

    /// <summary>
    ///     详细的错误日志
    /// </summary>
    [ObservableProperty]
    private bool _detailedErrorLogs;

    /// <summary>
    ///     不展示新版本提示的最新版本
    /// </summary>
    [ObservableProperty]
    private string _notShowNewVersionNoticeEndVersion = "";

    /// <summary>
    ///     触发器触发频率(ms)
    /// </summary>
    [ObservableProperty]
    private int _triggerInterval = 50;

    /// <summary>
    ///     WGC V2 帧率上限（毫秒，即最小更新间隔，限制 DWM 推帧频率以降低 GPU 占用）
    ///     0 = 不启用限流（默认）；仅 Windows 11 24H2 及以上系统生效
    /// </summary>
    [ObservableProperty]
    private int _wgcMinUpdateIntervalMs;

    /// <summary>
    ///     WGC V2 使用 CPU 颜色转换（BGRA→BGR 由 CPU CvtColor 完成）
    ///     默认关闭 = GPU compute shader 打包 BGR24（回读量更小、CPU 零转换）；重启捕获后生效
    /// </summary>
    [ObservableProperty]
    private bool _wgcV2UseCpuConvert;

    // /// <summary>
    // ///     WGC使用位图缓存
    // ///     高帧率情况下，可能会导致卡顿
    // ///     Windows 版云原神可能会出现黑屏
    // /// </summary>
    // [ObservableProperty]
    // private bool _wgcUseBitmapCache = true;

    /// <summary>
    /// 自动修复Win11下BitBlt截图方式不可用的问题
    /// </summary>
    [ObservableProperty]
    private bool _autoFixWin11BitBlt = true;

    // /// <summary>
    // /// 推理使用的设备
    // /// </summary>
    // [ObservableProperty]
    // private string _inferenceDevice = "CPU";

    [ObservableProperty]
    private List<ValueTuple<string, int, string, string>> _nextScheduledTask = [];
    
    /// <summary>
    /// 禁用键鼠监听，需重启
    /// </summary>
    [ObservableProperty]
    private bool _disableInputMonitor = false;

    /// <summary>
    /// 连续执行任务时，从此任务开始执行
    /// </summary>
    [JsonIgnore]
    public string NextScriptGroupName { get; set; }= string.Empty;
    
    /// <summary>
    /// 当前账号的 ID：界面显示并修改它的设置，见 Docs/design/account-first.md
    /// </summary>
    [ObservableProperty]
    private string _currentAccountId = string.Empty;

    /// <summary>
    ///     遮罩窗口配置
    /// </summary>
    public MaskWindowConfig MaskWindowConfig { get; set; } = new();

    /// <summary>
    ///     通用配置
    /// </summary>
    public CommonConfig CommonConfig { get; set; } = new();

    /// <summary>
    ///     原神启动配置
    /// </summary>
    public GenshinStartConfig GenshinStartConfig { get; set; } = new();

    /// <summary>
    /// 供应商和模型，AI 助手和自动连招共用
    /// </summary>
    public LlmConfig LlmConfig { get; set; } = new();

    /// <summary>
    ///     自动连招配置
    /// </summary>
    public AutoComboBuildConfig AutoComboBuildConfig { get; set; } = new();

    /// <summary>
    /// AI 助手的设置
    /// </summary>
    public AgentConfig AgentConfig { get; set; } = new();

    /// <summary>
    /// 自动使用
    /// </summary>
    public AutoRedeemCodeConfig AutoRedeemCodeConfig { get; set; } = new();

    /// <summary>
    ///     宏配置
    /// </summary>
    public MacroConfig MacroConfig { get; set; } = new();

    /// <summary>
    ///     按键宏全局设置（宏内容保存在 User/BgiMacro）
    /// </summary>
    public KeyMacroConfig KeyMacroConfig { get; set; } = new();

    public RecordConfig RecordConfig { get; set; } = new();

    /// <summary>
    /// 原琴演奏配置
    /// </summary>
    public MusicConfig MusicConfig { get; set; } = new();

    /// <summary>原神自动配音配置，与其他模块共用配置持久化机制。</summary>
    public QuestVoiceConfig QuestVoiceConfig { get; set; } = new();

    /// <summary>
    /// 脚本配置
    /// </summary>
    public ScriptConfig ScriptConfig { get; set; } = new();

    /// <summary>
    ///     快捷键配置
    /// </summary>
    public HotKeyConfig HotKeyConfig { get; set; } = new();

    /// <summary>
    ///     通知配置
    /// </summary>
    public NotificationConfig NotificationConfig { get; set; } = new();

    /// <summary>
    /// 原神按键绑定配置
    /// </summary>
    public KeyBindingsConfig KeyBindingsConfig { get; set; } = new();

    /// <summary>
    /// 其他配置
    /// </summary>
    public OtherConfig OtherConfig { get; set; } = new();

    /// <summary>
    /// 开发者配置
    /// </summary>
    public DevConfig DevConfig { get; set; } = new();

    /// <summary>
    /// 硬件加速设置
    /// </summary>
    public HardwareAccelerationConfig HardwareAccelerationConfig { get; set; } = new();

    /// <summary>
    /// 桌面分身配置
    /// </summary>
    public ChildSessionConfig ChildSessionConfig { get; set; } = new();

    /// <summary>
    /// 本机外部访问服务配置
    /// </summary>
    public ExternalAccessConfig ExternalAccessConfig { get; set; } = new();

    /// <summary>
    /// 网络与代理设置
    /// </summary>
    public NetworkConfig NetworkConfig { get; set; } = new();

    /// <summary>
    /// 存储空间设置
    /// </summary>
    public StorageConfig StorageConfig { get; set; } = new();

    /// <summary>
    /// 悬浮小窗配置
    /// </summary>
    public GuideWindowConfig GuideWindowConfig { get; set; } = new();

    /// <summary>
    /// 插件与可插拔能力配置：启用的插件、各可插拔能力选中的实现
    /// </summary>
    public PluginConfig PluginConfig { get; set; } = new();
}
