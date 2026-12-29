using BetterGenshinImpact.ViewModel.Windows.CommandPalette;
using Microsoft.Extensions.Logging.Abstractions;
using Wpf.Ui.Controls;

namespace BetterGenshinImpact.UnitTest.ViewModelTests;

/// <summary>“快速查找”的搜索时序。</summary>
public class CommandPaletteViewModelTests
{
    /// <summary>较早的搜索后完成时，不覆盖最后一次输入的结果。</summary>
    [Fact]
    public async Task Query_KeepsLatestResult()
    {
        var source = new DelayedSource();
        var palette = new CommandPaletteViewModel([source], null!, null!, NullLogger<CommandPaletteViewModel>.Instance);
        palette.Query = "旧";
        palette.Query = "新";

        source.Complete("新");
        await WaitAsync(() => palette.Items.Count > 0);
        source.Complete("旧");
        await Task.Delay(50);

        Assert.Equal("新", Assert.Single(palette.Items).Title);
    }

    /// <summary>等待后台读取完成。</summary>
    private static async Task WaitAsync(Func<bool> condition)
    {
        for (var index = 0; index < 200 && !condition(); index++) await Task.Delay(20);
        Assert.True(condition());
    }

    /// <summary>由测试决定何时返回结果的来源。</summary>
    private sealed class DelayedSource : ICommandPaletteSource
    {
        /// <summary>各次搜索的等待任务。</summary>
        private readonly Dictionary<string, TaskCompletionSource<IReadOnlyList<CommandPaletteItem>>> _pending = [];

        /// <inheritdoc />
        public Task<IReadOnlyList<CommandPaletteItem>> SearchAsync(string query, int maxCount) => (_pending[query] = new()).Task;

        /// <summary>完成一次搜索，返回与输入同名的一条。</summary>
        public void Complete(string query)
            => _pending[query].SetResult([new CommandPaletteItem(SymbolRegular.Search24, query, query, "", "", () => Task.CompletedTask)]);
    }
}
