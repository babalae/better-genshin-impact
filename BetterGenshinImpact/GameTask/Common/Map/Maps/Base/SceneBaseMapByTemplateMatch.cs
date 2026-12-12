using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using BetterGenshinImpact.Core.Recognition.OpenCv.TemplateMatch;
using OpenCvSharp;
using BetterGenshinImpact.GameTask.Common.Map.MiniMap;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Service;
using Microsoft.Extensions.Logging;
using Application = System.Windows.Application;

namespace BetterGenshinImpact.GameTask.Common.Map.Maps.Base;

using static MiniMapMatchConfig;

public abstract class SceneBaseMapByTemplateMatch : SceneBaseMap
{
    private readonly MiniMapPreprocessor _miniMapPreprocessor = new();
    
    private volatile List<BaseMapLayerByTemplateMatch> _layers = [];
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
                        var logger = Application.Current is App ? TaskControl.Logger : null;
                        logger?.LogInformation("[TemplateMatch]提瓦特大陆地图模板加载中，可能耗时较久，请耐心等待...");
                        Layers = BaseMapLayerByTemplateMatch.LoadLayers(this);
                        logger?.LogInformation("地图特征点加载完成！");
                    }
                }
            }
            return _layers;
        }
        set => _layers = value ?? [];
    }
    
    // 同层粗搜分差低于此值时，底图存在相似位置，候选不能进入精搜。
    private const float MinimumRoughIntraMargin = 0.15f;

    // 多个导航入口共享地图实例，读写整份匹配历史时保持图层和坐标一致。
    private readonly object _historyLock = new();
    // 最近完成的定位结果。
    private MatchResult _prevSuccessResult;

    /// <summary>读取或更新一份完整的匹配历史快照。</summary>
    public MatchResult PrevSuccessResult
    {
        get { lock (_historyLock) return _prevSuccessResult; }
        set { lock (_historyLock) _prevSuccessResult = value; }
    }

    /// <summary>记录局部定位的坐标及是否尝试天气兜底。</summary>
    /// <param name="ImagePos">命中的图像坐标，拒识时为空点。</param>
    /// <param name="UsedFallback">本次调用是否进入天气重试。</param>
    internal readonly record struct LocalMatchDiagnostics(Point2f ImagePos, bool UsedFallback);

    /// <summary>天气兜底完成粗搜与精搜后的同一图层候选。</summary>
    /// <param name="Layer">候选图层。</param>
    /// <param name="WorldPos">精搜世界坐标。</param>
    /// <param name="FineScore">精搜结构相关分数。</param>
    /// <param name="RoughWorldPos">色度对比使用的粗搜坐标。</param>
    /// <param name="RoughIntraMargin">同一层内主峰和竞争峰的分差。</param>
    internal readonly record struct WeatherCandidate(
        BaseMapLayerByTemplateMatch Layer, Point2f WorldPos, float FineScore, Point2f RoughWorldPos, float RoughIntraMargin)
    {
        /// <summary>天气匹配必须同时通过结构相似度和同层峰差门槛。</summary>
        public bool MeetsThresholds => FineScore >= 0.40f && RoughIntraMargin >= MinimumRoughIntraMargin;
    }
    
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

    /// <summary>全图匹配，同时返回命中层的比例。</summary>
    private Point2f GetMiniMapPosition(Mat colorMiniMapMat, out float? layerScale)
    {
        var result = new MatchResult();
        var (miniMap, mask) = _miniMapPreprocessor.GetMiniMapAndMask(colorMiniMapMat);
        using (miniMap)
        using (mask)
        {
            GlobalMatch(miniMap, mask, ref result);
            return UpdateResult(result, 2, out layerScale);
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

    /// <summary>返回同一次小地图匹配的坐标和层比例，失败时不返回层比例。</summary>
    internal Point2f GetMiniMapPosition(Mat colorMiniMapMat, float prevX, float prevY, int rank, out float? layerScale)
    {
        if (prevX <= 0 || prevY <= 0)
        {
            return GetMiniMapPosition(colorMiniMapMat, out layerScale);
        }
        bool enableWeatherFallback = ConfigService.Config?.PathingConditionConfig.UseWeatherResilientMiniMapMatch ?? false;
        return MatchLocalWithDiagnostics(colorMiniMapMat, new Point2f(prevX, prevY), rank, enableWeatherFallback, out layerScale).ImagePos;
    }

    /// <summary>在同一锚点上执行快速路径和可选天气重试，并返回本次命中的比例。</summary>
    internal LocalMatchDiagnostics MatchLocalWithDiagnostics(
        Mat colorMiniMapMat, Point2f anchorImageCoord, int rank, bool enableWeatherFallback, out float? layerScale)
    {
        var anchor = ConvertImageCoordinatesToGenshinMapCoordinates(anchorImageCoord)!.Value;
        var previous = PrevSuccessResult;
        var result = new MatchResult();
        var (miniMap, mask) = _miniMapPreprocessor.GetMiniMapAndMask(colorMiniMapMat, normalizeSize: enableWeatherFallback);
        using (miniMap)
        using (mask)
        using (var context = new MatchContext(miniMap, mask))
        {
            LocalMatch(context, anchor, previous, ref result, out var exactOrigin);
            if (!enableWeatherFallback)
            {
                return new(UpdateResult(result, rank, out layerScale), false);
            }

            // 图像坐标转换存在舍入误差，只采信与当前锚点一致的历史。
            if (previous.Layer != null && previous.MapPos.DistanceTo(anchor) > 0.5f)
            {
                previous = default;
            }

            if (result.IsSuccess(rank) && result.Layer is { } layer && exactOrigin is { } origin)
            {
                var gate = layer.EvaluateExactStructuralGate(context.MiniMapExact, context.MaskExact, origin);
                // 无法验证时，只兼容覆盖充足、同层且近距的低纹理定位。
                if (gate.Verifiable ? gate.Correlation >= 0.60f :
                    gate.MaskCoverage >= MinimumMaskCoverage && previous.Layer == layer && anchor.DistanceTo(result.MapPos) <= 150f)
                {
                    return new(CommitResult(result, out layerScale), false);
                }
            }

            // 旧图标掩膜可能大面积遮住雪白地形，用同一覆盖率定义决定是否重试。
            WeatherCandidate? candidate;
            if (HighPassZnccMatcher.GetMaskCoverage(mask, Cv2.CountNonZero(mask)) < MinimumMaskCoverage)
            {
                var (recovered, recoveredMask) = _miniMapPreprocessor.GetMiniMapAndMask(colorMiniMapMat,
                    normalizeSize: true, recoverBrightTerrain: true);
                using (recovered)
                using (recoveredMask)
                using (var recoveredContext = new MatchContext(recovered, recoveredMask))
                {
                    candidate = LocalMatchHighPassZncc(recoveredContext, anchor, previous.Layer);
                }
            }
            else
            {
                candidate = LocalMatchHighPassZncc(context, anchor, previous.Layer);
            }

            layerScale = null;
            return candidate is { } hit
                ? new(CommitResult(new MatchResult { Layer = hit.Layer, MapPos = hit.WorldPos }, out layerScale), true)
                : new(default, true);
        }
    }

    /// <summary>从同一锚点对覆盖图层执行高通粗搜和精搜。</summary>
    private WeatherCandidate? LocalMatchHighPassZncc(MatchContext context, Point2f anchorWorld, BaseMapLayerByTemplateMatch? previousLayer)
    {
        using var roughColor = new Mat();
        using var roughGray = new Mat();
        using var roughMask = new Mat();
        using var roughMaskF = new Mat();
        Cv2.Merge(context.MaskedMiniMapRoughs, roughColor);
        Cv2.CvtColor(roughColor, roughGray, ColorConversionCodes.BGR2GRAY);
        context.MaskRoughF.ConvertTo(roughMask, MatType.CV_8UC1, 255);
        using var roughHighPass = HighPassZnccMatcher.PrepareTemplate(roughGray, roughMask, RoughHighPassKernelSize, roughMaskF);

        // 只精搜同层峰差达标的层，避免把可消歧的异层候选挡在固定名额之外。
        var roughMatches = new List<(BaseMapLayerByTemplateMatch Layer, Point2f WorldPos, float Score, float IntraMargin)>();
        foreach (var layer in Layers)
        {
            var (position, score, margin) = layer.RoughMatchHighPassZncc(roughHighPass, roughMaskF, anchorWorld);
            if (score > 0f && margin >= MinimumRoughIntraMargin)
            {
                roughMatches.Add((layer, position, score, margin));
            }
        }

        if (roughMatches.Count == 0)
        {
            return null;
        }

        using var fineGray = new Mat();
        using var fineMask = new Mat();
        using var fineMaskF = new Mat();
        var fineSize = new Size(ExactSize / FineHighPassDownsample, ExactSize / FineHighPassDownsample);
        Cv2.Resize(context.MiniMapExact, fineGray, fineSize, interpolation: InterpolationFlags.Area);
        Cv2.Resize(context.MaskExact, fineMask, fineSize, interpolation: InterpolationFlags.Area);
        // 仅保留 2×2 原始像素全部有效的区域。
        Cv2.Compare(fineMask, Scalar.All(255), fineMask, CmpType.EQ);
        using var fineHighPass = HighPassZnccMatcher.PrepareTemplate(fineGray, fineMask, FineHighPassKernelSize, fineMaskF);

        var candidates = new List<WeatherCandidate>(roughMatches.Count);
        foreach (var match in roughMatches.OrderByDescending(match => match.Score))
        {
            var (position, score) = match.Layer.ExactMatchHighPassZncc(fineHighPass, fineMaskF, match.WorldPos);
            candidates.Add(new(match.Layer, position, score, match.WorldPos, match.IntraMargin));
        }

        return SelectWeatherCandidate(candidates, previousLayer, roughColor, roughMask);
    }

    /// <summary>从合格候选中比较最高分和最强异层竞争者，按历史或色度消歧。</summary>
    internal static WeatherCandidate? SelectWeatherCandidate(
        List<WeatherCandidate> candidates, BaseMapLayerByTemplateMatch? previousLayer, Mat roughColor, Mat roughMask)
    {
        // 同分时沿用粗搜顺序，任何参与消歧的候选都须先通过联合门槛。
        var ranked = candidates.Where(candidate => candidate.MeetsThresholds)
            .OrderByDescending(candidate => candidate.FineScore).ToArray();
        if (ranked.Length == 0)
        {
            return null;
        }

        var best = ranked[0];
        var other = Array.Find(ranked, candidate => candidate.Layer.Floor != best.Layer.Floor);
        float gap = best.FineScore - other.FineScore;
        if (other.Layer == null || gap >= 0.08f)
        {
            return best;
        }

        if (previousLayer == best.Layer || previousLayer == other.Layer)
        {
            return previousLayer == best.Layer ? best : other;
        }

        var templateMean = Cv2.Mean(roughColor, roughMask);
        double bestChroma = best.Layer.GetRoughChromaDifference(best.RoughWorldPos, roughMask, templateMean);
        double otherChroma = other.Layer.GetRoughChromaDifference(other.RoughWorldPos, roughMask, templateMean);
        // 色差优势不足三个灰度级时，拒绝结构也几乎相同的异层候选。
        const double chromaMargin = 3;
        if (otherChroma + chromaMargin < bestChroma)
        {
            return other;
        }

        return bestChroma + chromaMargin < otherChroma || gap >= 0.03f ? best : null;
    }

    private Point2f UpdateResult(in MatchResult result, int rank, out float? layerScale)
    {
        if (!result.IsSuccess(rank))
        {
            layerScale = null;
            return default;
        }

        return CommitResult(result, out layerScale);
    }

    /// <summary>提交本帧有效坐标及图层，同时返回同一个图层的比例。</summary>
    private Point2f CommitResult(in MatchResult result, out float? layerScale)
    {
        var imagePos = ConvertGenshinMapCoordinatesToImageCoordinates(result.MapPos);
        layerScale = null;
        if (imagePos != default)
        {
            // 坐标和比例都取自本次匹配，避免回读可变的上一次成功状态。
            PrevSuccessResult = result;
            layerScale = result.Layer?.Scale;
        }

        return imagePos;
    }

    /// <summary>释放由场景持有的小地图预处理缓冲。</summary>
    protected void DisposeMiniMapPreprocessor() => _miniMapPreprocessor.Dispose();

    [Conditional("DEBUG")]
    private static void LogMatchResult(string stage, in MatchResult result)
    {
        Debug.WriteLine($"{stage}: 坐标 ({result.MapPos.X:F4}, {result.MapPos.Y:F4}), 置信度 {result.Confidence:F4}");
    }

    #region 模板匹配
    
    public void GlobalMatch(Mat miniMap, Mat mask, ref MatchResult result)
    {
        SpeedTimer speedTimer = new SpeedTimer("全局匹配");
        using var context = new MatchContext(miniMap, mask);
        RoughMatchGlobal(context, ref result);
        speedTimer.Record("全局粗匹配"); 
        ExactMatch(context, ref result);
        speedTimer.Record("精确匹配");
        speedTimer.DebugPrint();
    }

    // 局部匹配：在上一次匹配位置附近进行搜索
    public void LocalMatch(Mat miniMap, Mat mask, Point2f pos, ref MatchResult result)
    {
        using var context = new MatchContext(miniMap, mask);
        LocalMatch(context, pos, PrevSuccessResult, ref result, out _);
    }

    /// <summary>复用局部模板并保留精匹配的整数峰。</summary>
    private void LocalMatch(MatchContext context, Point2f pos, MatchResult previous, ref MatchResult result, out Point? exactOrigin)
    {
        SpeedTimer speedTimer = new SpeedTimer("局部匹配");
        RoughMatchLocal(context, pos, previous, ref result);
        speedTimer.Record("局部粗匹配");
        ExactMatch(context, ref result, out exactOrigin);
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
        RoughMatchLocal(context, pos, PrevSuccessResult, ref result);
    }

    /// <summary>用同一份历史决定优先图层，并在遍历时跳过已经匹配的层。</summary>
    private void RoughMatchLocal(MatchContext context, Point2f pos, MatchResult previous, ref MatchResult result)
    {
        result.MapPos = pos;
        if (previous.MapPos.Equals(pos))
        {
            result.Layer = previous.Layer;
        }
        var triedLayer = result.Layer;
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
        foreach (var layer in Layers)
        {
            if (layer == triedLayer) continue;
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
    
    public void ExactMatch(MatchContext context, ref MatchResult result)
    {
        ExactMatch(context, ref result, out _);
    }

    /// <summary>应用原精匹配判定，同时保留实际命中的整数补丁位置。</summary>
    private static void ExactMatch(MatchContext context, ref MatchResult result, out Point? exactOrigin)
    {
        exactOrigin = null;
        if (result.Layer == null || !result.IsSuccess(2)) return;
        var (tempPos, patchOrigin, tempVal) = result.Layer.ExactMatchWithLoc(context.MiniMapExact, context.MaskExact, result.MapPos);
        if (tempPos != default && context.NormalizerExact.Update(tempVal))
        {
            exactOrigin = patchOrigin;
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
