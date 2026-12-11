using System;
using System.Collections.Generic;
//using System.Diagnostics;
using System.IO;
//using System.Linq;
using System.Text.Json;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Helpers;
using OpenCvSharp;
using System.Text.Json.Serialization;
using BetterGenshinImpact.Core.Recognition.OpenCv.TemplateMatch;

namespace BetterGenshinImpact.GameTask.Common.Map.Maps.Base;

using static MiniMapMatchConfig;
public class BaseMapLayerByTemplateMatch
{
    public string LayerGroupId { get; set; } = string.Empty;
    public string LayerId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public float Scale { get; set; } = 1;
    public int Floor { get; set; } = 0;
    public float Top { get; set; } = 0;
    public float Left { get; set; } = 0;
    public bool IsOverSize  { get; set; } = false;
    [JsonIgnore]
    public required FastSqDiffMatcher CoarseColorMatcher; // 小尺寸彩图
    [JsonIgnore]
    public Mat FineGrayMap = new Mat(); // 大尺寸灰度图
    
    public void LoadLayer(string layerDir)
    {
        SpeedTimer speedTimer = new($"加载 {LayerId} 地图图片");
        var colorMapFileName = LayerId + "_color" + ".webp";
        var colorMapPath = Path.Combine(layerDir, colorMapFileName);
        using var coarseColorMap = ReadLayerImage(colorMapPath, ImreadModes.Color);
        speedTimer.Record("精确匹配用彩图");
        var grayMapFileName = LayerId + "_gray" + (IsOverSize ? ".png" : ".webp");
        var grayMapPath = Path.Combine(layerDir, grayMapFileName);
        var fineGrayMap = ReadLayerImage(grayMapPath, ImreadModes.Grayscale);
        try
        {
            var matcher = new FastSqDiffMatcher(coarseColorMap, new Size(RoughSize, RoughSize));
            CoarseColorMatcher?.Dispose();
            FineGrayMap.Dispose();
            CoarseColorMatcher = matcher;
            FineGrayMap = fineGrayMap;
        }
        catch
        {
            fineGrayMap.Dispose();
            throw;
        }
        speedTimer.Record("粗匹配用灰度图");
        speedTimer.DebugPrint();
    }

    /// <summary>读取分层地图并关闭文件，图像由调用方接管。</summary>
    private static Mat ReadLayerImage(string path, ImreadModes mode)
    {
        using var stream = File.OpenRead(path);
        var image = Mat.FromStream(stream, mode);
        if (!image.Empty())
        {
            return image;
        }

        image.Dispose();
        throw new InvalidDataException($"分层地图 {path} 读取失败");
    }

