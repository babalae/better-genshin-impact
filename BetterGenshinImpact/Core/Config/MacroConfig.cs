using BetterGenshinImpact.GameTask.AutoFight;
using BetterGenshinImpact.GameTask.QuickClaimReward;
using CommunityToolkit.Mvvm.ComponentModel;
using System;

namespace BetterGenshinImpact.Core.Config;

[Serializable]
public partial class MacroConfig : ObservableObject
{
    /// <summary>
    ///     高延迟下强化的额外等待时间
    ///     https://github.com/babalae/better-genshin-impact/issues/9
    /// </summary>
    [ObservableProperty]
    private int _enhanceWaitDelay;

    /// 长按鼠标左键连发，默认关闭。
    [ObservableProperty]
    private bool _leftMouseRepeatEnabled;

    /// 长按鼠标右键连发，默认关闭。
    [ObservableProperty]
    private bool _rightMouseRepeatEnabled;

    /// 长按Shift连发，默认关闭。
    [ObservableProperty]
    private bool _shiftRepeatEnabled;

    /// <summary>
    ///     F连发时间间隔
    /// </summary>
    [ObservableProperty]
    private int _fFireInterval = 100;

    /// <summary>
    ///     长按F变F连发
    /// </summary>
    [ObservableProperty]
    private bool _fPressHoldToContinuationEnabled;

    /// <summary>
    ///     转圈圈时间间隔
    /// </summary>
    [ObservableProperty]
    private int _runaroundInterval = 10;

    /// <summary>
    ///     转圈圈鼠标右移长度
    /// </summary>
    [ObservableProperty]
    private int _runaroundMouseXInterval = 500;

    /// <summary>
    ///     空格连发时间间隔
    /// </summary>
    [ObservableProperty]
    private int _spaceFireInterval = 100;

    /// <summary>
    ///     长按空格变空格连发
    /// </summary>
    [ObservableProperty]
    private bool _spacePressHoldToContinuationEnabled;

    /// <summary>
    ///     一键战斗宏启用状态
    /// </summary>
    [ObservableProperty]
    private bool _combatMacroEnabled;

    /// <summary>
    ///     一键战斗宏快捷键模式
    /// </summary>
    [ObservableProperty]
    private string _combatMacroHotkeyMode = OneKeyFightTask.HoldOnMode;

    /// <summary>
    ///     一键战斗宏优先级
    /// </summary>
    [ObservableProperty]
    private int _combatMacroPriority = 1;

    /// <summary>
    ///     一键领取奖励快捷键模式
    /// </summary>
    [ObservableProperty]
    private string _oneKeyClaimRewardHotkeyMode = OneKeyClaimRewardTask.ClickOnceMode;

    /// <summary>
    ///     一键领取奖励未找到领取图标时滚轮下滑
    /// </summary>
    [ObservableProperty]
    private bool _oneKeyClaimRewardScrollDownEnabled;

    /// <summary>
    ///     一键领取奖励滚轮下滑幅度
    /// </summary>
    [ObservableProperty]
    private int _oneKeyClaimRewardScrollDownAmount = 2;
}
