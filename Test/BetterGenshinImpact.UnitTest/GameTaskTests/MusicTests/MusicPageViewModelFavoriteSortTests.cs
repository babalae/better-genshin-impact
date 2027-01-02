using BetterGenshinImpact.GameTask.Music.Model;
using BetterGenshinImpact.ViewModel.Pages;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.MusicTests;

public class MusicPageViewModelFavoriteSortTests
{
    private static PerformanceScore CreateScore(
        string relativePath,
        bool isFavorite = false,
        int playCount = 0,
        DateTime? lastPlayedAt = null)
    {
        var score = new PerformanceScore
        {
            FullPath = $@"D:\BetterGI\User\Music\Scores\{relativePath}",
            RelativePath = relativePath,
            Name = Path.GetFileNameWithoutExtension(relativePath)
        };
        score.IsFavorite = isFavorite;
        score.PlayCount = playCount;
        score.LastPlayedAt = lastPlayedAt;
        return score;
    }

    [Fact]
    public void CompareScores_FavoriteFirst_PinsFavoritesBeforeAlphabeticalOrder()
    {
        var scores = new[]
        {
            CreateScore("a.json", isFavorite: false),
            CreateScore("z.json", isFavorite: true),
            CreateScore("b.json", isFavorite: true),
            CreateScore("m.json", isFavorite: false)
        };

        Array.Sort(scores, (a, b) => MusicPageViewModel.CompareScores(a, b, MusicSortMode.FavoriteFirst));

        Assert.Equal(["b.json", "z.json", "a.json", "m.json"], scores.Select(x => x.RelativePath).ToArray());
    }

    [Fact]
    public void CompareScores_RecentlyPlayed_OrdersByLastPlayedDescThenFavoriteThenPath()
    {
        var t1 = new DateTime(2026, 12, 27, 10, 0, 0, DateTimeKind.Utc);
        var t2 = new DateTime(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);
        var scores = new[]
        {
            CreateScore("unplayed-normal.json"),
            CreateScore("older.json", lastPlayedAt: t1),
            CreateScore("unplayed-fav.json", isFavorite: true),
            CreateScore("newest.json", lastPlayedAt: t2)
        };

        Array.Sort(scores, (a, b) => MusicPageViewModel.CompareScores(a, b, MusicSortMode.RecentlyPlayed));

        Assert.Equal(
            ["newest.json", "older.json", "unplayed-fav.json", "unplayed-normal.json"],
            scores.Select(x => x.RelativePath).ToArray());
    }

    [Fact]
    public void CompareScores_MostPlayed_OrdersByCountDescThenRecencyThenFavoriteThenPath()
    {
        var t1 = new DateTime(2026, 12, 27, 10, 0, 0, DateTimeKind.Utc);
        var t2 = new DateTime(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);
        var scores = new[]
        {
            CreateScore("zero-normal.json", playCount: 0),
            CreateScore("tied-older.json", playCount: 5, lastPlayedAt: t1),
            CreateScore("top.json", playCount: 9, lastPlayedAt: t1),
            CreateScore("tied-newer.json", playCount: 5, lastPlayedAt: t2),
            CreateScore("zero-fav.json", isFavorite: true, playCount: 0)
        };

        Array.Sort(scores, (a, b) => MusicPageViewModel.CompareScores(a, b, MusicSortMode.MostPlayed));

        Assert.Equal(
            ["top.json", "tied-newer.json", "tied-older.json", "zero-fav.json", "zero-normal.json"],
            scores.Select(x => x.RelativePath).ToArray());
    }

    [Fact]
    public void CompareScores_Name_IgnoresFavoriteAndPlayStats()
    {
        var t = new DateTime(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);
        var scores = new[]
        {
            CreateScore("c.json", isFavorite: true, playCount: 10, lastPlayedAt: t),
            CreateScore("a.json", isFavorite: false, playCount: 0),
            CreateScore("b.json", isFavorite: true, playCount: 2)
        };

        Array.Sort(scores, (a, b) => MusicPageViewModel.CompareScores(a, b, MusicSortMode.Name));

        Assert.Equal(["a.json", "b.json", "c.json"], scores.Select(x => x.RelativePath).ToArray());
    }

    [Fact]
    public void PerformanceScore_DisplayHelpersReflectFavoriteAndPlayCount()
    {
        var score = CreateScore("song.json");
        Assert.Equal("收藏并置顶", score.FavoriteToolTip);
        Assert.Equal("收藏并置顶", score.FavoriteActionText);
        Assert.Equal(string.Empty, score.PlayCountSuffixText);

        score.IsFavorite = true;
        score.PlayCount = 4;
        Assert.Equal("取消收藏", score.FavoriteToolTip);
        Assert.Equal("取消收藏", score.FavoriteActionText);
        Assert.Equal("  ·  已演奏 4 次", score.PlayCountSuffixText);
    }

    [Fact]
    public void ResolvePlaybackStartIndex_FallsBackToFirstVisibleTrackWhenSelectedIsFilteredOut()
    {
        var fav1 = CreateScore("fav1.json", isFavorite: true);
        var fav2 = CreateScore("fav2.json", isFavorite: true);
        var filteredOut = CreateScore("other.json", isFavorite: false);

        Assert.Equal(1, MusicPageViewModel.ResolvePlaybackStartIndex([fav1, fav2], fav2));
        Assert.Equal(0, MusicPageViewModel.ResolvePlaybackStartIndex([fav1, fav2], filteredOut));
        Assert.Equal(0, MusicPageViewModel.ResolvePlaybackStartIndex([fav1, fav2], null));
        Assert.Equal(-1, MusicPageViewModel.ResolvePlaybackStartIndex([], filteredOut));
    }
}
