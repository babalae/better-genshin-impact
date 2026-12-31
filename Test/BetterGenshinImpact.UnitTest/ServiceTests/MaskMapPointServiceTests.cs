using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.MapMask;
using BetterGenshinImpact.Model.MaskMap;
using BetterGenshinImpact.Service;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.Service.Model.MihoyoMap.Requests;
using BetterGenshinImpact.Service.Model.MihoyoMap.Responses;
using BetterGenshinImpact.Service.Model.Oauth;
using BetterGenshinImpact.Service.Tavern.Model;
using LazyCache;
using Microsoft.Extensions.Logging.Abstractions;

namespace BetterGenshinImpact.UnitTest.ServiceTests;

/// <summary>点位服务按地图取点位的回归，不联网。</summary>
public sealed class MaskMapPointServiceTests
{
    /// <summary>底图原点（图像坐标），渊下宫为 1024 级、左上各 2 块。</summary>
    private const double EnkanomiyaOrigin = 2048;

    /// <summary>米游社：请求使用目标地图的 map_id，坐标按该地图换算，不同地图的结果不互相缓存。</summary>
    [Fact]
    public async Task GetPoints_Mihoyo_UsesRequestedMap()
    {
        var api = new FakeMihoyoApi();
        var service = CreateService(MapPointApiProvider.MihoyoMap, api, new FakeKongyingApi());
        MaskMapPointLabel[] selected = [new() { LabelId = "3", ParentId = "1", Name = "传送锚点" }];

        var enkanomiya = await service.GetPointsAsync(MapTypes.Enkanomiya, selected);
        var teyvat = await service.GetPointsAsync(MapTypes.Teyvat, selected);
        await service.GetPointsAsync(MapTypes.Enkanomiya, selected);

        Assert.Equal([7, 2], api.PointListMapIds);
        var point = Assert.Single(enkanomiya.Points);
        Assert.Equal("7", point.Id);
        Assert.Equal((99, 249), (point.GameX, point.GameY));
        Assert.Equal((EnkanomiyaOrigin - 99, EnkanomiyaOrigin - 249), (point.ImageX, point.ImageY));
        Assert.Equal("2", Assert.Single(teyvat.Points).Id);
    }

    /// <summary>官方地图接口错误不能伪装成空列表或污染缓存，恢复后同一键可重试。</summary>
    [Theory]
    [InlineData(MapPointApiProvider.MihoyoMap)]
    [InlineData(MapPointApiProvider.HoYoLab)]
    public async Task GetPoints_FailedResponse_IsNotCached(MapPointApiProvider provider)
    {
        var api = new FakeMihoyoApi { Retcode = -1 };
        var service = CreateService(provider, api, new FakeKongyingApi());
        MaskMapPointLabel[] selected = [new() { LabelId = "3", ParentId = "1" }];
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetLabelCategoriesAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetPointsAsync(MapTypes.Teyvat, selected));

