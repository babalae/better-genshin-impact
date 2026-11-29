using BetterGenshinImpact.GameTask.AutoCombo.ComboPersist;
using BetterGenshinImpact.GameTask.AutoCombo.ComboRun;
using BetterGenshinImpact.Helpers;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace BetterGenshinImpact.ViewModel.Controls.CombatStrategy;

/// <summary>
/// 已保存连招树的一个列表项。
/// 交互回调由列表注入（与 <see cref="ComboCategoryViewModel"/> 的选择回调同一模式），
/// 列表项本身不持有共享状态
/// </summary>
public partial class ComboTreeItemViewModel : ObservableObject
{
    private readonly Action<ComboTreeItemViewModel> _select;
    private readonly Action<ComboTreeItemViewModel> _delete;

    /// <summary>由列表项摘要构造</summary>
    public ComboTreeItemViewModel(
        ComboTreeSummary summary,
        bool isSelected,
        Action<ComboTreeItemViewModel> select,
        Action<ComboTreeItemViewModel> delete)
    {
        Id = summary.Id;
        Name = summary.Name;
        TeamDisplayName = summary.TeamDisplayName;
        BuiltAt = summary.BuiltAt;
        NodeCount = summary.MainNodeCount;
        HasFallback = summary.HasFallback;
        _isSelected = isSelected;
        _select = select;
        _delete = delete;
    }

    /// <summary>稳定标识，对应磁盘文件名</summary>
    public string Id { get; }

    /// <summary>显示名</summary>
    public string Name { get; }

    /// <summary>队伍显示名（按建树时的队伍顺序）</summary>
    public string TeamDisplayName { get; }

    /// <summary>建树时间</summary>
    public DateTimeOffset BuiltAt { get; }

    /// <summary>主树节点数</summary>
    public int NodeCount { get; }

    /// <summary>是否带兜底树</summary>
    public bool HasFallback { get; }

    /// <summary>是否为当前选中的树</summary>
    [ObservableProperty]
    private bool _isSelected;

    /// <summary>副标题：节点数、建树时间，缺少兜底树时补一句提示</summary>
    public string DetailText => $"{NodeCount} 节点 · {BuiltAt:MM-dd HH:mm}" + (HasFallback ? "" : " · 无兜底");

    /// <summary>完整信息，鼠标悬停时显示</summary>
    public string ToolTipText =>
        $"{Name}\n队伍：{TeamDisplayName}\n建树：{BuiltAt:yyyy-MM-dd HH:mm}\n节点：{NodeCount}"
        + (HasFallback ? "" : "\n该树没有兜底树，技能全部不可用时会退回单次普攻");

    /// <summary>选中这棵树</summary>
    [RelayCommand]
    private void Select() => _select(this);

    /// <summary>删除这棵树（移入回收站）</summary>
    [RelayCommand]
    private void Delete() => _delete(this);
}

/// <summary>按配队分组的连招树</summary>
public sealed class ComboTreeGroupViewModel
{
    /// <summary>由队伍名与组内树构造</summary>
    public ComboTreeGroupViewModel(string teamDisplayName, IReadOnlyList<ComboTreeItemViewModel> trees)
    {
        TeamDisplayName = teamDisplayName;
        Trees = trees;
        CountText = trees.Count.ToString();
    }

    /// <summary>队伍显示名，作为分组标题</summary>
    public string TeamDisplayName { get; }

    /// <summary>组内已保存的树</summary>
    public IReadOnlyList<ComboTreeItemViewModel> Trees { get; }

    /// <summary>组内数量</summary>
    public string CountText { get; }
}

/// <summary>
/// 已保存连招树的共享列表。
/// <para>
/// 策略选择器与任务设置页共用同一实例：两处同时打开时选中状态一致，
/// 且建树落盘后由 <see cref="AutoComboRuntime.TreesChanged"/> 统一刷新，界面不需要各自轮询。
/// </para>
/// <para>
/// 列表只读磁盘上的 <c>User/AutoCombo/Trees</c>，不依赖游戏与模型，任何线程都可安全调用
/// <see cref="Refresh"/>。
/// </para>
/// </summary>
public partial class ComboTreeLibraryViewModel : ObservableObject
{
    /// <summary>全局唯一实例</summary>
    public static ComboTreeLibraryViewModel Instance { get; } = new();

