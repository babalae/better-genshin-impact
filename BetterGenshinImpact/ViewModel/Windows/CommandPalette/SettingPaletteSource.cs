using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.Service.SettingSearch;
using BetterGenshinImpact.View.Pages;
using Wpf.Ui;
using Wpf.Ui.Controls;

namespace BetterGenshinImpact.ViewModel.Windows.CommandPalette;

/// <summary>“快速查找”中的设置项、页面和快捷键，见 Docs/design/command-palette.md 第 4 节。</summary>
/// <param name="finder">查找和打开</param>
/// <param name="snackbar">底部提示</param>
public sealed class SettingPaletteSource(SettingFinder finder, ISnackbarService snackbar) : ICommandPaletteSource
{
    /// <summary>没有输入时列出的常找设置。</summary>
    private static readonly string[] SuggestedTitles =
        ["截图方式", "快速跳过对话文本", "黑名单模式规则", "全局通知设置", "主窗口自定义背景", "版本更新"];

    /// <summary>各页面的图标，与导航栏一致。</summary>
    private static readonly Dictionary<Type, SymbolRegular> PageIcons = new()
    {
        [typeof(HomePage)] = SymbolRegular.Play24,
        [typeof(AgentPage)] = SymbolRegular.ChatSparkle24,
        [typeof(TriggerSettingsPage)] = SymbolRegular.Timer24,
        [typeof(QuickRunPage)] = SymbolRegular.Flash24,
        [typeof(TaskSettingsPage)] = SymbolRegular.TaskListSquareLtr24,
        [typeof(PuloniaTaskPlanPage)] = SymbolRegular.BranchFork24,
        [typeof(PuloniaOneDragonPage)] = SymbolRegular.AnimalTurtle24,
        [typeof(OneDragonFlowPage)] = SymbolRegular.AnimalTurtle24,
        [typeof(ScriptControlPage)] = SymbolRegular.DeveloperBoard24,
        [typeof(JsListPage)] = SymbolRegular.DocumentJs16,
        [typeof(MapPathingPage)] = SymbolRegular.Map24,
        [typeof(KeyMouseRecordPage)] = SymbolRegular.Record24,
        [typeof(MacroSettingsPage)] = SymbolRegular.XboxController24,
        [typeof(KeyMacroPage)] = SymbolRegular.KeyboardLayoutFloat24,
        [typeof(MusicPage)] = SymbolRegular.MusicNote224,
        [typeof(GuideWindowSettingsPage)] = SymbolRegular.VideoClip24,
        [typeof(HotKeyPage)] = SymbolRegular.Flash24,
        [typeof(NotificationSettingsPage)] = SymbolRegular.Alert24,
        [typeof(PluginsPage)] = SymbolRegular.PuzzlePiece24,
        [typeof(CommonSettingsPage)] = SymbolRegular.Settings24
    };

    /// <summary>提示“设置项当前没有显示”的停留时间。</summary>
    private static readonly TimeSpan HiddenHintDuration = TimeSpan.FromSeconds(8);

    /// <inheritdoc />
    public async Task<IReadOnlyList<CommandPaletteItem>> SearchAsync(string query, int maxCount)
    {
        if (query.Length > 0)
        {
            return (await finder.SearchAsync(query, maxCount)).Select(match => CreateItem(match, query)).ToArray();
        }

        // 没有输入时列出常找的设置
        var entries = await finder.LoadAsync();
        return SuggestedTitles.Select(title => CreateItem(new SettingSearchMatch(entries.First(entry => entry.Title == title), null, false), query)).ToArray();
    }

    /// <summary>生成显示的条目。</summary>
    private CommandPaletteItem CreateItem(SettingSearchMatch match, string query)
    {
        var translate = I18nService.Instance.Translate;
        var entry = match.Entry;
        var location = entry.Kind == SettingSearchEntryKind.Page
            ? I18nService.Instance.Translate("打开页面")
            : string.Join(" › ", entry.Path.Take(entry.Path.Count - 1).Prepend(entry.PageTitle).Select(translate));
        var reason = match.Keyword is { } keyword ? string.Format(I18nService.Instance.Translate("相关：{0}"), keyword)
            : match.IsDescriptionMatch ? translate(entry.Description)
            : string.Empty;
        return new CommandPaletteItem(PageIcons[entry.PageType], translate(entry.Title), query, location, reason, () => OpenAsync(entry));
    }

    /// <summary>打开条目所在的页面；设置项会定位并高亮。</summary>
    private async Task OpenAsync(SettingSearchEntry entry)
    {
        if (await finder.OpenAsync(entry) == SettingNavigationResult.Hidden) ShowHiddenHint(entry);
    }

    /// <summary>说明设置项为什么没有出现。</summary>
    private void ShowHiddenHint(SettingSearchEntry entry)
    {
        var card = entry.Path.Count > 1 ? entry.Path[^2] : entry.PageTitle;
        snackbar.Show(
            string.Format(I18nService.Instance.Translate("“{0}”现在没有显示"), I18nService.Instance.Translate(entry.Title)),
            string.Format(I18nService.Instance.Translate("需要先调整「{0}」里的其他选项，它才会出现。"), I18nService.Instance.Translate(card)),
            ControlAppearance.Info, null, HiddenHintDuration);
    }
}
