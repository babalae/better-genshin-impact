using System.Runtime.ExceptionServices;
using System.Text;
using System.Windows;
using System.Windows.Documents;
using BetterGenshinImpact.View.Controls.Markdown;
using WpfTable = System.Windows.Documents.Table;

namespace BetterGenshinImpact.UnitTest.ViewTests;

/// <summary>Markdown 的显示效果，重点是中文内容和对话回复。</summary>
public class MarkdownRenderTests
{
    /// <summary>用“~”表示的范围原样显示，不会被当成下标；两个“~”仍是删除线。</summary>
    [Theory]
    [InlineData(MarkdownProfile.Enhanced)]
    [InlineData(MarkdownProfile.Gfm)]
    public void Tilde_ShouldStayAsText(MarkdownProfile profile) => RunSta(() =>
    {
        var document = Render("R、G 为 200~255，B 为 0~100，~~作废~~", profile, MarkdownLayout.Document);

        var paragraph = Assert.IsType<Paragraph>(document.Blocks.FirstBlock);
        Assert.Equal("R、G 为 200~255，B 为 0~100，作废", GetText(paragraph));
        Assert.Equal(TextDecorations.Strikethrough, Assert.IsType<Span>(paragraph.Inlines.LastInline).TextDecorations);
    });

    /// <summary>行内代码是普通文字，选中复制时不会丢失；正文左对齐，不会拉出大片空白。</summary>
    [Fact]
    public void InlineCode_ShouldBeSelectableText() => RunSta(() =>
    {
        var document = Render("见 `AutoFightTask.cs:733` 的说明", MarkdownProfile.Gfm, MarkdownLayout.Reply);

        Assert.Equal("见 AutoFightTask.cs:733 的说明", GetText(document.Blocks.FirstBlock));
        Assert.Equal(TextAlignment.Left, document.TextAlignment);
    });

    /// <summary>对话回复中的标题接近正文大小、没有下划线，以标题开头时上方不留空。</summary>
    [Fact]
    public void ReplyHeading_ShouldStayCloseToBody() => RunSta(() =>
    {
        var document = Render("# 结论\n\n正文", MarkdownProfile.Gfm, MarkdownLayout.Reply);

        var heading = Assert.IsType<Paragraph>(document.Blocks.FirstBlock);
        Assert.InRange(heading.FontSize, document.FontSize, 18);
        Assert.Equal(default, heading.BorderThickness);
        Assert.Equal(0, heading.Margin.Top);
    });

    /// <summary>表格按分隔行指定的方式对齐。</summary>
    [Fact]
    public void Table_ShouldFollowColumnAlignment() => RunSta(() =>
    {
        var document = Render("| 名称 | 数量 |\n| --- | ---: |\n| 绯樱绣球 | 5 |", MarkdownProfile.Gfm, MarkdownLayout.Reply);

        var row = Assert.IsType<WpfTable>(document.Blocks.FirstBlock).RowGroups[0].Rows[1];
        Assert.Equal([TextAlignment.Left, TextAlignment.Right], row.Cells.Select(cell => cell.TextAlignment));
    });

    /// <summary>解析并生成文档。</summary>
    private static FlowDocument Render(string markdown, MarkdownProfile profile, MarkdownLayout layout)
    {
        var view = new MarkdownView { Layout = layout };
        var source = new MarkdownSource(markdown, null, null, Encoding.UTF8);
        var options = new MarkdownOptions(profile, MarkdownHtmlPolicy.Disabled, false);
        var plan = MarkdownEngine.Default.CreatePlanAsync(source, options, CancellationToken.None).GetAwaiter().GetResult();
        return MarkdownEngine.Default.Render(plan, view, MarkdownImageLoader.Default, CancellationToken.None).Document;
    }

    /// <summary>取得一段内容的文字，与选中后复制的结果一致。</summary>
    private static string GetText(TextElement element) => new TextRange(element.ContentStart, element.ContentEnd).Text;

    /// <summary>在界面线程要求的单线程单元中执行。</summary>
    private static void RunSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null)
        {
            ExceptionDispatchInfo.Throw(error);
        }
    }
}
