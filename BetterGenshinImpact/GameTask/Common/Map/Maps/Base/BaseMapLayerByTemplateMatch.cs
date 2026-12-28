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
using BetterGenshinImpact.GameTask.Common.BgiVision;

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
    public Mat FineGrayMap = new Mat(); // 大尺寸灰度图（1.0x 模式）

    /// <summary>
    /// 0.5x 优化模式下压缩后的 256×256 稀疏 LZ4 灰度瓦片地图。
    /// </summary>
    [JsonIgnore]
    public SparseTileGrayMap? SparseFineGrayMap;

    /// <summary>
    /// 当前层是否使用 0.5x 稀疏瓦片精匹配底图。
    /// </summary>
    [JsonIgnore]
    public bool UseHalfResFineMap => SparseFineGrayMap != null;

    /// <summary>
    /// 加载当前图层素材。启用 <paramref name="useHalfRes"/> 时将精匹配灰度底图缩放至 0.5x 并压缩为稀疏 LZ4 瓦片存储。
    /// </summary>
    public void LoadLayer(string layerDir, bool useHalfRes = false)
    {
        SpeedTimer speedTimer = new($"加载 {LayerId} 地图图片");
        var colorMapFileName = LayerId + "_color" + ".webp";
        var colorMapPath = Path.Combine(layerDir, colorMapFileName);
        var coarseColorMap = Bv.ImRead(colorMapPath)?? throw new Exception($"彩色分层地图 {LayerId} 读取失败");
        speedTimer.Record("精确匹配用彩图");
        CoarseColorMatcher = new FastSqDiffMatcher(coarseColorMap, new Size(52, 52));
        var grayMapFileName = LayerId + "_gray" + (IsOverSize ? ".png" : ".webp");
        var grayMapPath = Path.Combine(layerDir, grayMapFileName);
        if (useHalfRes)
        {
            using var grayMap = Bv.ImRead(grayMapPath, ImreadModes.Grayscale) ?? throw new Exception($"灰度分层地图 {LayerId} 读取失败");
            int halfW = Math.Max(1, grayMap.Cols / 2);
            int halfH = Math.Max(1, grayMap.Rows / 2);
            using var halfGray = new Mat();
            Cv2.Resize(grayMap, halfGray, new Size(halfW, halfH), interpolation: InterpolationFlags.Area);
            SparseFineGrayMap = SparseTileGrayMap.FromGrayMat(halfGray, 0);
            FineGrayMap.Dispose();
            FineGrayMap = new Mat();
        }
        else
        {
            SparseFineGrayMap = null;
            FineGrayMap = Bv.ImRead(grayMapPath, ImreadModes.Grayscale)?? throw new Exception($"灰度分层地图 {LayerId} 读取失败");
        }
        speedTimer.Record("粗匹配用灰度图");
        speedTimer.DebugPrint();
    }

    public static List<BaseMapLayerByTemplateMatch> LoadLayers(SceneBaseMapByTemplateMatch sceneBaseMap, bool useHalfRes = false)
    {
        var layers = new List<BaseMapLayerByTemplateMatch>();
        var layerDir = Path.Combine(Global.Absolute(@"Assets\Map\"), sceneBaseMap.Type.ToString());
        if (!Directory.Exists(layerDir))
        {
            return layers;
        }
        // TemplateMatch 描述文件统一放在场景目录顶层；子目录可能包含 SIFT 等其他格式的 JSON 清单。
        var jsonFiles = Directory.GetFiles(layerDir, "*.json", SearchOption.TopDirectoryOnly);
        foreach (var jsonFile in jsonFiles)
        {
            var json = File.ReadAllText(jsonFile);
            var tempLayers = JsonSerializer.Deserialize<List<BaseMapLayerByTemplateMatch>>(json) ?? throw new Exception("Failed to deserialize JSON.");
            layers.AddRange(tempLayers);
        }
        foreach (var layer in layers)
        {
            layer.LoadLayer(layerDir, useHalfRes);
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
        var roughPos = WorldToMap(preLoc, RoughZoom);
        var rect = GetRect(roughPos, (int)(RoughSearchRadius * Scale), RoughSize).Intersect(new Rect(0, 0, CoarseColorMatcher.Source[0].Width, CoarseColorMatcher.Source[0].Height));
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
        var exactPos = WorldToMap(preLoc, ExactZoom);
        var rect = GetRect(exactPos, ExactSearchRadius, ExactSize).Intersect(new Rect(0, 0, FineGrayMap.Width, FineGrayMap.Height));
        if (rect.Width < ExactSize || rect.Height < ExactSize)
        {
            return (default, -1);
        }
        var bigMap = FineGrayMap[rect];
        var (pos, val) = TemplateMatchHelper.MatchTemplateSubPix(bigMap, miniMap, mode, mask);
        return (MapToWorld( rect.TopLeft + pos, ExactZoom, ExactSize), val);
    }

    /// <summary>
    /// 使用 0.5x 稀疏 LZ4 瓦片底图执行精确匹配（需调用方对 <paramref name="tileCache"/> 做线程同步）。
    /// </summary>
    public (Point2f, double) ExactMatchHalfRes(
        Mat miniMap,
        Mat mask,
        Point2f preLoc,
        SparseTileGrayMap.TileCache tileCache,
        object tileCacheLock,
        int searchRadius = HalfExactSearchRadius,
        TemplateMatchModes mode = TemplateMatchModes.SqDiff)
    {
        var sparse = SparseFineGrayMap ?? throw new InvalidOperationException($"图层 {LayerId} 未加载 0.5x 稀疏瓦片底图");
        var exactPos = WorldToMap(preLoc, HalfExactZoom);
        var rect = GetRect(exactPos, searchRadius, HalfExactSize).Intersect(new Rect(0, 0, sparse.Width, sparse.Height));
        if (rect.Width < HalfExactSize || rect.Height < HalfExactSize)
        {
            return (default, -1);
        }

        using var roiMat = new Mat();
        lock (tileCacheLock)
        {
            sparse.ExtractRoiInto(this, rect, roiMat, tileCache);
        }

        var (pos, val) = TemplateMatchHelper.MatchTemplateSubPix(roiMat, miniMap, mode, mask);
        return (MapToWorld(rect.TopLeft + pos, HalfExactZoom, HalfExactSize), val);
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
