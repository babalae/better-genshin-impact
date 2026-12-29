using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.GameTask.QuickTeleport.Assets;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Drawing;

namespace BetterGI.Plugin.GeminiTeleport;

/// <summary>
/// 基米传送专属识别资产，按 (程序目录, 捕获分辨率) 缓存。
/// 自持 5 个核心界面模板，同时转发宿主 <see cref="QuickTeleportAssets"/> 的选点图标列表。
/// </summary>
internal sealed class GeminiTeleportAssets
{
    private static readonly AssetsCache<(string PluginDirectory, CaptureSize CaptureSize), GeminiTeleportAssets> Cache =
        new(static key => new GeminiTeleportAssets(key.PluginDirectory, key.CaptureSize));

    private readonly QuickTeleportAssets _publicAssets;

    private GeminiTeleportAssets(string pluginDirectory, CaptureSize captureSize)
    {
        if (string.IsNullOrWhiteSpace(pluginDirectory))
        {
            throw new ArgumentException("程序目录不能为空", nameof(pluginDirectory));
        }

        _publicAssets = QuickTeleportAssets.Get(captureSize.Width, captureSize.Height);

        Rect captureRect = captureSize.CaptureRect;
        double scale = captureSize.AssetScale;

        MapScaleButtonRo = new RecognitionObject
        {
            Name = "MapScaleButtonFastDrag",
            RecognitionType = RecognitionTypes.TemplateMatch,
            TemplateImageMat = GeminiAssetLoader.LoadAssetImage(pluginDirectory, "QuickTeleport", "MapScaleButtonFastDrag.png", captureSize.Width, captureSize.Height),
            RegionOfInterest = new Rect(
                (int)(30 * scale),
                (int)(440 * scale),
                (int)(40 * scale),
                (int)(200 * scale)),
            UseMask = true,
            MaskColor = Color.FromArgb(0, 255, 0),
            DrawOnWindow = true,
            Use3Channels = true,
            TemplateMatchMode = TemplateMatchModes.SqDiffNormed,
            Threshold = 0.95
        }.InitTemplate();

        TeleportButtonRo = new RecognitionObject
        {
            Name = "GoTeleport",
            RecognitionType = RecognitionTypes.TemplateMatch,
            TemplateImageMat = GeminiAssetLoader.LoadAssetImage(pluginDirectory, "QuickTeleport", "GoTeleport.png", captureSize.Width, captureSize.Height),
            RegionOfInterest = new Rect(
                (int)(1440 * scale),
                captureRect.Height - (int)(120 * scale),
                (int)(100 * scale),
                (int)(120 * scale)),
            DrawOnWindow = false
        }.InitTemplate();

        MapCloseButtonWhiteRo = new RecognitionObject
        {
            Name = "MapCloseButton",
            RecognitionType = RecognitionTypes.TemplateMatch,
            TemplateImageMat = GeminiAssetLoader.LoadAssetImage(pluginDirectory, "QuickTeleport", "MapCloseButtonWhite.png", captureSize.Width, captureSize.Height),
            RegionOfInterest = new Rect(
                captureRect.Width - (int)(80 * scale),
                (int)(5 * scale),
                (int)(70 * scale),
                (int)(70 * scale)),
            DrawOnWindow = true
        }.InitTemplate();

        MapUndergroundToGroundButtonRo = new RecognitionObject
        {
            Name = "MapUndergroundToGroundButtonFastDrag",
            RecognitionType = RecognitionTypes.TemplateMatch,
            TemplateImageMat = GeminiAssetLoader.LoadAssetImage(pluginDirectory, "QuickTeleport", "MapUndergroundToGroundButtonFastDrag.png", captureSize.Width, captureSize.Height),
            RegionOfInterest = new Rect(
                captureRect.Width - (int)(120 * scale),
                (int)(250 * scale),
                (int)(90 * scale),
                (int)(570 * scale)),
            UseMask = true,
            Use3Channels = true,
            MaskColor = Color.FromArgb(0, 255, 0),
            DrawOnWindow = true,
            Threshold = 0.85
        }.InitTemplate();

        MapUndergroundSwitchButtonRo = new RecognitionObject
        {
            Name = "MapUndergroundSwitchButtonFastDrag",
            RecognitionType = RecognitionTypes.TemplateMatch,
            TemplateImageMat = GeminiAssetLoader.LoadAssetImage(pluginDirectory, "QuickTeleport", "MapUndergroundSwitchButtonFastDrag.png", captureSize.Width, captureSize.Height),
            RegionOfInterest = new Rect(
                captureRect.Width - (int)(120 * scale),
                (int)(250 * scale),
                (int)(90 * scale),
                (int)(570 * scale)),
            Use3Channels = true,
            UseMask = true,
            MaskColor = Color.FromArgb(0, 255, 0),
            DrawOnWindow = true,
            Threshold = 0.8
        }.InitTemplate();
    }

    public RecognitionObject TeleportButtonRo { get; }
    public RecognitionObject MapScaleButtonRo { get; }
    public RecognitionObject MapCloseButtonWhiteRo { get; }
    public RecognitionObject MapUndergroundToGroundButtonRo { get; }
    public RecognitionObject MapUndergroundSwitchButtonRo { get; }

    // 点选前已存在的详情面板也有传送按钮，不能将它当作本次点击产生的结果。
    internal bool HasOpenPanel(ImageRegion frame)
    {
        using var close = frame.Find(MapCloseButtonWhiteRo);
        if (close.IsExist())
        {
            return true;
        }

        using var teleport = frame.Find(TeleportButtonRo);
        return teleport.IsExist();
    }

    public Rect MapChooseIconRoi => _publicAssets.MapChooseIconRoi;
    public IReadOnlyList<RecognitionObject> MapChooseIconRoList => _publicAssets.MapChooseIconRoList;
    public IReadOnlyList<Mat> MapChooseIconGreyMatList => _publicAssets.MapChooseIconGreyMatList;

    public static GeminiTeleportAssets Get(string pluginDirectory, BetterGenshinImpact.GameTask.Model.Area.Region region)
        => Cache.Get((pluginDirectory, CaptureSize.From(region)));

    public static GeminiTeleportAssets Get(string pluginDirectory, int captureWidth, int captureHeight)
        => Cache.Get((pluginDirectory, new CaptureSize(captureWidth, captureHeight)));
}
