using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.Model.MaskMap;
using Newtonsoft.Json;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.MapMaskTests;

/// <summary>网页坐标换算回归。锚点是两个数据源的传送点与离线传送点的对应关系，格式为 [网页 X, 网页 Y, 游戏 X, 游戏 Y]。</summary>
public sealed class GameWebMapCoordinateConverterTests
{
    /// <summary>空荧酒馆的传送点标在实际位置上，误差应很小。</summary>
    [Theory]
    [InlineData(MapTypes.Enkanomiya)]
    [InlineData(MapTypes.TheChasm)]
    [InlineData(MapTypes.SeaOfBygoneEras)]
    [InlineData(MapTypes.AncientSacredMountain)]
    [InlineData(MapTypes.TempleOfSpace)]
    [InlineData(MapTypes.MoonCanon)]
    public void KongyingTavernToGame_Anchors_MatchTeleportPositions(MapTypes mapType)
    {
        var errors = GetErrors($"tavern-anchors-{mapType}", (x, y) => GameWebMapCoordinateConverter.KongyingTavernToGame(mapType, x, y));
        Assert.InRange(errors[errors.Count / 2], 0, 3);
        Assert.InRange(errors[^1], 0, 15);
    }

    /// <summary>
    /// 米游社的传送点图标在部分地图上整体偏离实际位置，其他点位没有这个问题，参数由底图配准得到。
    /// 因此这里按地图放宽中位数，只用于发现比例或偏移写错
    /// </summary>
    [Theory]
    [InlineData(MapTypes.Enkanomiya, 4)]
    [InlineData(MapTypes.TheChasm, 10)]
    [InlineData(MapTypes.SeaOfBygoneEras, 18)]
    [InlineData(MapTypes.AncientSacredMountain, 10)]
    [InlineData(MapTypes.TempleOfSpace, 4)]
    [InlineData(MapTypes.MoonCanon, 4)]
    public void MysWebToGame_Anchors_MatchTeleportPositions(MapTypes mapType, double maxMedian)
    {
        var errors = GetErrors($"web-anchors-{mapType}", (x, y) => GameWebMapCoordinateConverter.MysWebToGame(mapType, x, y));
        Assert.InRange(errors[errors.Count / 2], 0, maxMedian);
        Assert.InRange(errors[^1], 0, 25);
    }

    /// <summary>提瓦特的换算结果与改造前一致。</summary>
    [Fact]
    public void ToGame_Teyvat_KeepsOriginalFormula()
    {
        Assert.Equal((-749.75 - 100, 2322.0 + 40), GameWebMapCoordinateConverter.MysWebToGame(MapTypes.Teyvat, 100, -40));
        Assert.Equal((396.125 - 75, -619.9375 + 30), GameWebMapCoordinateConverter.KongyingTavernToGame(MapTypes.Teyvat, 100, -40));
    }

    /// <summary>返回全部锚点换算后的误差，单位为游戏单位，从小到大排列。</summary>
    private static List<double> GetErrors(string name, Func<double, double, (double x, double y)> convert)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "TestData", "MapMask", name + ".json");
        var anchors = JsonConvert.DeserializeObject<double[][]>(File.ReadAllText(path))!;
        Assert.NotEmpty(anchors);
        return anchors
            .Select(anchor =>
            {
                var (x, y) = convert(anchor[0], anchor[1]);
                return Math.Max(Math.Abs(x - anchor[2]), Math.Abs(y - anchor[3]));
            })
            .Order()
            .ToList();
    }
}
