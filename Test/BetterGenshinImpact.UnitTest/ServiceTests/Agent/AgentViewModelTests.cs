using System.Globalization;
using BetterGenshinImpact.View.Converters;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Agent;

/// <summary>AI 助手页的显示转换。</summary>
public class AgentViewModelTests
{
    /// <summary>回复中的图片一律变成链接，不会自动联网加载。</summary>
    [Theory]
    [InlineData("看![图](https://a.com/x.png)", "看[图](https://a.com/x.png)")]
    [InlineData("!!![图](https://a.com/x.png)", "[图](https://a.com/x.png)")]
    [InlineData("完成！[说明](https://a.com)", "完成！[说明](https://a.com)")]
    public void Images_ShouldBecomeLinks(string markdown, string expected)
        => Assert.Equal(expected, new MarkdownWithoutImagesConverter().Convert(markdown, typeof(string), null, CultureInfo.InvariantCulture));
}