    /// <summary>按配队分组的树列表</summary>
    public ObservableCollection<ComboTreeGroupViewModel> Groups { get; } = [];

    /// <summary>是否一棵都没有</summary>
    [ObservableProperty]
    private bool _isEmpty = true;

    /// <summary>列表状态摘要</summary>
    [ObservableProperty]
    private string _statusText = "";

    /// <summary>最近一次建树落盘结果或操作错误，为空则不显示</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    private string? _noticeText;

    /// <summary>提示是否为错误（决定文字颜色）</summary>
    [ObservableProperty]
    private bool _noticeIsError;

    /// <summary>是否显示提示行</summary>
    public bool HasNotice => !string.IsNullOrEmpty(NoticeText);

    private ComboTreeLibraryViewModel()
    {
        Refresh();
        AutoComboRuntime.TreesChanged += Refresh;
    }

    /// <summary>重新读取磁盘上的全部连招树（可在任意线程调用）</summary>
    public void Refresh() => UIDispatcherHelper.Invoke(RefreshCore);

    private void RefreshCore()
    {
        var selectedId = AutoComboRuntime.SelectedTreeId;
        var groups = new List<ComboTreeGroupViewModel>();
        string? loadError = null;
        try
        {
            foreach (var group in AutoComboRuntime.Store.GroupByTeam())
            {
                groups.Add(new ComboTreeGroupViewModel(
                    group.TeamDisplayName,
                    [.. group.Trees.Select(s => new ComboTreeItemViewModel(s, s.Id == selectedId, SelectItem, DeleteItem))]));
            }
        }
        catch (Exception e)
        {
            loadError = "读取连招树失败：" + e.Message;
        }

        Groups.Clear();
        foreach (var group in groups)
        {
            Groups.Add(group);
        }

        var count = groups.Sum(g => g.Trees.Count);
        IsEmpty = count == 0;
        StatusText = count == 0
            ? "还没有保存过连招树。先在“自动连招”里完成一次建树，成功后会出现在这里。"
            : $"共 {count} 棵，按配队分组；选中的那棵会在开战时从本地加载，不调用任何模型。";

        if (loadError is not null)
        {
            // 读取失败比「上次建树结果」更要紧，优先显示
            NoticeText = loadError;
            NoticeIsError = true;
        }
        else if (AutoComboRuntime.LastPersistenceMessage is { Length: > 0 } message)
        {
            // 建树落盘的结果由 AutoComboBuildTask 写入运行时状态，这里顺带带出来
            NoticeText = message;
            NoticeIsError = AutoComboRuntime.LastPersistenceFailed;
        }
    }

    private void SelectItem(ComboTreeItemViewModel item)
    {
        if (AutoComboRuntime.SelectedTreeId == item.Id)
        {
            return;
        }

        AutoComboRuntime.SelectedTreeId = item.Id;

        // 换了另一棵树：丢弃内存会话，下次开战按新树重建（会话里绑的是上一棵树的构建器与队伍实例）
        if (AutoComboRuntime.Session?.Document?.Id != item.Id)
        {
            AutoComboRuntime.Session = null;
        }

        AutoComboRuntime.NotifyTreesChanged();
    }

    private void DeleteItem(ComboTreeItemViewModel item)
    {
        try
        {
            if (!AutoComboRuntime.Store.Delete(item.Id))
            {
                return;
            }

            if (AutoComboRuntime.SelectedTreeId == item.Id)
            {
                AutoComboRuntime.SelectedTreeId = null;
                AutoComboRuntime.Session = null;
            }

            AutoComboRuntime.NotifyTreesChanged();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            NoticeText = "删除失败：" + e.Message;
            NoticeIsError = true;
        }
    }

    /// <summary>在资源管理器中打开连招树目录</summary>
    [RelayCommand]
    private void OpenFolder()
    {
        try
        {
            var root = AutoComboRuntime.Store.RootDir;
            Directory.CreateDirectory(root);
            Process.Start("explorer.exe", $"\"{root}\"");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            NoticeText = "打开目录失败：" + e.Message;
            NoticeIsError = true;
        }
    }

    /// <summary>手动刷新列表</summary>
    [RelayCommand]
    private void RefreshList() => Refresh();
}