        api.Retcode = 0;
        Assert.Single(await service.GetLabelCategoriesAsync());
        Assert.Single((await service.GetPointsAsync(MapTypes.Teyvat, selected)).Points);
        Assert.Single((await service.GetPointsAsync(MapTypes.Teyvat, selected)).Points);
        Assert.Equal([2, 2], api.PointListMapIds);
    }

    /// <summary>米游社：点位数取自目标地图的类型树。</summary>
    [Fact]
    public async Task GetPointCounts_Mihoyo_ReturnsCountsOfRequestedMap()
    {
        var service = CreateService(MapPointApiProvider.MihoyoMap, new FakeMihoyoApi(), new FakeKongyingApi());

        Assert.Equal(700, (await service.GetPointCountsAsync(MapTypes.Enkanomiya))["3"]);
        Assert.Equal(200, (await service.GetPointCountsAsync(MapTypes.Teyvat))["3"]);
    }

    /// <summary>米游社：请求失败时抛出异常且不缓存，下一次可以重试成功。</summary>
    [Fact]
    public async Task GetPointCounts_RequestFailed_IsNotCached()
    {
        var api = new FakeMihoyoApi { Retcode = -1 };
        var service = CreateService(MapPointApiProvider.MihoyoMap, api, new FakeKongyingApi());
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetPointCountsAsync(MapTypes.Teyvat));

        api.Retcode = 0;
        Assert.Equal(200, (await service.GetPointCountsAsync(MapTypes.Teyvat))["3"]);
    }

    /// <summary>
    /// 空荧酒馆：同名物品合并为一项，取点位时只保留目标地图的。
    /// 渊下宫（15）不能画到提瓦特上，杜南纳深坑（53）属于提瓦特，三界路飨祭（16）不显示
    /// </summary>
    [Fact]
    public async Task GetPoints_KongyingMergedItem_ReturnsPointsOfRequestedMapOnly()
    {
        var service = CreateService(MapPointApiProvider.KongyingTavern, new FakeMihoyoApi(), new FakeKongyingApi());
        var item = Assert.Single((await service.GetLabelCategoriesAsync()).SelectMany(x => x.Children));
        Assert.Equal(["101", "115", "153"], item.LabelIds);

        var teyvat = await service.GetPointsAsync(MapTypes.Teyvat, [item]);
        var enkanomiya = await service.GetPointsAsync(MapTypes.Enkanomiya, [item]);
        var moonCanon = await service.GetPointsAsync(MapTypes.MoonCanon, [item]);

        Assert.Equal(["1", "53"], teyvat.Points.Select(x => x.Id).Order());
        var point = Assert.Single(enkanomiya.Points);
        Assert.Equal("15", point.Id);
        Assert.Equal((1157 - 25, 478 + 10), (point.GameX, point.GameY));
        Assert.Empty(moonCanon.Points);
    }

    /// <summary>空荧酒馆：点位数只包含目标地图的物品。</summary>
    [Fact]
    public async Task GetPointCounts_Kongying_ReturnsItemsOfRequestedMapOnly()
    {
        var service = CreateService(MapPointApiProvider.KongyingTavern, new FakeMihoyoApi(), new FakeKongyingApi());

        var teyvat = await service.GetPointCountsAsync(MapTypes.Teyvat);
        Assert.Equal(["101", "153"], teyvat.Keys.Order());
        Assert.Equal(101 + 153, teyvat.Values.Sum());
        Assert.Equal(115, Assert.Single(await service.GetPointCountsAsync(MapTypes.Enkanomiya)).Value);
    }

    /// <summary>创建使用替身接口的点位服务，每次使用独立缓存。</summary>
    private static MaskMapPointService CreateService(MapPointApiProvider provider, FakeMihoyoApi mihoyo, FakeKongyingApi kongying)
    {
        var config = new AllConfig();
        config.MapMaskConfig.MapPointApiProvider = provider;
        return new MaskMapPointService(NullLogger<MaskMapPointService>.Instance,
            new CachingService(new LazyCache.Providers.MemoryCacheProvider(new Microsoft.Extensions.Caching.Memory.MemoryCache(
                new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()))),
            mihoyo, mihoyo, kongying, config);
    }

    /// <summary>米游社接口替身：每张地图返回一个点位，点位 ID 等于 map_id，点位数为 map_id × 100。</summary>
    private sealed class FakeMihoyoApi : IHoYoLabMapApiService
    {
        /// <summary>接口返回码，非 0 表示失败。</summary>
        public int Retcode { get; set; }

        /// <summary>依次请求过点位列表的 map_id。</summary>
        public List<int> PointListMapIds { get; } = [];

        /// <inheritdoc />
        public Task<ApiResponse<LabelTreeData>> GetLabelTreeAsync(LabelTreeRequest request, CancellationToken ct = default)
        {
            return Task.FromResult(new ApiResponse<LabelTreeData>
            {
                Retcode = Retcode,
                Data = new LabelTreeData
                {
                    Tree = [new LabelNode { Id = 1, Children = [new LabelNode { Id = 3, Name = "传送锚点", PointCount = request.MapId * 100 }] }]
                }
            });
        }

        /// <inheritdoc />
        public Task<ApiResponse<PointListData>> GetPointListAsync(PointListRequest request, CancellationToken ct = default)
        {
            PointListMapIds.Add(request.MapId);
            return Task.FromResult(new ApiResponse<PointListData>
            {
                Retcode = Retcode,
                Data = new PointListData { PointList = [new PointItem { Id = request.MapId, LabelId = 3, XPos = 100, YPos = 20 }] }
            });
        }

        /// <inheritdoc />
        public Task<ApiResponse<PointInfoData>> GetPointInfoAsync(PointInfoRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    /// <summary>空荧酒馆接口替身：同一种物品在 4 个地区各有一个 ID（100 + 地区 ID），每个地区一个点位，点位 ID 等于地区 ID。</summary>
    private sealed class FakeKongyingApi : IKongyingTavernApiService
    {
        /// <summary>蒙德、渊下宫、三界路飨祭、杜南纳深坑。</summary>
        private static readonly long[] AreaIds = [1, 15, 16, 53];

        /// <inheritdoc />
        public Task<IReadOnlyList<ItemTypeVo>> GetItemTypeListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ItemTypeVo>>(AreaIds
                .Select(area => new ItemTypeVo { Id = 100 + area, AreaId = area, Name = "普通宝箱", TypeIdList = [10], Count = (int)(100 + area) })
                .ToList());

        /// <inheritdoc />
        public Task<IReadOnlyList<MarkerVo>> GetMarkerListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MarkerVo>>(AreaIds
                .Select(area => new MarkerVo { Id = area, Position = "100,-40", ItemList = [new MarkerItemLinkVo { ItemId = 100 + area }] })
                .ToList());

        /// <inheritdoc />
        public Task<IReadOnlyList<IconVo>> GetIconListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<IconVo>>([]);

        /// <inheritdoc />
        public Task<OauthTokenResponse> GetTokenAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }
}
