using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.ViewModel.Pages;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.MusicTests;

public class MusicPageViewModelDeleteGuardTests
{
    [Theory]
    [InlineData(@"D:\BetterGI\User\Music\Scores\song.json", @"D:\BetterGI\User\Music\Scores", true)]
    [InlineData(@"D:\BetterGI\User\Music\Scores\Sub\song.mid", @"D:\BetterGI\User\Music\Scores\", true)]
    [InlineData(@"D:\BetterGI\User\Music\Scores2\song.json", @"D:\BetterGI\User\Music\Scores", false)]
    [InlineData(@"D:\BetterGI\User\Music\Scores\..\outside.json", @"D:\BetterGI\User\Music\Scores", false)]
    [InlineData(@"D:\song.json", @"D:\", true)]
    [InlineData(@"C:\song.json", @"D:\", false)]
    [InlineData("", @"D:\BetterGI\User\Music\Scores", false)]
    [InlineData(@"D:\BetterGI\User\Music\Scores\song.json", "", false)]
    [InlineData(@"D:\BetterGI\User\Music\Scores\song.json", null, false)]
    public void IsPathWithinMusicFolder_ValidatesDirectoryBoundary(
        string filePath,
        string? rootFolder,
        bool expected)
    {
        Assert.Equal(expected, MusicPageViewModel.IsPathWithinMusicFolder(filePath, rootFolder));
    }

    [Fact]
    public void IsInternalMusicDataFile_ProtectsStateAndProfiles()
    {
        var statePath = Global.Absolute(@"User\Music\music-state.json");
        var profilesPath = Global.Absolute(@"User\Music\instrument-profiles.json");
        var normalScore = Global.Absolute(@"User\Music\Scores\test.json");

        Assert.True(MusicPageViewModel.IsInternalMusicDataFile(statePath));
        Assert.True(MusicPageViewModel.IsInternalMusicDataFile(profilesPath));
        Assert.False(MusicPageViewModel.IsInternalMusicDataFile(normalScore));
    }
}
