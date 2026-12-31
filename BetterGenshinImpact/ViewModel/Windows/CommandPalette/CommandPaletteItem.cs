using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Wpf.Ui.Controls;

namespace BetterGenshinImpact.ViewModel.Windows.CommandPalette;

/// <summary>“快速查找”中的一条，文字为当前界面语言。</summary>
public sealed class CommandPaletteItem : ObservableObject
{
    /// <summary>选中后执行的操作。</summary>
    private readonly Func<Task> _execute;

    /// <summary>创建条目，并把名称中匹配的部分单独取出来加粗。</summary>
    /// <param name="icon">图标</param>
    /// <param name="title">名称</param>
    /// <param name="query">用户输入</param>
    /// <param name="location">所在位置或类别</param>
    /// <param name="reason">名称里看不出来的匹配原因，没有时为空</param>
    /// <param name="execute">选中后执行的操作，此时窗口已经关闭</param>
    public CommandPaletteItem(SymbolRegular icon, string title, string query, string location, string reason, Func<Task> execute)
    {
        Icon = icon;
        Title = title;
        Location = location;
        Reason = reason;
        _execute = execute;

        var index = query.Length > 0 ? title.IndexOf(query, StringComparison.OrdinalIgnoreCase) : -1;
        TitleStart = index < 0 ? title : title[..index];
        TitleMatch = index < 0 ? string.Empty : title.Substring(index, query.Length);
        TitleEnd = index < 0 ? string.Empty : title[(index + query.Length)..];
    }

    /// <summary>图标。</summary>
    public SymbolRegular Icon { get; }

    /// <summary>完整名称，供读屏软件使用。</summary>
    public string Title { get; }

    /// <summary>名称中匹配部分之前的文字。</summary>
    public string TitleStart { get; }

    /// <summary>名称中匹配的文字。</summary>
    public string TitleMatch { get; }

    /// <summary>名称中匹配部分之后的文字。</summary>
    public string TitleEnd { get; }

    /// <summary>所在位置或类别，例如“实时触发 › 自动剧情”。</summary>
    public string Location { get; }

    /// <summary>为什么会找到它，名称本身匹配时为空。</summary>
    public string Reason { get; }

    /// <summary>执行选中后的操作。</summary>
    public Task ExecuteAsync() => _execute();
}