    public static List<BaseMapLayerByTemplateMatch> LoadLayers(SceneBaseMapByTemplateMatch sceneBaseMap)
    {
        var layers = new List<BaseMapLayerByTemplateMatch>();
        var layerDir = Path.Combine(Global.Absolute(@"Assets\Map\"), sceneBaseMap.Type.ToString());
        if (!Directory.Exists(layerDir))
        {
            return layers;
        }
        // TemplateMatch 描述文件统一放在场景目录顶层；子目录可能包含 SIFT 等其他格式的 JSON 清单。
        var jsonFiles = Directory.GetFiles(layerDir, "*.json", SearchOption.TopDirectoryOnly);
        try
        {
            foreach (var jsonFile in jsonFiles)
            {
                var json = File.ReadAllText(jsonFile);
                var tempLayers = JsonSerializer.Deserialize<List<BaseMapLayerByTemplateMatch>>(json) ?? throw new Exception("Failed to deserialize JSON.");
                layers.AddRange(tempLayers);
            }
            foreach (var layer in layers)
            {
                layer.LoadLayer(layerDir);
            }
        }
        catch
        {
            foreach (var layer in layers)
            {
                layer.CoarseColorMatcher?.Dispose();
                layer.FineGrayMap.Dispose();
            }
            throw;
        }
        return layers;
    }
    
    public (Point2f, double) RoughMatch(Mat[] maskedMiniMaps, Mat maskF)
    {
        var (pos, val) = CoarseColorMatcher.Match(maskedMiniMaps, maskF);
        return (MapToWorld(pos, RoughZoom, RoughSize), val);
    }

    public (Point2f, double) RoughMatch(Mat[] maskedMiniMaps, Mat maskF, Point2f preLoc, int[]? channels = null)
    {
        var rect = GetLocalRoughRect(preLoc);
        if (rect.Width < RoughSize || rect.Height < RoughSize)
        {
            return (default, -1);
        }
        var (pos, val) = CoarseColorMatcher.Match(maskedMiniMaps, maskF, rect, channels);
        return (MapToWorld(rect.TopLeft + pos, RoughZoom, RoughSize), val);
    }
    
    // 精确匹配直接返回世界坐标
    public (Point2f, double) ExactMatch(Mat miniMap, Mat mask, Point2f preLoc, TemplateMatchModes mode = TemplateMatchModes.SqDiff)
    {
        var (worldPos, _, value) = ExactMatchWithLoc(miniMap, mask, preLoc, mode);
        return (worldPos, value);
    }

    /// <summary>返回原精匹配的世界坐标、底图整数峰左上角和 SqDiff 值。</summary>
    internal (Point2f WorldPos, Point IntOrigin, double Value) ExactMatchWithLoc(
        Mat miniMap, Mat mask, Point2f preLoc, TemplateMatchModes mode = TemplateMatchModes.SqDiff)
    {
        var rect = GetLocalFineRect(preLoc);
        if (rect.Width < ExactSize || rect.Height < ExactSize)
        {
            return (default, default, -1);
        }

        using var bigMap = new Mat(FineGrayMap, rect);
        var (pos, intLoc, val) = TemplateMatchHelper.MatchTemplateSubPixWithLoc(bigMap, miniMap, mode, mask);
        return (MapToWorld(rect.TopLeft + pos, ExactZoom, ExactSize), rect.TopLeft + intLoc, val);
    }

    /// <summary>从精匹配的真实整数峰读取补丁，核对掩膜内灰度结构。</summary>
    internal StructuralGateResult EvaluateExactStructuralGate(Mat miniMapExact, Mat maskExact, Point intOrigin)
    {
        using var patch = new Mat(FineGrayMap, new Rect(intOrigin, miniMapExact.Size()));
        return HighPassZnccMatcher.ComputeMaskedPearson(patch, miniMapExact, maskExact);
    }

    /// <summary>仅对锚点附近的粗图窗口转灰和高通，返回粗定位及同层峰差。</summary>
    internal (Point2f WorldPos, float Score, float IntraMargin) RoughMatchHighPassZncc(
        Mat tplRoughHp, Mat maskRoughF, Point2f anchorWorld)
    {
        var rect = GetLocalRoughRect(anchorWorld);
        if (rect.Width < RoughSize || rect.Height < RoughSize)
        {
            return default;
        }

        int pad = RoughHighPassKernelSize / 2;
        var padded = new Rect(rect.X - pad, rect.Y - pad, rect.Width + 2 * pad, rect.Height + 2 * pad)
            .Intersect(new Rect(0, 0, CoarseColorMatcher.Source[0].Width, CoarseColorMatcher.Source[0].Height));
        using var color = new Mat();
        ReadCoarseColor(padded, color);
        using var gray = new Mat();
        Cv2.CvtColor(color, gray, ColorConversionCodes.BGR2GRAY);
        using var highPass = HighPassZnccMatcher.ComputeHighPassFloat(gray, RoughHighPassKernelSize);
        SuppressCoarsePaddingSeams(gray, highPass, pad);
        using var source = new Mat(highPass, new Rect(rect.TopLeft - padded.TopLeft, rect.Size));
        var (pos, score, margin) = HighPassZnccMatcher.MatchMaskedZncc(source, tplRoughHp, maskRoughF, 2f, 6);
        return score > 0f ? (MapToWorld(rect.TopLeft + pos, RoughZoom, RoughSize), score, margin) : default;
    }

    /// <summary>在精图局部窗口中降采样匹配，恢复原始精图像素坐标后转成世界坐标。</summary>
    internal (Point2f WorldPos, float Score) ExactMatchHighPassZncc(
        Mat tplFine2Hp, Mat maskFine2F, Point2f roughWorldPos)
    {
        var rect = GetLocalFineRect(roughWorldPos);
        if (rect.Width < ExactSize || rect.Height < ExactSize)
        {
            return default;
        }

        const int step = FineHighPassDownsample;
        int pad = FineHighPassKernelSize / 2 * step;
        int left = Math.Min(pad, rect.X) / step * step;
        int top = Math.Min(pad, rect.Y) / step * step;
        // 两端沿用同一个 2×2 采样网格，边缘不足一格时舍弃该格。
        int width = (left + rect.Width + Math.Min(pad, FineGrayMap.Width - rect.Right)) / step;
        int height = (top + rect.Height + Math.Min(pad, FineGrayMap.Height - rect.Bottom)) / step;
        using var source = new Mat(FineGrayMap, new Rect(rect.X - left, rect.Y - top, width * step, height * step));
        using var gray = new Mat();
        Cv2.Resize(source, gray, new Size(width, height), interpolation: InterpolationFlags.Area);
        using var highPass = HighPassZnccMatcher.ComputeHighPassFloat(gray, FineHighPassKernelSize);
        using var search = new Mat(highPass, new Rect(left / step, top / step, rect.Width / step, rect.Height / step));
        var (pos, score, _) = HighPassZnccMatcher.MatchMaskedZncc(search, tplFine2Hp, maskFine2F, 2f, 6);

        // 底图与模板的 2×2 采样中心都偏移半像素，换算左上角时恰好抵消。
        var origin = rect.TopLeft + new Point2f(pos.X * step, pos.Y * step);
        return score > 0f ? (MapToWorld(origin, ExactZoom, ExactSize), score) : default;
    }

    /// <summary>比较粗图对齐补丁的掩膜内通道均值，去掉三个通道共享的亮度偏移。</summary>
    internal double GetRoughChromaDifference(Point2f worldPos, Mat mask, Scalar templateMean)
    {
        var center = WorldToMap(worldPos, RoughZoom);
        var rect = GetRect(center, 0, RoughSize);
        if (rect.X < 0 || rect.Y < 0 || rect.Right > CoarseColorMatcher.Source[0].Width ||
            rect.Bottom > CoarseColorMatcher.Source[0].Height)
        {
            return double.PositiveInfinity;
        }

        using var patch = new Mat();
        ReadCoarseColor(rect, patch);
        var mean = Cv2.Mean(patch, mask);
        double b = mean.Val0 - templateMean.Val0;
        double g = mean.Val1 - templateMean.Val1;
        double r = mean.Val2 - templateMean.Val2;
        double offset = (b + g + r) / 3;
        return Math.Sqrt(((b - offset) * (b - offset) + (g - offset) * (g - offset) + (r - offset) * (r - offset)) / 3);
    }

    /// <summary>从已经拆分的三通道粗图中读取局部 BGR 块。</summary>
    private void ReadCoarseColor(Rect rect, Mat color)
    {
        using var blue = new Mat(CoarseColorMatcher.Source[0], rect);
        using var green = new Mat(CoarseColorMatcher.Source[1], rect);
        using var red = new Mat(CoarseColorMatcher.Source[2], rect);
        Cv2.Merge([blue, green, red], color);
    }

    /// <summary>屏蔽贴着粗搜窗口边缘的大片纯色填充及其高通接缝。</summary>
    private static void SuppressCoarsePaddingSeams(Mat gray, Mat highPass, int pad)
    {
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        using var plateau = new Mat();
        Cv2.MorphologyEx(gray, plateau, MorphTypes.Gradient, kernel);
        Cv2.Compare(plateau, Scalar.All(0), plateau, CmpType.EQ);
        using var labels = new Mat();
        using var stats = new Mat();
        using var centroids = new Mat();
        int count = Cv2.ConnectedComponentsWithStats(plateau, labels, stats, centroids);
        using var fill = new Mat(gray.Size(), MatType.CV_8UC1, Scalar.All(0));
        using var component = new Mat();
        bool hasFill = false;
        for (int i = 1; i < count; i++)
        {
            // 连通域统计依次为左、上、宽、高和面积。
            int x = stats.At<int>(i, 0), y = stats.At<int>(i, 1);
            int width = stats.At<int>(i, 2), height = stats.At<int>(i, 3);
            if (width < 8 || height < 8 || stats.At<int>(i, 4) < 64 ||
                (x > 0 && y > 0 && x + width < gray.Width && y + height < gray.Height))
            {
                continue;
            }

            Cv2.Compare(labels, Scalar.All(i), component, CmpType.EQ);
            Cv2.BitwiseOr(fill, component, fill);
            hasFill = true;
        }

        if (hasFill)
        {
            // 连通域少一像素过渡带，扩展一圈再加高斯半核以覆盖整条假边。
            using var seamKernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(2 * pad + 3, 2 * pad + 3));
            Cv2.Dilate(fill, fill, seamKernel);
            highPass.SetTo(Scalar.All(0), fill);
        }
    }

    /// <summary>生成和原局部 SqDiff 使用的同一粗搜窗口。</summary>
    private Rect GetLocalRoughRect(Point2f worldPos)
    {
        return GetRect(WorldToMap(worldPos, RoughZoom), (int)(RoughSearchRadius * Scale), RoughSize)
            .Intersect(new Rect(0, 0, CoarseColorMatcher.Source[0].Width, CoarseColorMatcher.Source[0].Height));
    }

    /// <summary>生成精图的 300×300 局部搜索窗口，并裁到实际底图内。</summary>
    private Rect GetLocalFineRect(Point2f worldPos)
    {
        return GetRect(WorldToMap(worldPos, ExactZoom), ExactSearchRadius, ExactSize)
            .Intersect(new Rect(0, 0, FineGrayMap.Width, FineGrayMap.Height));
    }

    private static Rect GetRect(Point loc, int halfSide, int miniMapSize)
    {
        return new Rect(loc.X - halfSide - miniMapSize / 2, loc.Y - halfSide - miniMapSize / 2, halfSide * 2 + miniMapSize, halfSide * 2 + miniMapSize);
    }

    private Point WorldToMap(Point2f pos, float zoom)
    {
        return new Point((int)Math.Round((Left - pos.X) * Scale / zoom), (int)Math.Round((Top - pos.Y) * Scale / zoom));
    }
    private Point2f MapToWorld(Point2f pos, float zoom, int miniMapSize)
    {
        return new Point2f(Left - (pos.X + miniMapSize / 2.0f) * zoom / Scale ,  Top - (pos.Y + miniMapSize / 2.0f ) * zoom / Scale);
    }
}
