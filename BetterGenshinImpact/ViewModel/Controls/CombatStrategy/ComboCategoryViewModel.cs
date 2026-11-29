using System;
using System.Linq;
using BetterGenshinImpact.GameTask.AutoCombo.ComboRun;
using BetterGenshinImpact.GameTask.AutoFight;
using BetterGenshinImpact.GameTask.AutoFight.Strategy;
using BetterGenshinImpact.Helpers;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Controls.CombatStrategy;

/// <summary>自动连招说明与建树状态，允许在未建树时保存选择。</summary>
public partial class ComboCategoryViewModel : StrategyCategoryViewModel
{
    /// <summary>统一选择回调。</summary>
    private readonly Action<CombatStrategyRef> _select;
    /// <summary>是否已经有可用的连招树（内存会话或已保存的树）。</summary>
    [ObservableProperty] private bool _isTreeBuilt;
    /// <summary>当前会话的角色列表或未建树说明。</summary>
    [ObservableProperty] private string _statusText = "";
    /// <summary>是否已挂接连招树列表变更通知。</summary>
    private bool _subscribed;

    /// <summary>已保存的连招树列表，与设置页共用同一实例。</summary>
    public ComboTreeLibraryViewModel Library => ComboTreeLibraryViewModel.Instance;

    /// <summary>创建自动连招类别。</summary>
    public ComboCategoryViewModel(Action<CombatStrategyRef> select) : base(CombatStrategyKind.Combo, AutoFightParam.ComboStrategyName) => _select = select;

    /// <summary>每次打开时重新读取内存会话与磁盘上的已保存树。</summary>
    public void Refresh()
    {
        Subscribe();
        Library.Refresh();
        UpdateStatus();
    }

    /// <summary>列表变化（建树落盘、删除、切换选中）时同步状态文案。</summary>
    private void OnTreesChanged() => UIDispatcherHelper.Invoke(Refresh);

    private void Subscribe()
    {
        if (_subscribed)
        {
            return;
        }

        AutoComboRuntime.TreesChanged += OnTreesChanged;
        _subscribed = true;
    }

    /// <summary>选择器卸载时退订，避免静态事件持有本实例。</summary>
    public override void CancelLoading()
    {
        if (!_subscribed)
        {
            return;
        }

        AutoComboRuntime.TreesChanged -= OnTreesChanged;
        _subscribed = false;
    }

    private void UpdateStatus()
    {
        var selected = Library.Groups.SelectMany(g => g.Trees).FirstOrDefault(t => t.IsSelected);

        // 内存里有会话（可能是刚建完还没落盘）优先按会话显示，它才是这次真正要跑的树
        if (AutoComboRuntime.Session is { } session)
        {
            IsTreeBuilt = true;
            StatusText = "已建树：" + string.Join(" · ", session.Avatars.Select(a => a.Name))
                + (selected is null ? "（未保存，重启后需重新建树）" : $"（「{selected.Name}」）");
            return;
        }

        if (selected is not null)
        {
            IsTreeBuilt = true;
            StatusText = $"已选：「{selected.Name}」（{selected.TeamDisplayName}），开战时从本地加载，不调用模型";
            return;
        }

        IsTreeBuilt = false;
        var count = Library.Groups.Sum(g => g.Trees.Count);
        StatusText = count == 0
            ? "⚠ 尚未建树，请先运行一次“自动连招建树”。"
            : $"⚠ 尚未选择连招树（本地已保存 {count} 棵）。";
    }

    /// <summary>使用自动连招，实际运行时由工厂检查建树状态。</summary>
    [RelayCommand]
    private void Select() => _select(CombatStrategyResolver.Parse(AutoFightParam.ComboStrategyName));
}
