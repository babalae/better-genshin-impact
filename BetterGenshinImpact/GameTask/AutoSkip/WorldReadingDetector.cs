using System;
using Microsoft.Extensions.Logging;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.Model.Area;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.AutoSkip;

/// 仅在刚离开大世界且连续识别到阅读版式时关闭一次。
internal sealed class WorldReadingDetector
{
    /// 下一次允许采样的时间。
    private long _nextSample;
    /// 大世界证据过期后必须重新观察到派蒙图标。
    private long _armedUntil;
    /// 上一次命中阅读页的时间。
    private long _firstMatch;

    /// 切换场景或停止触发器时丢弃旧证据。
    internal void Reset() => _nextSample = _armedUntil = _firstMatch = 0;

    /// 限制采样频率，避免每帧检查主界面。
    internal bool ShouldClose(ImageRegion region, long now)
    {
        if (now < _nextSample) return false;
        _nextSample = now + 200;
        if (Bv.IsInMainUi(region))
        {
            ObserveMain(now, Bv.IsInDomain(region));
            return false;
        }

        var matched = now < _armedUntil && Matches(region.CacheGreyMat);
        if (matched && _firstMatch == 0)
            App.GetLogger<WorldReadingDetector>().LogDebug("[大世界阅读] 已命中第一帧，等待复核");
        return Confirm(now, matched);
    }

    /// 只有在非秘境主界面才能开启识别时间窗。
    internal void ObserveMain(long now, bool inDomain)
    {
        _armedUntil = inDomain ? 0 : now + 2000;
        _firstMatch = 0;
    }

    /// 两次命中必须相邻，避免暂停后使用过期画面。
    internal bool Confirm(long now, bool matched)
    {
        matched &= now < _armedUntil;
        if (matched && _firstMatch != 0 && now - _firstMatch <= 500)
        {
            Reset();
            return true;
        }

        _firstMatch = matched ? now : 0;
        return false;
    }

    /// 按 16:9 归一化，检查纸张图标、标题、上下分隔线和左对齐正文。
    internal static bool Matches(Mat gray)
    {
        if (gray.Empty() || Math.Abs(gray.Width * 9 - gray.Height * 16) > 32) return false;
        using var page = new Mat();
        Cv2.Resize(gray, page, new Size(960, 540), 0, 0, InterpolationFlags.Area);
        return HasReadingIcon(page)
            && Mean(page, 405, 16, 150, 20) > 23
            && Mean(page, 246, 61, 80, 16) > 20
            && HasDivider(page, 48) && HasDivider(page, 525);
    }

    /// 两条边必须同时相对背景突出，允许一到两个像素的采样偏差。
    private static bool HasReadingIcon(Mat page)
    {
        if (Mean(page, 40, 15, 17, 20) is < 25 or > 130) return false;
        var background = Math.Max(Mean(page, 34, 19, 3, 13), Mean(page, 60, 19, 3, 13));
        for (var x = 38; x <= 42; x++)
        {
            if (Mean(page, x, 19, 2, 13) < background + 48
                || Mean(page, x + 15, 19, 2, 13) < background + 48) continue;
            for (var y = 14; y <= 17; y++)
            {
                if (Mean(page, x + 2, y, 12, 3) > background + 34
                    && Mean(page, x + 2, y + 17, 12, 3) > background + 34) return true;
            }
        }
        return false;
    }

    /// 检查左右两半的细线，相对局部背景判断亮度。
    private static bool HasDivider(Mat page, int center)
    {
        for (int y = center - 2; y <= center + 2; y++)
        {
            if (HasContrast(page, 260, y) && HasContrast(page, 510, y)) return true;
        }
        return false;
    }

    /// 分隔线应同时比上下背景亮。
    private static bool HasContrast(Mat page, int x, int y)
    {
        var line = Mean(page, x, y, 190, 1);
        return line > Mean(page, x, y - 3, 190, 1) + 10
            && line > Mean(page, x, y + 3, 190, 1) + 10;
    }

    /// 仅创建区域视图，不复制像素。
    private static double Mean(Mat page, int x, int y, int width, int height)
    {
        using var roi = new Mat(page, new Rect(x, y, width, height));
        return Cv2.Mean(roi).Val0;
    }
}
