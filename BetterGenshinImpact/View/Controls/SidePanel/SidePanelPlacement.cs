using System;
using System.Drawing;

namespace BetterGenshinImpact.View.Controls.SidePanel;

/// <summary>打开侧栏时窗口怎样变化，单位为屏幕像素。</summary>
/// <param name="Grow">窗口加宽多少；不足侧栏宽度的部分由页面让出。</param>
/// <param name="Shift">窗口向左移动多少。</param>
public readonly record struct SidePanelPlacement(int Grow, int Shift)
{
    /// <summary>
    /// 按窗口所在显示器剩余的空间计算：优先向右加宽，右边不够时向左移，屏幕放不下时只加宽到占满。
    /// 不盖住任务栏，也不伸到旁边的显示器。
    /// </summary>
    /// <param name="window">窗口现在的位置和大小。</param>
    /// <param name="workArea">显示器的工作区，不含任务栏。</param>
    /// <param name="sideWidth">侧栏的宽度。</param>
    public static SidePanelPlacement Calculate(Rectangle window, Rectangle workArea, int sideWidth)
    {
        // 窗口有一部分已经在屏幕外时，那一侧没有空间
        var right = Math.Max(0, workArea.Right - window.Right);
        var left = Math.Max(0, window.Left - workArea.Left);
        var grow = Math.Min(sideWidth, right + left);
        return new SidePanelPlacement(grow, Math.Max(0, grow - right));
    }
}
