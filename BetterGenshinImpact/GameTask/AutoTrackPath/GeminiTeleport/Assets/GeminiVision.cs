using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.Core.Recognition.OpenCv;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Model.Area;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterGI.Plugin.GeminiTeleport;

/// <summary>
/// 主界面模板判定和复苏弹窗识别。
/// </summary>
internal static class GeminiVision
{
    private static readonly IReadOnlyList<string> ReviveKeywords =
    [
        "复苏",
        "復甦",
        "revival",
        "réanimation",
        "Rianima",
    ];

    public static bool HasPixels(ImageRegion region) => !region.SrcMat.IsDisposed && !region.SrcMat.Empty();

    public static bool HasPaimonMenuFast(ImageRegion captureRa) =>
        HasPixels(captureRa) && FindTemplateWithinFrame(captureRa, ElementRecognition.Get("PaimonMenu", captureRa));

    private static bool FindTemplateWithinFrame(ImageRegion region, RecognitionObject ro)
    {
        var roi = ro.RegionOfInterest;
        if (roi != default)
        {
            var clipped = roi.ClampTo(region.Width, region.Height);
            if (clipped.Width <= 0 || clipped.Height <= 0)
            {
                return false;
            }

            if (clipped != roi)
            {
                // Clone 按值复制 ROI，保留宿主缓存的模板引用。
                ro = ro.Clone();
                ro.RegionOfInterest = clipped;
            }
        }

        using var match = region.Find(ro);
        return match.IsExist();
    }

    private static bool HasConfirmPromptTemplate(ImageRegion region) =>
        FindTemplateWithinFrame(region, RecognitionAssets.Get("AutoFight", "Confirm", region));

    public static bool IsInRevivePrompt(ImageRegion region)
    {
        if (HasPixels(region) && HasConfirmPromptTemplate(region))
        {
            var list = region.FindMulti(new RecognitionObject
            {
                RecognitionType = RecognitionTypes.Ocr,
                RegionOfInterest = new Rect(0, 0, region.Width, region.Height / 2)
            });

            if (list.Any(r => ReviveKeywords.Any(k => r.Text.Contains(k, StringComparison.OrdinalIgnoreCase))))
            {
                return true;
            }
        }

        return false;
    }
}
