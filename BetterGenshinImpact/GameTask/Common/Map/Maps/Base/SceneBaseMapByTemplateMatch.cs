using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using BetterGenshinImpact.Core.Recognition.OpenCv.FeatureMatch;
using BetterGenshinImpact.Core.Recognition.OpenCv.TemplateMatch;
using OpenCvSharp;
using BetterGenshinImpact.GameTask.Common.Map.MiniMap;
using BetterGenshinImpact.Helpers;
using Microsoft.Extensions.Logging;
using Application = System.Windows.Application;

namespace BetterGenshinImpact.GameTask.Common.Map.Maps.Base;

using static MiniMapMatchConfig;

public abstract class SceneBaseMapByTemplateMatch : SceneBaseMap
{
    private readonly MiniMapPreprocessor _miniMapPreprocessor = new();
    private readonly SparseTileGrayMap.TileCache _tileCache = new();
    private readonly object _tileCacheLock = new();
    private bool _useHalfRes;
    
    private List<BaseMapLayerByTemplateMatch> _layers = [];
    private readonly object _layersLock = new();
    public new List<BaseMapLayerByTemplateMatch> Layers
    {
        get
        {
            if (_layers.Count == 0)
            {
                lock (_layersLock)
                {
                    if (_layers.Count == 0)
                    {
                        // 纯图像匹配可以脱离 WPF 运行，加载素材时不要为日志启动应用宿主。
                        // 只有提瓦特主世界加载耗时明显，其他地图不输出加载提示。
                        var logger = Type == MapTypes.Teyvat && Application.Current is App ? TaskControl.Logger : null;
                        _useHalfRes = SiftOptimizationHelper.IsHalfResTemplateMatchEnabled();
                        logger?.LogInformation("[TemplateMatch]提瓦特大陆地图模板加载中（0.5x稀疏瓦片={UseHalfRes}），可能耗时较久，请耐心等待...", _useHalfRes);
                        Layers = BaseMapLayerByTemplateMatch.LoadLayers(this, _useHalfRes);
                        logger?.LogInformation("地图特征点加载完成！");
                    }
                }
            }
            return _layers;
        }
        set => _layers = value ?? [];
    }
    
    public MatchResult PrevSuccessResult;
    
    public struct MatchResult
    {
        public BaseMapLayerByTemplateMatch? Layer = null; // 地图信息
        public Point2f MapPos = new Point2f(0, 0);        // 匹配位置
        public double Confidence = 0;

        public readonly bool IsSuccess(int rank)
        {
            var index = Math.Clamp(rank, 0, ConfidenceThresholds.Length - 1);
            return Confidence <= 1 && Confidence >= ConfidenceThresholds[index];
        }
        public MatchResult() {}
    }
    
    protected SceneBaseMapByTemplateMatch(
        MapTypes type, 
        Size mapSize, 
        Point2f mapOriginInImageCoordinate, 
        int mapImageBlockWidth, 
        int splitRow, 
        int splitCol)
        : base(type, mapSize, mapOriginInImageCoordinate, mapImageBlockWidth, splitRow, splitCol)
    {
    }
    
    public override void WarmUp()
    {
        Console.WriteLine("提前加载地图，层数：" + Layers.Count);
    }
    
    public override Point2f GetMiniMapPosition(Mat colorMiniMapMat)
    {
        return GetMiniMapPosition(colorMiniMapMat, out _);
    }

    /// <summary>全图匹配，同时返回命中的层。</summary>
    private Point2f GetMiniMapPosition(Mat colorMiniMapMat, out BaseMapLayerByTemplateMatch? layer)
    {
        var result = new MatchResult();
        var (miniMap, mask) = _miniMapPreprocessor.GetMiniMapAndMask(colorMiniMapMat);
        using (miniMap)
        using (mask)
        {
            GlobalMatch(miniMap, mask, ref result);
            return UpdateResult(result, 2, out layer);
        }
    }

