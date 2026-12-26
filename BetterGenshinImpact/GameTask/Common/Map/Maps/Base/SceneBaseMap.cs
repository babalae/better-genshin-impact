using System;
using System.Collections.Generic;
using System.IO;
using BetterGenshinImpact.Core.Recognition.OpenCv;
using BetterGenshinImpact.Core.Recognition.OpenCv.FeatureMatch;
using BetterGenshinImpact.GameTask.Common.Map.MiniMap;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using Application = System.Windows.Application;

namespace BetterGenshinImpact.GameTask.Common.Map.Maps.Base;

/// <summary>
/// 独立地图
/// </summary>
public abstract class SceneBaseMap : ISceneMap
{
    public MapTypes Type { get; set; }

    /// <summary>
    /// 地图大小
    /// 当前只用于切割特征点
    /// </summary>
    public Size MapSize { get; set; }

    /// <summary>
    /// 地图原点位置 (在图像坐标系中)
    /// </summary>
    public Point2f MapOriginInImageCoordinate { get; set; }

    /// <summary>
    /// 特征地图图像的块大小
    /// 2048 或者 1024
    /// </summary>
    public Point2f MapImageBlockWidth { get; set; }

    /// <summary>
    /// 特征点拆分行数
    /// </summary>
    public readonly int SplitRow;

    /// <summary>
    /// 特征点拆分列数
    /// </summary>
    public readonly int SplitCol;

    /// <summary>
    /// 特征地图图像的块大小 / 1024 的值，用于坐标系转换
    /// </summary>
    private readonly float _mapImageBlockWidthScale = 0;

    /// <summary>每游戏单位对应的底图像素数</summary>
    internal float MapImageScale => _mapImageBlockWidthScale;

    /// <summary>分组分层列表，首次使用时读取清单</summary>
    private readonly Lazy<IReadOnlyList<BaseMapLayer>> _groupLayers;

    /// <summary>小地图 SIFT 定位器</summary>
    private readonly MiniMapSiftLocator _miniMapSiftLocator;

    /// <summary>
    /// 分组分层列表，没有分层的地图为空。与整图层 <see cref="Layers"/> 分开，只用于小地图匹配，特征按需加载
    /// </summary>
    internal IReadOnlyList<BaseMapLayer> GroupLayers => _groupLayers.Value;

    /// <summary>地图加载和定位日志。纯图像匹配可以脱离 WPF 运行，此时为 null，不要为日志启动应用宿主</summary>
    internal static ILogger? Logger => Application.Current is App ? TaskControl.Logger : null;

    // ReSharper disable once ConvertToPrimaryConstructor
    protected SceneBaseMap(MapTypes type, Size mapSize, Point2f mapOriginInImageCoordinate, int mapImageBlockWidth, int splitRow, int splitCol)
    {
        Type = type;
        MapSize = mapSize;
        MapOriginInImageCoordinate = mapOriginInImageCoordinate;
        _mapImageBlockWidthScale = mapImageBlockWidth / 1024f;
        SplitRow = splitRow;
        SplitCol = splitCol;
        _groupLayers = new Lazy<IReadOnlyList<BaseMapLayer>>(() => BaseMapLayer.LoadGroupLayers(this));
        _miniMapSiftLocator = new MiniMapSiftLocator(this);
    }

    /// <summary>
    /// 分层地图特征列表
    /// 0 是主地图
    /// </summary>
    private List<BaseMapLayer> _layers = [];
    private readonly object _layersLock = new();

    public List<BaseMapLayer> Layers
    {
        get
        {
            if (_layers.Count == 0)
            {
                lock (_layersLock)
                {
                    if (_layers.Count == 0)
                    {
                        // 只有提瓦特主世界的特征较大、加载耗时明显，其他地图很快，不输出加载提示
                        var logger = Type == MapTypes.Teyvat ? Logger : null;
                        logger?.LogInformation("[SIFT]地图特征点加载中，预计耗时2秒，请等待...");
                        _layers = BaseMapLayer.LoadLayers(this);
                        logger?.LogInformation("地图特征点加载完成！");
                    }
                }
            }
            return _layers;
        }
        set => _layers = value ?? [];
    }

