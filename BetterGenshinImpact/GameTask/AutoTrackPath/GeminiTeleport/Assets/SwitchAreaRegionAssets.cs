using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Model.Area;
using OpenCvSharp;
using System;
using System.Collections.Generic;

namespace BetterGI.Plugin.GeminiTeleport;

/// <summary>
/// 地区切换菜单模板资产（覆盖 16 个地区的主/备共 31 张模板），按 (程序目录, 捕获分辨率) 缓存。
/// </summary>
internal sealed class SwitchAreaRegionAssets
{
    private const double MatchThreshold = 0.8d;

    private static readonly AssetsCache<(string PluginDirectory, CaptureSize CaptureSize), SwitchAreaRegionAssets> Cache =
        new(static key => new SwitchAreaRegionAssets(key.PluginDirectory, key.CaptureSize));

    private static readonly string[] AllAreaNames =
    [
        "蒙德", "璃月", "稻妻", "须弥", "枫丹", "纳塔", "挪德卡莱", "至冬",
        "层岩巨渊", "渊下宫", "旧日之海", "远古圣山", "空之神殿", "霜月",
        "尘歌壶", "千星奇域"
    ];

    private static readonly IReadOnlyDictionary<string, string> AreaNameToTemplateFile = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["蒙德"] = "switch\\mengde.png",
        ["璃月"] = "switch\\liyue.png",
        ["稻妻"] = "switch\\daozhi.png",
        ["须弥"] = "switch\\xumi.png",
        ["枫丹"] = "switch\\fengdan.png",
        ["纳塔"] = "switch\\nata.png",
        ["挪德卡莱"] = "switch\\nuodekalai.png",
        ["至冬"] = "switch\\zhidong.png",
        ["层岩巨渊"] = "switch\\cengyanjuyuan.png",
        ["渊下宫"] = "switch\\yuanxiagong.png",
        ["旧日之海"] = "switch\\jiurizhihai.png",
        ["远古圣山"] = "switch\\yuangushanshan.png",
        ["空之神殿"] = "switch\\kongzhishendian.png",
        ["霜月"] = "switch\\shuangyue.png",
        ["尘歌壶"] = "switch\\chengehu.png",
        ["千星奇域"] = "switch\\qianxingqiyu.png",
    };

    private readonly IReadOnlyDictionary<string, RecognitionObject> _byAreaName;
    private readonly IReadOnlyDictionary<string, RecognitionObject> _byAreaNameB;

    private SwitchAreaRegionAssets(string pluginDirectory, CaptureSize captureSize)
    {
        if (string.IsNullOrWhiteSpace(pluginDirectory))
        {
            throw new ArgumentException("程序目录不能为空", nameof(pluginDirectory));
        }

        int w = captureSize.Width;
        int h = captureSize.Height;
        Rect roi = new(w * 2 / 3, 0, w / 3, h);

        var dict = new Dictionary<string, RecognitionObject>(StringComparer.Ordinal);
        var dictB = new Dictionary<string, RecognitionObject>(StringComparer.Ordinal);
        foreach (var areaName in AllAreaNames)
        {
            if (AreaNameToTemplateFile.TryGetValue(areaName, out var primaryFile)
                && TryBuildFile(pluginDirectory, areaName, primaryFile, w, h, roi) is { } ro)
            {
                dict[areaName] = ro;
            }

            if (GetBFile(areaName) is { } bFile
                && TryBuildFile(pluginDirectory, areaName, bFile, w, h, roi) is { } roB)
            {
                dictB[areaName] = roB;
            }
        }

        _byAreaName = dict;
        _byAreaNameB = dictB;
    }

    private static string? GetBFile(string areaName)
    {
        if (!AreaNameToTemplateFile.TryGetValue(areaName, out var primaryFile))
        {
            return null;
        }

        int idx = primaryFile.LastIndexOf('\\');
        string fileName = idx >= 0 ? primaryFile[(idx + 1)..] : primaryFile;
        string baseName = fileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            ? fileName[..^4]
            : fileName;
        return $"switch\\{baseName}b.png";
    }

    private static RecognitionObject? TryBuildFile(string pluginDirectory, string areaName, string templateFile, int w, int h, Rect roi)
    {
        try
        {
            var mat = GeminiAssetLoader.LoadAssetImage(pluginDirectory, "QuickTeleport", templateFile, w, h);
            return new RecognitionObject
            {
                Name = areaName,
                RecognitionType = RecognitionTypes.TemplateMatch,
                TemplateImageMat = mat,
                RegionOfInterest = roi,
                Use3Channels = true,
                DrawOnWindow = false,
                Threshold = MatchThreshold
            }.InitTemplate();
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not NormalEndException)
        {
            return null;
        }
    }

    public static SwitchAreaRegionAssets Get(string pluginDirectory, int captureWidth, int captureHeight)
        => Cache.Get((pluginDirectory, new CaptureSize(captureWidth, captureHeight)));

    public Rect? MatchInAllCells(ImageRegion ra, string areaName)
        => (MatchTemplate(ra, _byAreaName, areaName) ?? MatchTemplate(ra, _byAreaNameB, areaName))?.Rect;

    public (Rect Rect, bool IsSelected)? MatchInAllCellsWithSelection(ImageRegion ra, string areaName)
    {
        var primary = MatchTemplate(ra, _byAreaName, areaName);
        var secondary = MatchTemplate(ra, _byAreaNameB, areaName);
        if (secondary is { } selected && (primary is null || selected.Score > primary.Value.Score))
        {
            return (selected.Rect, true);
        }

        return primary is { } unselected ? (unselected.Rect, false) : null;
    }

    private static (Rect Rect, double Score)? MatchTemplate(
        ImageRegion ra,
        IReadOnlyDictionary<string, RecognitionObject> templates,
        string areaName)
    {
        if (!templates.TryGetValue(areaName, out var templateRo))
        {
            return null;
        }

        using var hit = ra.Find(templateRo);
        double score = hit.MatchScore ?? 0d;
        if (hit.IsExist() && score >= templateRo.Threshold)
        {
            return (new Rect(hit.X, hit.Y, hit.Width, hit.Height), score);
        }

        return null;
    }
}