    /// <summary>
    /// 小地图局部匹配，失败不进行全局匹配，若需要全局请用全局匹配
    /// </summary>
    /// <param name="colorMiniMapMat"></param>
    /// <param name="prevX"></param>
    /// <param name="prevY"></param>
    /// <returns></returns>
    public override Point2f GetMiniMapPosition(Mat colorMiniMapMat, float prevX, float prevY)
    {
        return GetMiniMapPosition(colorMiniMapMat, prevX, prevY, 2);
    }

    public Point2f GetMiniMapPosition(Mat colorMiniMapMat, float prevX, float prevY, int rank)
    {
        return GetMiniMapPosition(colorMiniMapMat, prevX, prevY, rank, out _);
    }

    /// <summary>返回同一次小地图匹配的坐标和命中的层，失败时层为 null。</summary>
    internal Point2f GetMiniMapPosition(Mat colorMiniMapMat, float prevX, float prevY, int rank, out BaseMapLayerByTemplateMatch? layer)
    {
        if (prevX <= 0 || prevY <= 0)
        {
            return GetMiniMapPosition(colorMiniMapMat, out layer);
        }
        var curResult = new MatchResult();
        var (miniMap, mask) = _miniMapPreprocessor.GetMiniMapAndMask(colorMiniMapMat);
        using (miniMap)
        using (mask)
        {
            LocalMatch(miniMap, mask, ConvertImageCoordinatesToGenshinMapCoordinates(new Point2f(prevX, prevY))!.Value, ref curResult);
            return UpdateResult(curResult, rank, out layer);
        }
    }
    
    private Point2f UpdateResult(in MatchResult result, int rank, out BaseMapLayerByTemplateMatch? layer)
    {
        if (!result.IsSuccess(rank))
        {
            layer = null;
            return default;
        }

        // 坐标和层都取自本次匹配，避免回读可变的上一次成功状态。
        PrevSuccessResult = result;
        layer = result.Layer;
        return ConvertGenshinMapCoordinatesToImageCoordinates(result.MapPos);
    }
    
    [Conditional("DEBUG")]
    private static void LogMatchResult(string stage, in MatchResult result)
    {
        Debug.WriteLine($"{stage}: 坐标 ({result.MapPos.X:F4}, {result.MapPos.Y:F4}), 置信度 {result.Confidence:F4}");
    }

    #region 模板匹配
    
    public void GlobalMatch(Mat miniMap, Mat mask, ref MatchResult result)
    {
        SpeedTimer speedTimer = new SpeedTimer("全局匹配");
        _ = Layers;
        using var context = new MatchContext(miniMap, mask, _useHalfRes);
        RoughMatchGlobal(context, ref result);
        speedTimer.Record("全局粗匹配"); 
        ExactMatch(context, ref result);
        speedTimer.Record("精确匹配");
        speedTimer.DebugPrint();
    }

    // 局部匹配：在上一次匹配位置附近进行搜索
    public void LocalMatch(Mat miniMap, Mat mask, Point2f pos, ref MatchResult result)
    {
        SpeedTimer speedTimer = new SpeedTimer("局部匹配");
        _ = Layers;
        using var context = new MatchContext(miniMap, mask, _useHalfRes);
        RoughMatchLocal(context, pos, ref result);
        speedTimer.Record("局部粗匹配");
        ExactMatch(context, ref result, isTracking: result.Layer != null && result.Layer == PrevSuccessResult.Layer);
        speedTimer.Record("精确匹配");
        speedTimer.DebugPrint();
    }
    
    public void RoughMatchGlobal(MatchContext context, ref MatchResult result)
    {
        foreach (var layer in Layers)
        {
            var (tempPos, tempVal) = layer.RoughMatch(context.MaskedMiniMapRoughs, context.MaskRoughF);
            if (!context.NormalizerRough.Update(tempVal + context.TplSumSq)) continue;
            result.Layer = layer;
            result.MapPos = tempPos;
        }
        result.Confidence = context.NormalizerRough.Confidence();
        LogMatchResult("全局粗匹配", result);
    }
    
