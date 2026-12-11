using System.Text.Json;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Recognition.OpenCv.TemplateMatch;
using BetterGenshinImpact.GameTask.Common.Map.Maps;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.Common.Map.MiniMap;
using BetterGenshinImpact.Service;
using BetterGenshinImpact.UnitTest.CoreTests.RecognitionTests;
using OpenCvSharp;
using static BetterGenshinImpact.GameTask.Common.Map.Maps.Base.SceneBaseMapByTemplateMatch;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.MapMaskTests;

/// <summary>在无大地图资产的条件下，验证局部定位的门控、楼层和锚点。</summary>
public sealed class SceneMiniMapWeatherTests
{
    /// <summary>合成目标补丁的精图左上角。</summary>
    private static readonly Point PatchOrigin = new(255, 245);

    /// <summary>普通帧通过结构门控，沿用 SqDiff 的坐标与比例。</summary>
    [Fact]
    public void NormalFrameKeepsTheSqDiffResult()
    {
        using var fixture = new SceneFixture();
        var layer = fixture.AddLayer(0);
        using var frame = fixture.RenderFrame(1, 0);
        var oldResult = fixture.Scene.MatchLocalWithDiagnostics(frame, fixture.Anchor, 2, false, out var oldScale);
        fixture.Scene.PrevSuccessResult = default;

        var current = fixture.Scene.MatchLocalWithDiagnostics(frame, fixture.Anchor, 2, true, out var scale);

        Assert.NotEqual(default, oldResult.ImagePos);
        Assert.Equal(oldResult.ImagePos, current.ImagePos);
        Assert.Equal(layer.Scale, oldScale);
        Assert.Equal(oldScale, scale);
        Assert.False(current.UsedFallback);
    }

    /// <summary>省略新配置的旧设置与默认设置均关闭，普通入口不恢复强沙暴帧。</summary>
    [Fact]
    public void DefaultSettingKeepsTheOriginalLocalPath()
    {
        using var fixture = new SceneFixture();
        fixture.AddLayer(0);
        using var frame = fixture.RenderFrame(0.35, -35);

        Assert.False(new PathingConditionConfig().UseWeatherResilientMiniMapMatch);
        var config = JsonSerializer.Deserialize<AllConfig>("""{"pathingConditionConfig":{}}""", ConfigService.JsonOptions)!;
        Assert.False(config.PathingConditionConfig.UseWeatherResilientMiniMapMatch);
        config.PathingConditionConfig.UseWeatherResilientMiniMapMatch = true;
        var json = JsonSerializer.Serialize(config, ConfigService.JsonOptions);
        Assert.True(JsonSerializer.Deserialize<AllConfig>(json, ConfigService.JsonOptions)!.PathingConditionConfig.UseWeatherResilientMiniMapMatch);
        Assert.Equal(default, fixture.Scene.GetMiniMapPosition(frame, fixture.Anchor.X, fixture.Anchor.Y, 2, out var scale));
        Assert.Null(scale);
        Assert.Null(fixture.Scene.PrevSuccessResult.Layer);
    }

    /// <summary>强沙暴需要兜底才命中；遮挡拒识不影响随后使用的历史锚点。</summary>
    [Fact]
    public void SandstormRecoversAndOcclusionKeepsAnchor()
    {
        using var fixture = new SceneFixture();
        var layer = fixture.AddLayer(0);
        using var frame = fixture.RenderFrame(0.35, -35);

        var hit = fixture.Scene.MatchLocalWithDiagnostics(frame, fixture.Anchor, 2, true, out var scale);

        Assert.True(hit.UsedFallback);
        Assert.Equal(layer.Scale, scale);
        Assert.Same(layer, fixture.Scene.PrevSuccessResult.Layer);
        var anchor = fixture.Scene.PrevSuccessResult.MapPos;
        Assert.InRange(anchor.DistanceTo(fixture.WorldPosition), 0, 2);

        using var occlusion = new Mat(frame.Size(), MatType.CV_8UC3, new Scalar(36, 177, 85));
        var rejected = fixture.Scene.MatchLocalWithDiagnostics(occlusion, hit.ImagePos, 2, true, out scale);
        Assert.True(rejected.UsedFallback);
        Assert.Equal(default, rejected.ImagePos);
        Assert.Null(scale);
        Assert.Equal(anchor, fixture.Scene.PrevSuccessResult.MapPos);
    }

