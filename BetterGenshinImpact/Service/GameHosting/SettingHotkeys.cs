using System;
using System.Collections.Generic;
using BetterGenshinImpact.Core.Config;

namespace BetterGenshinImpact.Service.GameHosting;

/// <summary>
/// 只切换一项设置的快捷键。桌面分身里按下时，分身进程先切换自己的设置，立即生效；
/// 再经 <c>hotkey</c> 消息把结果交给主程序保存，因为只有主程序写设置。
/// </summary>
public static class SettingHotkeys
{
    /// <summary>
    /// 快捷键对应的设置，键为快捷键设置的属性名。
    /// </summary>
    private static readonly Dictionary<string, SettingHotkey> Settings = new(StringComparer.Ordinal)
    {
        // 状态窗口与日志窗口同步
        [nameof(HotKeyConfig.LogBoxDisplayHotkey)] = new("日志与状态窗口", config => config.MaskWindowConfig.ShowLogBox,
            (config, value) => config.MaskWindowConfig.ShowStatus = config.MaskWindowConfig.ShowLogBox = value),
        [nameof(HotKeyConfig.OverlayMetricsDisplayHotkey)] = new("遮罩指标栏", config => config.MaskWindowConfig.ShowOverlayMetrics,
            (config, value) => config.MaskWindowConfig.ShowOverlayMetrics = value),
        [nameof(HotKeyConfig.AutoPickEnabledHotkey)] = new("自动拾取", config => config.AutoPickConfig.Enabled,
            (config, value) => config.AutoPickConfig.Enabled = value),
        [nameof(HotKeyConfig.AutoSkipEnabledHotkey)] = new("自动剧情", config => config.AutoSkipConfig.Enabled,
            (config, value) => config.AutoSkipConfig.Enabled = value),
        [nameof(HotKeyConfig.AutoSkipHangoutEnabledHotkey)] = new("自动邀约", config => config.AutoSkipConfig.AutoHangoutEventEnabled,
            (config, value) => config.AutoSkipConfig.AutoHangoutEventEnabled = value),
        [nameof(HotKeyConfig.AutoFishingEnabledHotkey)] = new("自动钓鱼", config => config.AutoFishingConfig.Enabled,
            (config, value) => config.AutoFishingConfig.Enabled = value),
        [nameof(HotKeyConfig.QuickTeleportEnabledHotkey)] = new("快速传送", config => config.QuickTeleportConfig.Enabled,
            (config, value) => config.QuickTeleportConfig.Enabled = value),
        [nameof(HotKeyConfig.SkillCdEnabledHotkey)] = new("冷却提示", config => config.SkillCdConfig.Enabled,
            (config, value) => config.SkillCdConfig.Enabled = value),
        [nameof(HotKeyConfig.MapMaskEnabledHotkey)] = new("地图遮罩", config => config.MapMaskConfig.Enabled,
            (config, value) => config.MapMaskConfig.Enabled = value)
    };

    /// <summary>
    /// 切换快捷键对应的设置。
    /// </summary>
    /// <param name="config">要修改的设置</param>
    /// <param name="hotkeyName">快捷键设置的属性名</param>
    /// <returns>设置的名称和切换后的值</returns>
    /// <exception cref="ArgumentException">不是只切换设置的快捷键</exception>
    public static (string Name, bool IsEnabled) Toggle(AllConfig config, string hotkeyName)
    {
        var setting = Find(hotkeyName);
        var isEnabled = !setting.Read(config);
        setting.Write(config, isEnabled);
        return (setting.Name, isEnabled);
    }

    /// <summary>
    /// 把快捷键对应的设置改为指定的值。
    /// </summary>
    /// <param name="config">要修改的设置</param>
    /// <param name="hotkeyName">快捷键设置的属性名</param>
    /// <param name="isEnabled">新的值</param>
    /// <exception cref="ArgumentException">不是只切换设置的快捷键</exception>
    public static void Set(AllConfig config, string hotkeyName, bool isEnabled) => Find(hotkeyName).Write(config, isEnabled);

    /// <summary>
    /// 查找快捷键对应的设置。
    /// </summary>
    private static SettingHotkey Find(string hotkeyName)
        => Settings.GetValueOrDefault(hotkeyName) ?? throw new ArgumentException($"快捷键 {hotkeyName} 不切换设置。", nameof(hotkeyName));

    /// <summary>
    /// 一个快捷键对应的设置。
    /// </summary>
    /// <param name="Name">显示在日志中的名称</param>
    /// <param name="Read">读取当前值</param>
    /// <param name="Write">写入新的值</param>
    private sealed record SettingHotkey(string Name, Func<AllConfig, bool> Read, Action<AllConfig, bool> Write);
}
