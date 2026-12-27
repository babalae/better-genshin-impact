using System.Collections.ObjectModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Model;
using BetterGenshinImpact.Service.SettingSearch;
using BetterGenshinImpact.View.Pages;
using BetterGenshinImpact.ViewModel.Pages;
using BetterGenshinImpact.ViewModel.Windows.CommandPalette;
using Microsoft.Extensions.Logging.Abstractions;
using Wpf.Ui;
using Wpf.Ui.Controls;

namespace BetterGenshinImpact.UnitTest.ViewModelTests;

/// <summary>“快速查找”的交互，以及设置项来源的打开方式。</summary>
public class CommandPaletteViewModelTests
{
    /// <summary>记录跳转请求的导航。</summary>
    private readonly FakeNavigator _navigator = new();

    /// <summary>记录提示文字。</summary>
    private readonly FakeSnackbar _snackbar = new();

    /// <summary>快捷键页，只有一个功能。</summary>
    private readonly HotKeyPageViewModel _hotKeyPage = CreateHotKeyPage();

    /// <summary>窗口被请求关闭的次数。</summary>
    private int _closeCount;

    /// <summary>快捷键默认不绑定。</summary>
    [Fact]
    public void HotKey_IsEmptyByDefault() => Assert.Equal(string.Empty, new HotKeyConfig().CommandPaletteHotkey);

    /// <summary>没有输入时列出常找的设置。</summary>
    [Fact]
    public async Task Refresh_ShowsSuggestions()
    {
        var palette = CreatePalette();
        await palette.RefreshCommand.ExecuteAsync(null);

        Assert.True(palette.IsSuggesting);
        Assert.Equal(6, palette.Items.Count);
        Assert.Equal("截图模式", palette.SelectedItem!.Title);
    }

    /// <summary>输入后选中第一条，标出匹配的字，给出位置。</summary>
    [Fact]
    public async Task Query_ShowsHighlightedItems()
    {
        var palette = await SearchAsync("对话文本");

        var item = palette.SelectedItem!;
        Assert.False(palette.IsSuggesting);
        Assert.Equal(("快速跳过", "对话文本", ""), (item.TitleStart, item.TitleMatch, item.TitleEnd));
        Assert.Equal("实时触发 › 自动剧情", item.Location);
    }

    /// <summary>方向键循环选择；Enter 关闭窗口并跳转，保留输入的文字。</summary>
    [Fact]
    public async Task MoveAndActivate_NavigatesToSelection()
    {
        var palette = await SearchAsync("战斗策略");
        palette.MoveSelectionCommand.Execute("-1");
        Assert.Same(palette.Items[^1], palette.SelectedItem);
        palette.MoveSelectionCommand.Execute("1");
        palette.MoveSelectionCommand.Execute("1");
        Assert.Same(palette.Items[1], palette.SelectedItem);

        await palette.ActivateCommand.ExecuteAsync(null);

        Assert.Equal("选择战斗策略", _navigator.Entry!.Title);
        Assert.Equal(1, _closeCount);
        Assert.Equal("战斗策略", palette.Query);
        Assert.Empty(_snackbar.Messages);
    }

    /// <summary>设置项没有显示时说明原因。</summary>
    [Fact]
    public async Task Activate_WhenHidden_ShowsHint()
    {
        _navigator.Result = SettingNavigationResult.Hidden;
        var palette = await SearchAsync("滚轮拾取");

        await palette.ActivateCommand.ExecuteAsync(null);

        Assert.Contains("自动拾取", Assert.Single(_snackbar.Messages));
    }

