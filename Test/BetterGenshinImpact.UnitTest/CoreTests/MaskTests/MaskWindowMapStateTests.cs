using System.Windows;
using BetterGenshinImpact.Core.Mask;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;

namespace BetterGenshinImpact.UnitTest.CoreTests.MaskTests;

/// <summary>遮罩窗口地图状态：视口与所属地图一起更新。</summary>
public sealed class MaskWindowMapStateTests
{
    /// <summary>当前视口跟随界面切换，两个视口可以属于不同的地图。</summary>
    [Fact]
    public void ActiveViewport_FollowsGameUi()
    {
        var state = new MaskWindowMapState();
        var miniMap = new MaskMapViewport(MapTypes.Enkanomiya, new Rect(1, 2, 3, 4));
        var bigMap = new MaskMapViewport(MapTypes.Teyvat, new Rect(5, 6, 7, 8));

        state.Update(isInBigMap: false, miniMapViewport: miniMap);
        Assert.Equal(miniMap, state.Current.ActiveViewport);

        state.Update(isInBigMap: true, bigMapViewport: bigMap);
        Assert.Equal(bigMap, state.Current.ActiveViewport);

        state.Update(isInBigMap: false);
        Assert.Equal(miniMap, state.Current.ActiveViewport);
    }

    /// <summary>矩形相同但地图不同也要通知，否则点位不会切换。</summary>
    [Fact]
    public void Update_OnlyMapChanged_NotifiesOnce()
    {
        var state = new MaskWindowMapState();
        var rect = new Rect(1, 2, 3, 4);
        state.Update(bigMapViewport: new MaskMapViewport(MapTypes.Teyvat, rect));
        var count = 0;
        state.Changed += () => count++;

        state.Update(bigMapViewport: new MaskMapViewport(MapTypes.MoonCanon, rect));
        state.Update(bigMapViewport: new MaskMapViewport(MapTypes.MoonCanon, rect));

        Assert.Equal(1, count);
    }

    /// <summary>定位失败时发布的空视口没有可显示范围。</summary>
    [Fact]
    public void HasArea_EmptyViewport_ReturnsFalse()
    {
        Assert.False(default(MaskMapViewport).HasArea);
        Assert.False(MaskWindowMapSnapshot.Empty.ActiveViewport.HasArea);
        Assert.True(new MaskMapViewport(MapTypes.Teyvat, new Rect(0, 0, 1, 1)).HasArea);
    }
}
