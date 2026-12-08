using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Mask;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Service;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace BetterGenshinImpact.GameTask.SkillCd;

/// <summary>
/// 技能 CD 遮罩渲染器：按 SkillCd 模块的用户配置（相对头像的偏移、缩放、HideWhenZero）生成全队 CD 徽标。
/// 徽标为深色色块 + 白色粗体数字 + 底边进度条，进度条随冷却从红色渐变到绿色，就绪时进度条走满并显示为绿色。
/// 供不同模块复用，样式在这里算好后写进图形，遮罩窗口的绘制层不需要认识技能 CD。
/// </summary>
public static class SkillCdOverlayRenderer
{
    /// <summary>
    /// CD 小于该值时视为就绪，进度条直接走满
    /// </summary>
    private const double ReadyThresholdSeconds = 0.8;

    /// <summary>
    /// 冷却中与就绪：近乎不透明的深色块 + 白字，在亮色和暗色画面上都清晰；两者只靠进度条区分
    /// </summary>
    private static readonly MaskWindowDrawingBadgeStyle BadgeStyle = new(
        Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF),
        Color.FromArgb(0xEB, 0x11, 0x13, 0x17),
        Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));

    /// <summary>
    /// 未知（"?"）：深色块 + 灰字，进度条只显示底槽
    /// </summary>
    private static readonly MaskWindowDrawingBadgeStyle UnknownStyle = BadgeStyle with
    {
        Foreground = Color.FromArgb(0xFF, 0xA3, 0xA9, 0xB2)
    };

    /// <summary>
    /// 进度条底槽颜色
    /// </summary>
    private static readonly Color ProgressTrackColor = Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF);

    /// <summary>
    /// 编辑模式下预览用的示例：冷却刚开始、冷却过半、就绪、未知各一个
    /// </summary>
    private static readonly SkillCdSlot?[] PreviewSlots =
    [
        new SkillCdSlot(12.3, 15),
        new SkillCdSlot(4.5, 10),
        new SkillCdSlot(0, 0),
        new SkillCdSlot(double.NaN, 0),
    ];

    /// <summary>
    /// 技能 CD 徽标属于功能提示，不受「在遮罩上显示识别结果」开关影响
    /// </summary>
    public static MaskWindowDrawingGroup CreateGroup(string drawKey)
    {
        return new MaskWindowDrawingGroup(drawKey, MaskWindowDrawingKind.Feature);
    }

    /// <summary>
    /// 配置根。静态渲染器没有创建方可以传配置，暂时读配置根（见 task-context-removal.md 第 5 节）
    /// </summary>
    private static AllConfig Config => ConfigService.Config!;

    /// <summary>
    /// 渲染/清理 CD 遮罩徽标
    /// </summary>
    /// <param name="runtime">提供画面尺寸的运行环境</param>
    /// <param name="drawingBoard">遮罩窗口绘制入口</param>
    /// <param name="drawKey">遮罩分组名，调用方各自持有并负责清理</param>
    /// <param name="slots">固定 4 槽的 CD 显示数据（由 <see cref="SkillCdProgressTracker"/> 生成）：null 不绘制</param>
    public static void Update(GameRuntime runtime, IMaskWindowDrawingBoard drawingBoard, string drawKey, IReadOnlyList<SkillCdSlot?> slots)
    {
        var group = CreateGroup(drawKey);
        var screen = runtime.SystemInfo.GameScreenSize;
        var config = Config.SkillCdConfig;

        // 徽标坐标使用整个游戏画面的捕获像素
        var badges = CreateBadges(new Size(screen.Width, screen.Height), config, slots, config.HideWhenZero);
        if (badges.Count == 0)
        {
            drawingBoard.Clear(group);
            return;
        }

        drawingBoard.Set(group, badges);
    }

    /// <summary>
    /// 生成编辑模式下的预览徽标，坐标与 area 同单位
    /// </summary>
    /// <param name="area">游戏画面尺寸（遮罩窗口单位）</param>
    /// <param name="config">技能 CD 配置</param>
    public static IReadOnlyList<MaskWindowDrawingBadge> CreatePreviewBadges(Size area, SkillCdConfig config)
    {
        // 预览需要展示全部 4 个槽位，不受"冷却为0时隐藏"影响
        return CreateBadges(area, config, PreviewSlots, hideWhenZero: false);
    }

    /// <summary>
    /// 按槽位生成徽标：位置由 <see cref="SkillCdOverlayLayout"/> 计算，样式按冷却状态选择
    /// </summary>
    private static List<MaskWindowDrawingBadge> CreateBadges(Size area, SkillCdConfig config, IReadOnlyList<SkillCdSlot?> slots, bool hideWhenZero)
    {
        var rects = SkillCdOverlayLayout.GetBadgeRects(area, config.OffsetX, config.OffsetY, config.Scale);
        var badges = new List<MaskWindowDrawingBadge>(SkillCdOverlayLayout.SlotCount);

        for (var i = 0; i < SkillCdOverlayLayout.SlotCount && i < slots.Count; i++)
        {
            if (slots[i] is not { } slot || rects[i].Width <= 0 || rects[i].Height <= 0)
            {
                continue;
            }

            // 如果启用了"冷却为0时隐藏"，且CD为0，则跳过
            if (hideWhenZero && !slot.IsUnknown && slot.Remaining <= 0)
            {
                continue;
            }

            badges.Add(CreateBadge(rects[i], slot));
        }

        return badges;
    }

    /// <summary>
    /// 单个徽标：未知显示"?"与空进度条；其余显示一位小数。
    /// 按显示出来的数值判断是否就绪，与文字保持一致：就绪时进度条走满为绿色，样式与冷却中相同
    /// </summary>
    private static MaskWindowDrawingBadge CreateBadge(Rect bounds, SkillCdSlot slot)
    {
        if (slot.IsUnknown)
        {
            return new MaskWindowDrawingBadge(bounds, "?", UnknownStyle,
                new MaskWindowDrawingProgress(0, ProgressTrackColor, ProgressTrackColor));
        }

        var text = Math.Max(0, slot.Remaining).ToString("F1", CultureInfo.InvariantCulture);
        var isReady = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var shown)
                      && shown < ReadyThresholdSeconds;
        var progress = isReady ? 1 : slot.Progress;
        return new MaskWindowDrawingBadge(bounds, text, BadgeStyle,
            new MaskWindowDrawingProgress(progress, GetProgressColor(progress), ProgressTrackColor));
    }

    /// <summary>
    /// 进度条颜色：按色相从红（0°）经橙、黄过渡到绿（120°），避免 RGB 直接插值时中段发灰发褐。
    /// 色相按进度的 1.5 次方变化，冷却前半段停留在红、橙色，临近就绪才快速转绿
    /// </summary>
    private static Color GetProgressColor(double progress)
    {
        const double saturation = 0.82;
        var hue = 120 * Math.Pow(Math.Clamp(progress, 0, 1), 1.5);

        // HSV（明度为 1）转 RGB：色相在 0～120° 之间，只涉及红绿两个分量
        var chroma = saturation;
        var secondary = chroma * (1 - Math.Abs(hue / 60 % 2 - 1));
        var min = 1 - chroma;
        var (r, g) = hue < 60 ? (chroma, secondary) : (secondary, chroma);
        return Color.FromRgb(ToByte(r + min), ToByte(g + min), ToByte(min));
    }

    private static byte ToByte(double value)
    {
        return (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);
    }
}
