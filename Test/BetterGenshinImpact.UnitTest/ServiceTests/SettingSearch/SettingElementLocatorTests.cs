using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Markup;
using System.Xml.Linq;
using BetterGenshinImpact.Service.SettingSearch;
using BetterGenshinImpact.View.SettingSearch;
using Wpf.Ui.Controls;

namespace BetterGenshinImpact.UnitTest.ServiceTests.SettingSearch;

/// <summary>从 XAML 提取的设置项，能在由同一份 XAML 创建的控件中找到。</summary>
public class SettingElementLocatorTests
{
    /// <summary>包含现有写法的页面：独立卡片、折叠卡片、嵌套卡片、同名行、多语言文字和表情文字。</summary>
    private const string PageXaml = """
        <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:ui="http://schemas.lepo.co/wpfui/2022/xaml"
                    xmlns:emoji="clr-namespace:Emoji.Wpf;assembly=Emoji.Wpf"
                    xmlns:i18n="clr-namespace:BetterGenshinImpact.Service.I18n;assembly=BetterGI">
            <ui:CardControl x:Name="Single">
                <ui:CardControl.Header><Grid><ui:TextBlock Text="独立卡片" /></Grid></ui:CardControl.Header>
                <ui:ToggleSwitch />
            </ui:CardControl>
            <ui:CardExpander x:Name="Outer">
                <ui:CardExpander.Header>
                    <Grid><ui:TextBlock Text="{i18n:T 外层卡片}" /><ui:TextBlock Text="外层说明" /><ui:ToggleSwitch /></Grid>
                </ui:CardExpander.Header>
                <StackPanel>
                    <Grid x:Name="HiddenRow" Visibility="Collapsed"><ui:TextBlock Text="同名" /><ui:ToggleSwitch /></Grid>
                    <Grid x:Name="VisibleRow"><ui:TextBlock Text="同名" /><ui:ToggleSwitch /></Grid>
                    <Grid x:Name="EmojiRow"><emoji:TextBlock Text="{i18n:T 表情文字}" /><StackPanel><ui:ToggleSwitch /></StackPanel></Grid>
                    <ui:CardExpander x:Name="Inner">
                        <ui:CardExpander.Header><ui:TextBlock Text="内层卡片" /></ui:CardExpander.Header>
                        <Grid x:Name="InnerRow"><ui:TextBlock Text="内层设置" /><ComboBox /></Grid>
                    </ui:CardExpander>
                </StackPanel>
            </ui:CardExpander>
        </StackPanel>
        """;

    /// <summary>逐条提取、逐条定位，得到预期的控件；同名时取显示的那一个。</summary>
    [Fact]
    public void Find_LocatesEveryExtractedItem() => RunSta(() =>
    {
        var page = (FrameworkElement)XamlReader.Parse(PageXaml);
        var names = SettingXamlReader.Read(XElement.Parse(PageXaml), _ => null)
            .Select(item => new SettingSearchEntry(item.IsCard ? SettingSearchEntryKind.Card : SettingSearchEntryKind.Row,
                typeof(object), string.Empty, item.Path, item.Description, item.Keywords))
            .Select(entry => ((FrameworkElement)SettingElementLocator.Find(page, entry)!.Element).Name);

        Assert.Equal(["Single", "Outer", "VisibleRow", "VisibleRow", "EmojiRow", "Inner", "InnerRow"], names);
    });

    /// <summary>返回的节点带有全部外层卡片，供展开使用；找不到时返回 null。</summary>
    [Fact]
    public void Find_ReturnsOuterCardsAndNullWhenMissing() => RunSta(() =>
    {
        var page = (FrameworkElement)XamlReader.Parse(PageXaml);
        var row = SettingElementLocator.Find(page, CreateRow("外层卡片", "内层卡片", "内层设置"))!;

        Assert.Equal(["Inner", "Outer"], row.Ancestors().Select(node => node.Element).OfType<CardExpander>().Select(card => card.Name));
        Assert.Null(SettingElementLocator.Find(page, CreateRow("外层卡片", "内层设置")));
        Assert.Null(SettingElementLocator.Find(page, CreateRow("不存在", "内层设置")));
    });

    /// <summary>创建行条目。</summary>
    private static SettingSearchEntry CreateRow(params string[] path)
        => new(SettingSearchEntryKind.Row, typeof(object), string.Empty, path, string.Empty, []);

    /// <summary>在 STA 线程运行，并把异常带回测试线程。</summary>
    private static void RunSta(Action action)
    {
        Exception? exception = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception error) { exception = error; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (exception is not null) ExceptionDispatchInfo.Capture(exception).Throw();
    }
}