    public void RoughMatchLocal(MatchContext context, Point2f pos, ref MatchResult result)
    {
        result.MapPos = pos;
        if (PrevSuccessResult.MapPos.Equals(pos))
        {
            result.Layer = PrevSuccessResult.Layer;
        }
        if (result.Layer != null)
        {
            var (tempPos, tempVal) = result.Layer.RoughMatch(context.MaskedMiniMapRoughs, context.MaskRoughF, pos);
            if (tempPos != default && context.NormalizerRough.Update(tempVal + context.TplSumSq))
            {
                result.MapPos = tempPos;
                result.Confidence = context.NormalizerRough.Confidence();
            }
        }

        if (result.IsSuccess(0))
        {
            LogMatchResult("局部粗匹配", result);
            return;
        }
        
        var flag = false;
        foreach (var layer in (result.Layer == null)? Layers : Layers.Where(layer => layer != PrevSuccessResult.Layer))
        {
            var (tempPos, tempVal) = layer.RoughMatch(context.MaskedMiniMapRoughs, context.MaskRoughF, pos);
            if (tempPos == default || !context.NormalizerRough.Update(tempVal + context.TplSumSq)) continue;
            result.Layer = layer;
            result.MapPos = tempPos;
            flag = true;
        }
        if (flag) result.Confidence = context.NormalizerRough.Confidence();
        LogMatchResult("局部粗匹配", result);
        //if (CurResult.IsSuccess) return;
        //RoughMatchLocalChan(context, pos);
        //if (CurResult.IsSuccess) return;
        //RoughMatchGlobal(context);
    }

    /// <summary>
    /// 指定通道匹配，用于边缘位置匹配，暂时不用，等后续优化
    /// </summary>
    /// <param name="context"></param>
    /// <param name="pos"></param>
    /// <param name="result"></param>
    public void RoughMatchLocalChan(MatchContext context, Point2f pos, ref MatchResult result)
    {
        result = default;
        var flag = false;
        foreach (var layer in Layers)
        {
            var (tempPos, tempVal) = layer.RoughMatch(context.MaskedMiniMapRoughs, context.MaskRoughF, pos, context.Channels);
            if (!context.NormalizerRoughChan.Update(tempVal + context.TplSumSqChan)) continue;
            result.Layer = layer;
            result.MapPos = tempPos;
            flag = true;
        }
        if (flag) result.Confidence = context.NormalizerRough.Confidence();
    }
    
    public void ExactMatch(MatchContext context, ref MatchResult result, bool isTracking = false)
    {
        if (result.Layer == null || !result.IsSuccess(2)) return;

        Point2f tempPos;
        double tempVal;
        if (result.Layer.UseHalfResFineMap)
        {
            if (isTracking)
            {
                // 追踪态先尝试更紧的 0.5x 半径（5px），置信度不足时回退至常规 10px 半径
                (tempPos, tempVal) = result.Layer.ExactMatchHalfRes(
                    context.MiniMapExact, context.MaskExact, result.MapPos,
                    _tileCache, _tileCacheLock, HalfExactTrackRadius);
                if (tempPos != default && context.NormalizerExact.Update(tempVal))
                {
                    var trackConf = context.NormalizerExact.Confidence();
                    if (trackConf >= ConfidenceThresholds[0] && trackConf <= 1)
                    {
                        result.MapPos = tempPos;
                        result.Confidence = trackConf;
                        LogMatchResult("精确匹配(0.5x追踪)", result);
                        return;
                    }
                }
            }

            (tempPos, tempVal) = result.Layer.ExactMatchHalfRes(
                context.MiniMapExact, context.MaskExact, result.MapPos,
                _tileCache, _tileCacheLock, HalfExactSearchRadius);
        }
        else
        {
            (tempPos, tempVal) = result.Layer.ExactMatch(context.MiniMapExact, context.MaskExact, result.MapPos);
        }

        if (tempPos != default && context.NormalizerExact.Update(tempVal))
        {
            result.MapPos = tempPos;
            result.Confidence = context.NormalizerExact.Confidence();
        }
        else
        {
            result.Confidence = 0;
        }
        LogMatchResult("精确匹配", result);
    }
    #endregion
    
}
