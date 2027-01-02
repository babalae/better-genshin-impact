using BetterGenshinImpact.GameTask.AutoTrackPath;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoTrackPathTests;

/// <summary>地图区域抽屉的 OCR 候选匹配测试。</summary>
public class SwitchAreaTests
{
    /// <summary>底图地名和任务提示即使包含目标地区，也不能作为选项点击。</summary>
    [Theory]
    [InlineData("枫丹廷", "枫丹")]
    [InlineData("枫丹廷区", "枫丹")]
    [InlineData("每日委托：稻妻", "稻妻")]
    [InlineData("游逸旅闻：挪德卡莱至冬", "挪德卡莱")]
    [InlineData("游逸旅闻：挪德卡莱至冬", "至冬")]
    public void RejectsMapLabelsAndHints(string text, string area)
    {
        Assert.False(TpTask.IsSwitchAreaCandidateMatch(text, area, area));
    }

    /// <summary>本地化名称与中文回退均按归一化后的完整名称匹配，保留子地图简称。</summary>
    [Theory]
    [InlineData("「枫 丹」", "Fontaine", "枫丹", true)]
    [InlineData("SereniteaPot", "Serenitea Pot", "尘歌壶", true)]
    [InlineData("Court of Fontaine", "Fontaine", "枫丹", false)]
    [InlineData("层岩巨渊·地下矿区", "层岩巨渊", "层岩巨渊", true)]
    [InlineData("地图", "", "", false)]
    public void MatchesAreaDisplayName(string text, string localized, string area, bool expected)
    {
        Assert.Equal(expected, TpTask.IsSwitchAreaCandidateMatch(text, localized, area));
    }
}
