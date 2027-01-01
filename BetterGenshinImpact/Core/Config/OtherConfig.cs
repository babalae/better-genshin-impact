using System;
using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.Model;
using BetterGenshinImpact.GameTask.Common.Job;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.Core.Config;


[Serializable]
public partial class OtherConfig : ObservableObject
{
    //调度器任务和部分独立任务，失去焦点，自动激活游戏窗口
    [ObservableProperty]
    private bool _restoreFocusOnLostEnabled = false;

    /// <summary>
    /// 独立任务运行期间是否临时开启 Windows 勿扰，任务结束后恢复原通知设置。
    /// </summary>
    [ObservableProperty]
    private bool _suppressWindowsNotificationsDuringSoloTask;
    //物品图标识别模型
    [ObservableProperty]
    private ItemIconRecognitionMode _itemIconRecognitionMode = ItemIconRecognitionMode.Item;
    // OCR 模型改为可插拔能力，选择保存在 PluginConfig.Selections；旧的 ocrConfig 字段不再读取，所有用户使用 PP-OCRv6
    
    //切换队伍时，单次滑动的距离（单位：栏）
    [ObservableProperty]
    private double _switchPartyScrollDistance = 3;

    //切换队伍时，所有硬编码延迟的放大系数，数值越大等待越久（默认1）
    [ObservableProperty]
    private double _switchPartyHardcodeDelayFactor = 1;

    //public partial class OtherConfig : ObservableObject
    
    /// <summary>
    /// 游戏语言名称
    /// </summary>
    [ObservableProperty]
    private string _gameCultureInfoName = "zh-Hans";

    /// <summary>
    /// BGI界面语言名称
    /// </summary>
    [ObservableProperty]
    private string _uiCultureInfoName = "zh-Hans";

}
