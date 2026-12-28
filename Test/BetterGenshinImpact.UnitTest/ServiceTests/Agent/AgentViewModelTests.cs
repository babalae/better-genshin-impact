using System.Globalization;
using BetterGenshinImpact.Service.Agent;
using BetterGenshinImpact.View.Converters;
using BetterGenshinImpact.ViewModel.Pages.Agent;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Agent;

/// <summary>AI 助手页的状态和显示转换。</summary>
public class AgentViewModelTests
{
    /// <summary>回复中的图片一律变成链接，不会自动联网加载。</summary>
    [Theory]
    [InlineData("看![图](https://a.com/x.png)", "看[图](https://a.com/x.png)")]
    [InlineData("!!![图](https://a.com/x.png)", "[图](https://a.com/x.png)")]
    [InlineData("完成！[说明](https://a.com)", "完成！[说明](https://a.com)")]
    public void Images_ShouldBecomeLinks(string markdown, string expected)
        => Assert.Equal(expected, new MarkdownWithoutImagesConverter().Convert(markdown, typeof(string), null, CultureInfo.InvariantCulture));

    /// <summary>修改连接内容后，之前的测试结果作废，必须重新测试才能保存。</summary>
    [Fact]
    public void ChangingConnection_ShouldClearTest()
    {
        using var environment = new AgentTestEnvironment();
        var connection = new AgentConnectionViewModel(new AgentConnectionService(environment.Config));
        connection.Test = new AgentConnectionTest(TimeSpan.FromSeconds(1), true, true);

        connection.Model = "other-model";

        Assert.Null(connection.Test);
    }

    /// <summary>切换模式后，菜单中的标记和按钮上的名称随之改变。</summary>
    [Fact]
    public async Task Mode_ShouldUpdateMenu()
    {
        using var environment = new AgentTestEnvironment();
        var chat = new AgentChatViewModel(environment.Service, environment.Config);
        var changed = new List<string?>();
        chat.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        await chat.SetModeCommand.ExecuteAsync(AgentPermissionMode.Auto);

        Assert.Equal(AgentPermissionMode.Auto, chat.CurrentMode.Mode);
        Assert.Single(chat.Modes, option => option.IsSelected);
        Assert.Contains(nameof(AgentChatViewModel.CurrentMode), changed);

    }

    /// <summary>没有连接模型时先显示连接表单，并且不能返回对话。</summary>
    [Fact]
    public void FirstUse_ShouldShowConnection()
    {
        using var environment = new AgentTestEnvironment();
        environment.Config.AgentConfig.Model = string.Empty;

        var page = new AgentPageViewModel(environment.Service, new AgentChatViewModel(environment.Service, environment.Config),
            new AgentConnectionViewModel(new AgentConnectionService(environment.Config)), environment.Config);

        Assert.Equal(AgentPageSection.Connection, page.Section);
        Assert.False(page.CanReturn);
    }
}