    /// <summary>掩膜覆盖不足时，天气兜底恢复暴雪中的浅色地形。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BrightSnowFrameRecoversTerrainForWeatherMatching(bool scaledBgra)
    {
        using var fixture = new SceneFixture();
        var layer = fixture.AddLayer(0);
        using var frame = fixture.RenderFrame(0.50, 135, neutral: true);
        using var small = scaledBgra ? frame.Resize(new Size(141, 141), interpolation: InterpolationFlags.Area) : null;
        using var bgra = small?.CvtColor(ColorConversionCodes.BGR2BGRA);

        using var preprocessor = new MiniMapPreprocessor();
        var (normalMiniMap, normalMask) = preprocessor.GetMiniMapAndMask(bgra ?? frame, normalizeSize: true);
        using (normalMiniMap)
        using (normalMask)
        {
            Assert.True(HighPassZnccMatcher.GetMaskCoverage(normalMask, Cv2.CountNonZero(normalMask)) < MiniMapMatchConfig.MinimumMaskCoverage);
        }

        var result = fixture.Scene.MatchLocalWithDiagnostics(bgra ?? frame, fixture.Anchor, 2, true, out var scale);

        Assert.True(result.UsedFallback);
        Assert.Equal(layer.Scale, scale);
        Assert.InRange(fixture.Scene.PrevSuccessResult.MapPos.DistanceTo(fixture.WorldPosition), 0, 2);
    }

    /// <summary>同结构楼层依次验证上一层保留、色度消歧与无依据拒识。</summary>
    [Theory]
    [InlineData(true, true, false, 1)]
    [InlineData(true, false, false, null)]
    [InlineData(false, false, true, 1)]
    [InlineData(false, false, false, null)]
    public void CloseFloorsUseHistoryOrChromaAndRejectIndistinguishableMatches(
        bool useHistory, bool historyAtAnchor, bool differentChroma, int? expectedFloor)
    {
        using var fixture = new SceneFixture();
        fixture.AddLayer(0, differentChroma: differentChroma);
        var target = fixture.AddLayer(1);
        var anchor = fixture.Anchor;
        if (useHistory)
        {
            fixture.Scene.PrevSuccessResult = new() { Layer = target, MapPos = fixture.WorldPosition };
            if (historyAtAnchor)
            {
                anchor = fixture.Scene.ConvertGenshinMapCoordinatesToImageCoordinates(fixture.WorldPosition);
            }
        }

        using var frame = fixture.RenderFrame(0.35, -35);
        var result = fixture.Scene.MatchLocalWithDiagnostics(frame, anchor, 2, true, out var scale);

        Assert.True(result.UsedFallback);
        if (expectedFloor.HasValue)
        {
            Assert.Equal(expectedFloor, fixture.Scene.PrevSuccessResult.Layer?.Floor);
            Assert.InRange(fixture.Scene.PrevSuccessResult.MapPos.DistanceTo(fixture.WorldPosition), 0, 2);
            Assert.Equal(target.Scale, scale);
        }
        else
        {
            Assert.Equal(default, result.ImagePos);
            Assert.Null(scale);
        }
    }

    /// <summary>高分但同层峰差不足的候选，不能挡住联合达标的次高分。</summary>
    [Fact]
    public void CandidateWithInsufficientRoughMarginDoesNotBlockQualifiedCandidate()
    {
        using var fixture = new SceneFixture();
        var ambiguous = fixture.AddLayer(0);
        var qualified = fixture.AddLayer(1);
        var pos = fixture.WorldPosition;
        using var color = new Mat();
        using var mask = new Mat();

        var selected = SelectWeatherCandidate(
            [new(ambiguous, pos, 0.75f, pos, 0.14f), new(qualified, pos, 0.72f, pos, 0.22f)], ambiguous, color, mask);

        Assert.Same(qualified, selected?.Layer);
    }

    /// <summary>同层次高分不能遮蔽接近的异层竞争者，交由图层历史消歧。</summary>
    [Fact]
    public void SameFloorRunnerUpDoesNotHideDifferentFloor()
    {
        using var fixture = new SceneFixture();
        var best = fixture.AddLayer(0);
        var sameFloor = fixture.AddLayer(0);
        var otherFloor = fixture.AddLayer(1);
        var pos = fixture.WorldPosition;
        using var color = new Mat();
        using var mask = new Mat();

        var selected = SelectWeatherCandidate(
            [new(best, pos, 0.75f, pos, 0.25f), new(sameFloor, pos, 0.74f, pos, 0.25f), new(otherFloor, pos, 0.72f, pos, 0.25f)],
            otherFloor, color, mask);

        Assert.Same(otherFloor, selected?.Layer);
    }

    /// <summary>管理同尺寸、固定比例的合成地图层和截图。</summary>
    private sealed class SceneFixture : IDisposable
    {
        /// <summary>普通材质的灰图底色和纹理。</summary>
        private readonly Mat _fine = CreateFine(297);

        /// <summary>已构造的合成图层。</summary>
        private readonly List<BaseMapLayerByTemplateMatch> _layers = [];

        /// <summary>待测场景。</summary>
        public SyntheticScene Scene { get; } = new();