    /// <summary>页面直接打开；快捷键打开快捷键页并填入筛选文字。</summary>
    [Fact]
    public async Task Activate_OpensPageAndHotKey()
    {
        var palette = await SearchAsync("任务计划");
        await palette.ActivateCommand.ExecuteAsync(null);
        Assert.Equal(typeof(PuloniaTaskPlanPage), _navigator.PageType);

        palette = await SearchAsync("测试热键功能");
        await palette.ActivateCommand.ExecuteAsync(null);
        Assert.Equal(typeof(HotKeyPage), _navigator.PageType);
        Assert.Equal("测试热键功能", _hotKeyPage.FilterText);
    }

    /// <summary>没有结果时，Enter 不做任何事，窗口也不关闭。</summary>
    [Fact]
    public async Task Activate_WithoutItems_DoesNothing()
    {
        var palette = CreatePalette();
        palette.Query = "qwxz";
        await WaitAsync(() => palette.IsEmpty);

        await palette.ActivateCommand.ExecuteAsync(null);

        Assert.Null(_navigator.Entry);
        Assert.Equal(0, _closeCount);
    }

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

    /// <summary>创建并搜索，等待结果出现。</summary>
    private async Task<CommandPaletteViewModel> SearchAsync(string query)
    {
        var palette = CreatePalette();
        palette.Query = query;
        await WaitAsync(() => palette.Items.Count > 0);
        return palette;
    }

    /// <summary>创建只含设置项来源的“快速查找”。</summary>
    private CommandPaletteViewModel CreatePalette()
    {
        var palette = new CommandPaletteViewModel([new SettingPaletteSource(_navigator, _snackbar, () => _hotKeyPage)],
            null!, () => throw new InvalidOperationException(), NullLogger<CommandPaletteViewModel>.Instance);
        palette.CloseRequested += (_, _) => _closeCount++;
        return palette;
    }

    /// <summary>等待后台读取完成。</summary>
    private static async Task WaitAsync(Func<bool> condition)
    {
        for (var index = 0; index < 200 && !condition(); index++) await Task.Delay(20);
        Assert.True(condition());
    }

    /// <summary>快捷键页的构造函数会注册系统热键，测试中跳过构造，只填入功能列表。</summary>
    private static HotKeyPageViewModel CreateHotKeyPage()
    {
        var page = (HotKeyPageViewModel)RuntimeHelpers.GetUninitializedObject(typeof(HotKeyPageViewModel));
        typeof(HotKeyPageViewModel).GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
            .Single(field => field.FieldType == typeof(ObservableCollection<HotKeySettingModel>))
            .SetValue(page, new ObservableCollection<HotKeySettingModel> { new("测试热键功能", "", "", "KeyboardMonitor", null) });
        return page;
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

    /// <summary>只记录请求。</summary>
    private sealed class FakeNavigator : ISettingNavigator
    {
        /// <summary>定位时返回的结果。</summary>
        public SettingNavigationResult Result { get; set; } = SettingNavigationResult.Located;

        /// <summary>最近一次要定位的条目。</summary>
        public SettingSearchEntry? Entry { get; private set; }

        /// <summary>最近一次只打开的页面。</summary>
        public Type? PageType { get; private set; }

        /// <inheritdoc />
        public void OpenPage(Type pageType) => PageType = pageType;

        /// <inheritdoc />
        public Task<SettingNavigationResult> NavigateAsync(SettingSearchEntry entry)
        {
            Entry = entry;
            return Task.FromResult(Result);
        }
    }

    /// <summary>只记录提示内容。</summary>
    private sealed class FakeSnackbar : ISnackbarService
    {
        /// <summary>显示过的提示正文。</summary>
        public List<string> Messages { get; } = [];

        /// <inheritdoc />
        public TimeSpan DefaultTimeOut { get; set; }

        /// <inheritdoc />
        public void SetSnackbarPresenter(SnackbarPresenter contentPresenter) { }

        /// <inheritdoc />
        public SnackbarPresenter? GetSnackbarPresenter() => null;

        /// <inheritdoc />
        public void Show(string title, string message, ControlAppearance appearance, IconElement? icon, TimeSpan timeout) => Messages.Add(message);
    }
}
