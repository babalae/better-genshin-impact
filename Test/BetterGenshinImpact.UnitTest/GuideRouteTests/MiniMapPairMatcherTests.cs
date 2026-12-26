using BetterGenshinImpact.GuideRoute.Pointer;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.GuideRouteTests;

/// <summary>两张小地图直接匹配。地形用随机图形代替，两张图从同一片地形的不同位置裁出。</summary>
public sealed class MiniMapPairMatcherTests
{
    /// <summary>生成一片随机地形，灰度图。</summary>
    private static Mat CreateTerrain(int seed)
    {
        var random = new Random(seed);
        var terrain = new Mat(600, 600, MatType.CV_8UC1, Scalar.All(120));
        for (var i = 0; i < 900; i++)
        {
            var center = new Point(random.Next(600), random.Next(600));
            var size = new Size(random.Next(3, 16), random.Next(3, 16));
            Cv2.Ellipse(terrain, center, size, random.Next(180), 0, 360, Scalar.All(random.Next(40, 220)), -1);
        }

        Cv2.GaussianBlur(terrain, terrain, new Size(3, 3), 0);
        return terrain;
    }

    /// <summary>以 (x, y) 为中心裁出小地图，并加上所有小地图都相同的圆边文字和中心箭头。</summary>
    private static Mat CreateMiniMap(Mat terrain, int x, int y)
    {
        const int size = MiniMapPairMatcher.Size;
        using var source = new Mat(terrain, new Rect(x - size / 2, y - size / 2, size, size));
        var miniMap = source.Clone();
        for (var degrees = 0; degrees < 360; degrees += 15)
        {
            var position = new Point(size / 2 + 92 * Math.Cos(degrees * Math.PI / 180) - 5, size / 2 + 92 * Math.Sin(degrees * Math.PI / 180) + 5);
            Cv2.PutText(miniMap, ((char)('A' + degrees / 15)).ToString(), position, HersheyFonts.HersheySimplex, 0.5, Scalar.White, 2);
        }

        Cv2.Circle(miniMap, new Point(size / 2, size / 2), 8, Scalar.White, -1);
        return miniMap;
    }

    [Theory]
    [InlineData(40, -25)]
    [InlineData(-60, 30)]
    [InlineData(0, 0)]
    public void Match_SameTerrain_ReturnsOffsetFromPlayerToVideo(int dx, int dy)
    {
        using var terrain = CreateTerrain(1);
        using var player = CreateMiniMap(terrain, 300, 300);
        using var video = CreateMiniMap(terrain, 300 + dx, 300 + dy);
        using var matcher = new MiniMapPairMatcher();
        var offset = matcher.Match(player, video);
        Assert.NotNull(offset);
        Assert.InRange(offset.Value.X, dx - 1.5, dx + 1.5);
        Assert.InRange(offset.Value.Y, dy - 1.5, dy + 1.5);
    }

    /// <summary>只有圆边和箭头相同时不能当作“就在脚下”。</summary>
    [Fact]
    public void Match_OnlyFixedElementsInCommon_ReturnsNull()
    {
        using var terrain = CreateTerrain(1);
        using var other = CreateTerrain(2);
        using var player = CreateMiniMap(terrain, 300, 300);
        using var video = CreateMiniMap(other, 300, 300);
        using var matcher = new MiniMapPairMatcher();
        Assert.Null(matcher.Match(player, video));
    }

    [Fact]
    public void Match_DifferentScale_ReturnsNull()
    {
        using var terrain = CreateTerrain(1);
        using var enlarged = terrain.Resize(new Size(1800, 1800));
        using var player = CreateMiniMap(terrain, 300, 300);
        using var video = CreateMiniMap(enlarged, 900, 900);
        using var matcher = new MiniMapPairMatcher();
        Assert.Null(matcher.Match(player, video));
    }

    [Fact]
    public void Match_BlankMiniMap_ReturnsNull()
    {
        using var terrain = CreateTerrain(1);
        using var player = CreateMiniMap(terrain, 300, 300);
        using var blank = new Mat(MiniMapPairMatcher.Size, MiniMapPairMatcher.Size, MatType.CV_8UC1, Scalar.All(90));
        using var matcher = new MiniMapPairMatcher();
        Assert.Null(matcher.Match(player, blank));
        Assert.Null(matcher.Match(blank, player));
    }

    /// <summary>连续两次一致才采用；结果突然变化时重新确认。</summary>
    [Fact]
    public void Locate_RequiresTwoConsistentResults()
    {
        using var terrain = CreateTerrain(1);
        using var player = CreateMiniMap(terrain, 300, 300);
        var store = new VideoMiniMapStore();
        store.Reset("v");
        Add(10, 340);
        Add(10.5, 343);
        Add(11, 250);
        using var locator = new MiniMapPairLocator(store);
        Assert.Null(locator.Locate(player, "v", 10, 100_000));
        var offset = locator.Locate(player, "v", 10.5, 100_500);
        Assert.NotNull(offset);
        Assert.InRange(offset.Value.X, 41, 45);
        Assert.Null(locator.Locate(player, "v", 11, 101_000));
        Assert.NotNull(locator.Locate(player, "v", 11, 101_500));
        // 间隔太久，需要重新确认
        Assert.Null(locator.Locate(player, "v", 11, 110_000));
        Assert.Null(locator.Locate(player, "other", 11, 110_500));

        // 保存时为彩色图
        void Add(double time, int x)
        {
            using var miniMap = CreateMiniMap(terrain, x, 300);
            using var color = miniMap.CvtColor(ColorConversionCodes.GRAY2BGR);
            store.Add(time, color);
        }
    }

    [Fact]
    public void Store_ReturnsNearestOfSameVideo()
    {
        var store = new VideoMiniMapStore();
        store.Reset("a");
        // 乱序保存，用亮度区分
        Add(store, 20, 200);
        Add(store, 10, 100);
        Assert.InRange(ReadBrightness("a", 10.8), 95, 105);
        Assert.InRange(ReadBrightness("a", 19.5), 195, 205);
        Assert.Null(store.Get("a", 15));
        Assert.Null(store.Get("b", 10));
        store.Reset("b");
        Assert.Null(store.Get("a", 10));
        Assert.Null(store.Get("b", 10));

        double ReadBrightness(string videoId, double time)
        {
            using var image = store.Get(videoId, time);
            Assert.NotNull(image);
            Assert.Equal(1, image.Channels());
            return Cv2.Mean(image).Val0;
        }
    }

    [Fact]
    public void Store_OverCapacity_DropsFarthest()
    {
        var store = new VideoMiniMapStore();
        store.Reset("a");
        for (var i = 0; i <= VideoMiniMapStore.Capacity; i++)
        {
            Add(store, i * 2, 100);
        }

        Assert.Null(store.Get("a", 0));
        using var second = store.Get("a", 2);
        using var last = store.Get("a", VideoMiniMapStore.Capacity * 2);
        Assert.NotNull(second);
        Assert.NotNull(last);

        // 拖回开头后，丢弃末尾的
        Add(store, 0, 100);
        Assert.Null(store.Get("a", VideoMiniMapStore.Capacity * 2));
    }

    /// <summary>保存一张指定亮度的图。</summary>
    private static void Add(VideoMiniMapStore store, double time, int brightness)
    {
        using var image = new Mat(8, 8, MatType.CV_8UC3, Scalar.All(brightness));
        store.Add(time, image);
    }
}
