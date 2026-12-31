using BetterGenshinImpact.Service.I18n;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using BetterGenshinImpact.Pulonia.QuickRun;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Pages.QuickRun;

/// <summary>右侧滑出面板的公共部分：标题、保存状态和“运行”。</summary>
public abstract partial class QuickRunPanelViewModel : ObservableObject
{
    /// <summary>标题。</summary>
    public string Title { get; }

    /// <summary>标题下的说明。</summary>
    public string Subtitle { get; }

    /// <summary>色块文字。</summary>
    public string TileText => QuickRunText.GetTileText(Title);

    /// <summary>色块种类键。</summary>
    public string TileKind { get; }

    /// <summary>图标地址；不是某个条目的面板时为 null。</summary>
    public string? TileIcon { get; }

    /// <summary>需要这个材料的角色，点击后打开角色页；不是某个条目的面板时为空。</summary>
    public IReadOnlyList<string> Users { get; } = [];

    /// <summary>是否列出角色。</summary>
    public bool HasUsers => Users.Count > 0;

    /// <summary>保存或检查失败的原因；没有问题时为空。</summary>
    [ObservableProperty] private string _message = string.Empty;

    /// <summary>运行按钮的处理方法，由页面提供。</summary>
    private readonly Func<Task>? _run;

    /// <summary>依次执行的保存；连续修改时不会乱序。</summary>
    private Task _pendingSave = Task.CompletedTask;

    /// <summary>为条目建立面板。</summary>
    /// <param name="item">条目。</param>
    /// <param name="run">运行按钮的处理方法。</param>
    /// <param name="users">需要这个材料的角色。</param>
    protected QuickRunPanelViewModel(QuickRunItem item, Func<Task> run, IReadOnlyList<string> users)
        : this(item.Name, QuickRunText.DescribeSource(item), QuickRunText.GetTileKind(item.Kind))
    {
        TileIcon = item.Icon;
        Users = users;
        _run = run;
    }

    /// <summary>建立面板。</summary>
    /// <param name="title">标题。</param>
    /// <param name="subtitle">标题下的说明。</param>
    /// <param name="tileKind">色块种类键。</param>
    protected QuickRunPanelViewModel(string title, string subtitle, string tileKind)
    {
        Title = title;
        Subtitle = subtitle;
        TileKind = tileKind;
    }

    /// <summary>等待修改保存完毕后运行。</summary>
    [RelayCommand]
    private async Task RunAsync()
    {
        await _pendingSave;
        if (Message.Length == 0 && _run is not null) await _run();
    }

    /// <summary>立即保存一次修改；失败时在面板中说明原因，不影响继续编辑。</summary>
    /// <param name="save">保存方法。</param>
    /// <returns>本次保存完成的任务，不会抛出异常。</returns>
    protected Task SaveAsync(Func<Task> save) => _pendingSave = SaveAfterAsync(_pendingSave, save);

    /// <summary>等待前一次保存结束后保存。</summary>
    private async Task SaveAfterAsync(Task previous, Func<Task> save)
    {
        await previous;
        try
        {
            await save();
            Message = string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Message = I18nService.Instance.Translate("没有保存：") + ex.Message;
        }
    }
}
