using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.Core.Config;

public enum OverlayMetricItem
{
    GameFps,
    ProcessingCost,
    PeakProcessingCost,
    CaptureCost,
    TriggerCost,
    SkippedTicks,
    CpuUsage,
    GpuUsage,
    MemoryUsage,
    BgiMemoryUsage,
    BgiCpuUsage
}

/// <summary>
/// 指标在遮罩指标栏中的分组。
/// </summary>
public enum OverlayMetricGroup
{
    /// <summary>游戏自身的指标</summary>
    Game,

    /// <summary>BetterGI 截图识别流程的指标</summary>
    Recognition,

    /// <summary>系统硬件占用</summary>
    System,

    /// <summary>BetterGI 进程自身的资源占用</summary>
    Bgi
}

public static class OverlayMetricItemDefaults
{
    // 显式顺序同时决定遮罩指标栏显示顺序和设置页复选框顺序；同组指标需保持相邻，不要随手改回 Enum.GetValues。
    public static IReadOnlyList<OverlayMetricItem> AllItems { get; } =
    [
        OverlayMetricItem.GameFps,
        OverlayMetricItem.ProcessingCost,
        OverlayMetricItem.PeakProcessingCost,
        OverlayMetricItem.CaptureCost,
        OverlayMetricItem.TriggerCost,
        OverlayMetricItem.SkippedTicks,
        OverlayMetricItem.GpuUsage,
        OverlayMetricItem.CpuUsage,
        OverlayMetricItem.MemoryUsage,
        OverlayMetricItem.BgiMemoryUsage,
        OverlayMetricItem.BgiCpuUsage
    ];

    public static Dictionary<string, bool> CreateDefaultItems()
    {
        return AllItems.ToDictionary(item => item.ToString(), IsEnabledByDefault);
    }

    public static bool IsEnabledByDefault(OverlayMetricItem item)
    {
        // 默认只开启低风险的常用实时指标；硬件传感器项由用户按需开启，读不到时也不会占位显示。
        return item is OverlayMetricItem.GameFps
            or OverlayMetricItem.ProcessingCost
            or OverlayMetricItem.PeakProcessingCost
            or OverlayMetricItem.CaptureCost
            or OverlayMetricItem.SkippedTicks
            or OverlayMetricItem.BgiMemoryUsage
            or OverlayMetricItem.MemoryUsage;
    }

    public static string GetDisplayName(OverlayMetricItem item)
    {
        return item switch
        {
            OverlayMetricItem.GameFps => "游戏帧率",
            OverlayMetricItem.ProcessingCost => "处理耗时",
            OverlayMetricItem.PeakProcessingCost => "峰值耗时",
            OverlayMetricItem.CaptureCost => "截图耗时",
            OverlayMetricItem.TriggerCost => "触发器耗时",
            OverlayMetricItem.SkippedTicks => "跳过次数",
            OverlayMetricItem.CpuUsage => "CPU占用",
            OverlayMetricItem.GpuUsage => "显卡占用",
            OverlayMetricItem.MemoryUsage => "内存占用",
            OverlayMetricItem.BgiMemoryUsage => "BGI内存",
            OverlayMetricItem.BgiCpuUsage => "BGI CPU",
            _ => item.ToString()
        };
    }

    /// <summary>
    /// 指标所属分组。
    /// </summary>
    public static OverlayMetricGroup GetGroup(OverlayMetricItem item)
    {
        return item switch
        {
            OverlayMetricItem.GameFps => OverlayMetricGroup.Game,
            OverlayMetricItem.CpuUsage or OverlayMetricItem.GpuUsage or OverlayMetricItem.MemoryUsage => OverlayMetricGroup.System,
            OverlayMetricItem.BgiMemoryUsage or OverlayMetricItem.BgiCpuUsage => OverlayMetricGroup.Bgi,
            _ => OverlayMetricGroup.Recognition
        };
    }

    /// <summary>
    /// 分组在指标栏中显示的标签。
    /// </summary>
    public static string GetGroupName(OverlayMetricGroup group)
    {
        return group switch
        {
            OverlayMetricGroup.Game => "游戏",
            OverlayMetricGroup.Recognition => "识别",
            OverlayMetricGroup.System => "系统",
            OverlayMetricGroup.Bgi => "BGI",
            _ => group.ToString()
        };
    }

    /// <summary>
    /// 指标在遮罩指标栏中显示的短名称；分组标签已说明归属，这里只保留区分组内指标所需的部分。
    /// </summary>
    public static string GetOverlayName(OverlayMetricItem item)
    {
        return item switch
        {
            OverlayMetricItem.GameFps => "帧率",
            OverlayMetricItem.ProcessingCost => "处理",
            OverlayMetricItem.PeakProcessingCost => "峰值",
            OverlayMetricItem.CaptureCost => "截图",
            OverlayMetricItem.TriggerCost => "触发器",
            OverlayMetricItem.SkippedTicks => "跳过",
            OverlayMetricItem.CpuUsage or OverlayMetricItem.BgiCpuUsage => "CPU",
            OverlayMetricItem.GpuUsage => "GPU",
            OverlayMetricItem.MemoryUsage or OverlayMetricItem.BgiMemoryUsage => "内存",
            _ => GetDisplayName(item)
        };
    }

    public static string GetToolTipText(OverlayMetricItem item)
    {
        return item switch
        {
            OverlayMetricItem.GameFps => "游戏当前渲染帧率。",
            OverlayMetricItem.ProcessingCost => "BetterGI 每轮截图、识别和触发器处理的总耗时。",
            OverlayMetricItem.PeakProcessingCost => "最近 5 秒内 BetterGI 单轮处理耗时的峰值。",
            OverlayMetricItem.CaptureCost => "单次获取游戏画面的耗时。",
            OverlayMetricItem.TriggerCost => "本轮实际执行触发器的总耗时。",
            OverlayMetricItem.SkippedTicks => "上一轮未结束导致本秒跳过的调度次数。",
            OverlayMetricItem.CpuUsage => "CPU 总占用率，读取不到时自动隐藏。",
            OverlayMetricItem.GpuUsage => "原神当前使用显卡的整体占用率，按最繁忙 GPU 引擎计算；不可用时自动隐藏。",
            OverlayMetricItem.MemoryUsage => "系统内存占用率，读取不到时自动隐藏。",
            OverlayMetricItem.BgiMemoryUsage => "BetterGI 进程自身占用的私有内存。",
            OverlayMetricItem.BgiCpuUsage => "BetterGI 进程自身占用的 CPU 使用率。",
            _ => string.Empty
        };
    }
}