    protected BaseMapLayer MainLayer => Layers[0];

    public readonly Feature2D SiftMatcher = Feature2DFactory.Get(Feature2DType.SIFT);

    protected void ExtractAndSaveFeature(string basePath)
    {
        var fileName = Path.GetFileNameWithoutExtension(basePath);
        var folder = Path.GetDirectoryName(basePath)!;

        string trainKeyPointsPath = Path.Combine(folder, $"{fileName}_SIFT.kp.bin");
        string trainDescriptorsPath = Path.Combine(folder, $"{fileName}_SIFT.mat.png");

        if (File.Exists(trainKeyPointsPath) && File.Exists(trainDescriptorsPath))
        {
            return;
        }

        SiftMatcher.SaveFeatures(basePath, trainKeyPointsPath, trainDescriptorsPath);
    }

    public virtual void WarmUp()
    {
        Console.WriteLine("提前加载地图，层数：" + Layers.Count);
    }

    public virtual Point2f GetBigMapPosition(Mat greyBigMapMat, double? bigMapErrorLimit = null)
    {
        return SiftMatcher.Match(MainLayer.TrainKeyPoints, MainLayer.TrainDescriptors, greyBigMapMat, bigMapErrorLimit: bigMapErrorLimit);
    }

    public virtual Point2f GetBigMapPosition(Mat greyBigMapMat, Point2f expectedCenter, double? bigMapErrorLimit = null)
    {
        var layer = MainLayer;
        if (!IsValidPoint(expectedCenter) || layer.SplitBlocks.Length == 0 || layer.SplitBlocks[0].Length == 0)
        {
            return GetBigMapPosition(greyBigMapMat, bigMapErrorLimit);
        }

        var searchRect = BuildLocalSearchRect(expectedCenter, greyBigMapMat.Size(), MapSize);
        var result = SiftMatcher.KnnMatchLocal(
            layer.SplitBlocks,
            layer.TrainDescriptors,
            MapSize,
            searchRect,
            greyBigMapMat,
            bigMapErrorLimit: bigMapErrorLimit);
        return result == default ? GetBigMapPosition(greyBigMapMat, bigMapErrorLimit) : result;
    }

    public virtual Rect GetBigMapRect(Mat greyBigMapMat, double? bigMapErrorLimit = null)
    {
        return SiftMatcher.KnnMatchRect(MainLayer.TrainKeyPoints, MainLayer.TrainDescriptors, greyBigMapMat, bigMapErrorLimit: bigMapErrorLimit);
    }

    private static bool IsValidPoint(Point2f point)
    {
        return float.IsFinite(point.X) && float.IsFinite(point.Y) &&
               (Math.Abs(point.X) > float.Epsilon || Math.Abs(point.Y) > float.Epsilon);
    }

    protected static Rect BuildLocalSearchRect(Point2f center, Size querySize, Size trainImageSize)
    {
        var width = Math.Min(trainImageSize.Width, Math.Max(querySize.Width * 2.0, trainImageSize.Width / 4.0));
        var height = Math.Min(trainImageSize.Height, Math.Max(querySize.Height * 2.0, trainImageSize.Height / 4.0));
        var rectWidth = (int)Math.Round(width);
        var rectHeight = (int)Math.Round(height);
        var x = Math.Clamp((int)Math.Round(center.X - rectWidth / 2.0), 0, Math.Max(0, trainImageSize.Width - rectWidth));
        var y = Math.Clamp((int)Math.Round(center.Y - rectHeight / 2.0), 0, Math.Max(0, trainImageSize.Height - rectHeight));
        return new Rect(x, y, rectWidth, rectHeight);
    }

