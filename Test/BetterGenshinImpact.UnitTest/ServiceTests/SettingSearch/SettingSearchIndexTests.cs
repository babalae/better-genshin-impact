using System.Xml.Linq;
using BetterGenshinImpact.Service.SettingSearch;
using BetterGenshinImpact.View.Pages;

namespace BetterGenshinImpact.UnitTest.ServiceTests.SettingSearch;

/// <summary>设置搜索：从真实设置页的 XAML 提取设置项，以及匹配和排序。</summary>
public class SettingSearchIndexTests
{
    /// <summary>全部条目，读取一次供各测试共用。</summary>
    private static readonly IReadOnlyList<SettingSearchEntry> Entries = SettingSearchIndex.Load();

    /// <summary>中文界面的匹配器。</summary>
    private static readonly SettingSearchMatcher Matcher = new(Entries, text => text);

    /// <summary>每个设置页都能提取到设置项；页面改用新的写法导致大量漏提取时，这里会失败。</summary>
    [Theory]
    [InlineData(typeof(HomePage), 14)]
    [InlineData(typeof(TriggerSettingsPage), 45)]
    [InlineData(typeof(TaskSettingsPage), 110)]
    [InlineData(typeof(MacroSettingsPage), 17)]
    [InlineData(typeof(GuideWindowSettingsPage), 40)]
    [InlineData(typeof(NotificationSettingsPage), 85)]
    [InlineData(typeof(CommonSettingsPage), 55)]
    public void Load_ExtractsSettingsFromEveryPage(Type pageType, int minimum)
        => Assert.True(Entries.Count(entry => entry.PageType == pageType) >= minimum);

    /// <summary>内嵌视图里的设置项也能提取，并带有外层卡片的名称。</summary>
    [Fact]
    public void Load_IncludesEmbeddedViews()
    {
        Assert.Contains(Entries, entry => entry.PageType == typeof(CommonSettingsPage) && entry.Path is ["网络与代理", _, ..]);
        Assert.Contains(Entries, entry => entry.PageType == typeof(TriggerSettingsPage) && entry.Title.Contains("配音"));
    }

    /// <summary>写在 XAML 上的常用说法都被读到；写在识别不到的文字上时数量会对不上。</summary>
    [Fact]
    public void Load_ReadsEveryKeyword()
    {
        var assembly = typeof(SettingSearchIndex).Assembly;
        var expected = assembly.GetManifestResourceNames().Where(name => name.StartsWith("SettingSearch.")).Sum(name =>
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            return XDocument.Load(stream).Descendants().Attributes().Count(attribute => attribute.Name.LocalName == "SettingSearch.Keywords");
        });

        Assert.True(expected > 0);
        Assert.Equal(expected, Entries.Count(entry => entry.Keywords.Count > 0));
    }

    /// <summary>用户的说法能找到对应的设置，并排在第一条。</summary>
    [Theory]
    [InlineData("背景图", "背景图片")]
    [InlineData("换背景", "主窗口自定义背景")]
    [InlineData("梯子", "网络与代理")]
    [InlineData("代理", "网络与代理")]
    [InlineData("黑屏", "截图模式")]
    [InlineData("找不到游戏", "截图模式")]
    [InlineData("英文", "软件UI语言")]
    [InlineData("跳过剧情", "快速跳过对话文本")]
    [InlineData("剧情跳过", "快速跳过对话文本")]
    [InlineData("捡东西", "自动拾取")]
    [InlineData("拾取", "自动拾取")]
    [InlineData("不想捡", "黑名单模式规则")]
    [InlineData("体力", "树脂使用")]
    [InlineData("秘境 队伍", "自动切换到指定队伍")]
    [InlineData("邮件", "启用邮箱通知")]
    [InlineData("推送", "全局通知设置")]
    [InlineData("最小化", "退出时最小化到系统托盘")]
    [InlineData("改键", "按键绑定设置")]
    [InlineData("月卡", "自动进入游戏")]
    [InlineData("狗粮", "自动分解圣遗物")]
    [InlineData("砍树", "自动伐木")]
    [InlineData("音乐", "自动千音雅集")]
    [InlineData("ＯＣＲ", "OCR 配置")]
    [InlineData("cookie", "cookie")]
    [InlineData("任务计划", "任务计划")]
    public void Search_FindsSettingByUserWording(string query, string expected)
        => Assert.Equal(expected, Matcher.Search(query, 30).First().Entry.Title);

    /// <summary>同名设置各自列出，并能区分属于哪个任务。</summary>
    [Fact]
    public void Search_KeepsSettingsWithSameName()
    {
        var results = Matcher.Search("战斗策略", 30).Where(match => match.Entry.Title == "选择战斗策略").ToArray();
        Assert.True(results.Length >= 5);
        Assert.Equal(results.Length, results.Select(match => match.Entry.Path[0]).Distinct().Count());
    }

    /// <summary>说明匹配原因：常用说法、说明文字，名称本身匹配时不说明。</summary>
    [Fact]
    public void Search_ExplainsMatch()
    {
        Assert.Equal("砍树", Matcher.Search("砍树", 1)[0].Keyword);
        Assert.Equal((null, false), Explain(Matcher.Search("自动伐木", 1)[0]));
        Assert.Equal((null, true), Explain(Matcher.Search("便携营养袋回复", 1)[0]));

        static (string?, bool) Explain(SettingSearchMatch match) => (match.Keyword, match.IsDescriptionMatch);
    }

    /// <summary>界面语言不是中文时，译文和中文原文都能搜到。</summary>
    [Fact]
    public void Search_MatchesTranslationAndSource()
    {
        var matcher = new SettingSearchMatcher(Entries, text => text == "自动伐木" ? "Auto Woodcutting" : text);
        Assert.Equal("自动伐木", matcher.Search("woodcutting", 5)[0].Entry.Title);
        Assert.Equal("自动伐木", matcher.Search("自动伐木", 5)[0].Entry.Title);
    }

    /// <summary>空白、标点和无关文字没有结果，结果数量不超过上限。</summary>
    [Fact]
    public void Search_HandlesEmptyAndUnknownInput()
    {
        Assert.Empty(Matcher.Search("  ", 30));
        Assert.Empty(Matcher.Search("？！", 30));
        Assert.Empty(Matcher.Search("qwxz", 30));
        Assert.Equal(3, Matcher.Search("通知", 3).Count);
    }
}
