using System;
using BetterGenshinImpact.Pulonia.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.ViewModel.Pages.Pulonia;

/// <summary>“完成后”中的一个操作选项，以复选框显示，可以同时勾选多项。</summary>
public sealed partial class PuloniaCompletionActionOptionViewModel : ObservableObject
{
    /// <summary>勾选变化时通知所属的“完成后”设置，参数为操作和是否勾选。</summary>
    private readonly Action<PuloniaCompletionAction, bool> _changed;

    /// <summary>对应的操作。</summary>
    public PuloniaCompletionAction Action { get; }

    /// <summary>显示名称。</summary>
    public string Name { get; }

    /// <summary>是否勾选。</summary>
    [ObservableProperty] private bool _isSelected;

    /// <summary>建立选项。</summary>
    /// <param name="action">对应的操作。</param>
    /// <param name="name">显示名称。</param>
    /// <param name="changed">勾选变化时的回调。</param>
    public PuloniaCompletionActionOptionViewModel(PuloniaCompletionAction action, string name, Action<PuloniaCompletionAction, bool> changed)
    {
        Action = action;
        Name = name;
        _changed = changed;
    }

    /// <summary>勾选或取消后写入计划。</summary>
    partial void OnIsSelectedChanged(bool value) => _changed(Action, value);
}