    public virtual Point2f GetMiniMapPosition(Mat greyMiniMapMat)
    {
        return _miniMapSiftLocator.LocateGlobal(greyMiniMapMat, true)?.ImagePosition ?? default;
    }

    public virtual Point2f GetMiniMapPosition(Mat greyMiniMapMat, float prevX, float prevY)
    {
        return LocateMiniMap(greyMiniMapMat, new MiniMapMatchResult(new Point2f(prevX, prevY), null))?.ImagePosition ?? default;
    }

    /// <summary>SIFT 定位小地图，返回坐标、层比例和命中的层，失败返回 null。有上一个点位时只在附近匹配</summary>
    /// <param name="miniMap">小地图外接正方形，彩色图才能使用区域分类</param>
    /// <param name="previous">上一次成功的结果，没有时为 null</param>
    /// <param name="allowFullSearch">没有上一个点位且分类的分区全部失败时，是否全图匹配</param>
    internal MiniMapMatchResult? LocateMiniMap(Mat miniMap, MiniMapMatchResult? previous, bool allowFullSearch = true)
    {
        return previous == null || (previous.ImagePosition.X <= 0 && previous.ImagePosition.Y <= 0)
            ? _miniMapSiftLocator.LocateGlobal(miniMap, allowFullSearch)
            : _miniMapSiftLocator.LocateNearby(miniMap, previous);
    }

    #region 坐标系转换

    public Point2f? ConvertImageCoordinatesToGenshinMapCoordinates(Point2f imageCoordinates)
    {
        if (imageCoordinates.X == 0 && imageCoordinates.Y == 0)
        {
            return null;
        }
        // 原神坐标系是 1024 级别的，当图像坐标系不是 1024 级别的时候要做转换
        return new Point2f((MapOriginInImageCoordinate.X - imageCoordinates.X) / _mapImageBlockWidthScale,
            (MapOriginInImageCoordinate.Y - imageCoordinates.Y) / _mapImageBlockWidthScale);
    }

    public Rect? ConvertImageCoordinatesToGenshinMapCoordinates(Rect rect)
    {
        if (rect.X == 0 && rect.Y == 0 && rect.Width == 0 && rect.Height == 0)
        {
            return null;
        }
        var center = rect.GetCenterPoint();
        var nullablePoint = ConvertImageCoordinatesToGenshinMapCoordinates(new Point2f(center.X, center.Y));
        if (nullablePoint is Point2f p)
        {
            return new Rect((int)(p.X - rect.Width / 2f / _mapImageBlockWidthScale), (int)(p.Y - rect.Height / 2f / _mapImageBlockWidthScale),
                (int)(rect.Width / _mapImageBlockWidthScale), (int)(rect.Height / _mapImageBlockWidthScale));
        }
        return null;
    }

    public Point2f ConvertGenshinMapCoordinatesToImageCoordinates(Point2f? genshinMapCoordinates)
    {
        if (genshinMapCoordinates is Point2f p)
        {
            return new Point2f(MapOriginInImageCoordinate.X - p.X * _mapImageBlockWidthScale,
           MapOriginInImageCoordinate.Y - p.Y * _mapImageBlockWidthScale);
        }
        return default;
    }

    public Rect ConvertGenshinMapCoordinatesToImageCoordinates(Rect? genshinMapRect)
    {
        if (genshinMapRect is Rect rect)
        {
            var (x, y) = ConvertGenshinMapCoordinatesToImageCoordinates(rect.GetCenterPoint());
            return new Rect((int)Math.Round(x - rect.Width / 2f * _mapImageBlockWidthScale),
             (int)Math.Round(y - rect.Height / 2f * _mapImageBlockWidthScale),
             (int)Math.Round(rect.Width * _mapImageBlockWidthScale),
             (int)Math.Round(rect.Height * _mapImageBlockWidthScale));
        }
        return default;
    }

    #endregion
}