        /// <summary>目标补丁中心的世界坐标。</summary>
        public Point2f WorldPosition => new(500 - PatchOrigin.X - 130, 500 - PatchOrigin.Y - 130);

        /// <summary>在真值附近发起局部搜索。</summary>
        public Point2f Anchor => Scene.ConvertGenshinMapCoordinatesToImageCoordinates(WorldPosition + new Point2f(10, -15));

        /// <summary>加入地形相同或独立的合成图层。</summary>
        public BaseMapLayerByTemplateMatch AddLayer(int floor, bool differentChroma = false)
        {
            using var coarseGray = new Mat();
            Cv2.Resize(_fine, coarseGray, new Size(156, 156), interpolation: InterpolationFlags.Area);
            using var coarse = Colorize(coarseGray, differentChroma ? new Scalar(16, -8, 3) : new Scalar(-20, 4, 0));
            var layer = new BaseMapLayerByTemplateMatch
            {
                Floor = floor,
                LayerId = $"synthetic-{_layers.Count}",
                CoarseColorMatcher = new FastSqDiffMatcher(coarse, new Size(52, 52)),
                Left = 500,
                Top = 500
            };
            layer.FineGrayMap.Dispose();
            layer.FineGrayMap = new Mat(_fine, new Rect(new Point(), _fine.Size()));
            _layers.Add(layer);
            Scene.Layers = _layers;
            return layer;
        }

        /// <summary>生成含暗化和指定天气亮度变化的完整小地图。</summary>
        public Mat RenderFrame(double factor, double offset, bool neutral = false)
        {
            using var patch = new Mat(_fine, new Rect(PatchOrigin, new Size(260, 260)));
            using var resized = new Mat();
            Cv2.Resize(patch, resized, new Size(156, 156), interpolation: InterpolationFlags.Area);
            resized.ConvertTo(resized, MatType.CV_8UC1, factor, offset);
            using var color = Colorize(resized, neutral ? Scalar.All(0) : new Scalar(-20, 4, 0));
            var frame = new Mat(212, 212, MatType.CV_8UC3, Scalar.All(0));
            using var placement = new Mat(frame, new Rect(28, 28, 156, 156));
            float[] steps = [18.632f, 20.157f, 24.093f, 34.617f, 38.566f, 41.94f, 47.654f, 51.087f, 58.561f, 63.925f, 67.759f, 71.77f, 75.214f];
            for (int y = 0; y < placement.Height; y++)
            {
                for (int x = 0; x < placement.Width; x++)
                {
                    int dx = x - 78, dy = y - 78;
                    float radius = MathF.Round(MathF.Sqrt(dx * dx + dy * dy));
                    float dark = (229 + steps.Count(step => radius >= step)) / 255f;
                    var pixel = color.At<Vec3b>(y, x);
                    placement.Set(y, x, new Vec3b((byte)MathF.Round(pixel.Item0 * dark),
                        (byte)MathF.Round(pixel.Item1 * dark), (byte)MathF.Round(pixel.Item2 * dark)));
                }
            }
            return frame;
        }

        /// <summary>在粗图尺度生成纹理后，以相同缩放关系生成精图。</summary>
        private static Mat CreateFine(int seed)
        {
            using var texture = HighPassZnccMatcherTests.Texture(156, 156, seed);
            var image = new Mat();
            Cv2.Resize(texture, image, new Size(780, 780), interpolation: InterpolationFlags.Cubic);
            return image;
        }

        /// <summary>添加可控色度，同时保留原灰度结构。</summary>
        private static Mat Colorize(Mat gray, Scalar shift)
        {
            using var b = new Mat();
            using var g = new Mat();
            using var r = new Mat();
            Cv2.Add(gray, Scalar.All(shift.Val0), b);
            Cv2.Add(gray, Scalar.All(shift.Val1), g);
            Cv2.Add(gray, Scalar.All(shift.Val2), r);
            var image = new Mat();
            Cv2.Merge([b, g, r], image);
            return image;
        }

        /// <summary>释放合成场景的地图数据。</summary>
        public void Dispose()
        {
            foreach (var layer in _layers)
            {
                layer.CoarseColorMatcher.Dispose();
                layer.FineGrayMap.Dispose();
            }
            Scene.Dispose();
            _fine.Dispose();
        }
    }

    /// <summary>使用简单坐标系的独立模板场景。</summary>
    private sealed class SyntheticScene : SceneBaseMapByTemplateMatch, IDisposable
    {
        /// <summary>图像坐标原点为 (500, 500)，世界坐标和像素采用相同的单位。</summary>
        public SyntheticScene() : base(MapTypes.Teyvat, new Size(1000, 1000), new Point2f(500, 500), 1024, 1, 1)
        {
        }

        /// <summary>释放场景自己的预处理缓冲。</summary>
        public void Dispose() => DisposeMiniMapPreprocessor();
    }
}
